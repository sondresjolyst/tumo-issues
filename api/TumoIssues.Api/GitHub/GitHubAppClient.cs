using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TumoIssues.Api.Infrastructure;

namespace TumoIssues.Api.GitHub;

/// <summary>
/// Reads the owner's repositories as the GitHub App. For an HTTP answer, callers must expect exactly these exceptions.
/// <see cref="GitHubUnavailableException"/> is transient, so retry later.
/// <see cref="GitHubRepositoryGoneException"/> means skip that repository and mark it.
/// <see cref="GitHubConfigurationException"/> means stop the run and log once.
/// </summary>
public interface IGitHubAppClient
{
    Task<IReadOnlyList<GhRepository>> ListInstallationRepositoriesAsync(CancellationToken ct);

    /// <summary>
    /// Every issue and pull request updated since the given time, oldest update first. An item that changes while the
    /// list is read is yielded once. The caller's next <c>since</c> must be a time before this call began (the sync uses
    /// its run start minus 5 minutes), not the newest <c>updated_at</c> seen, so a later change to such an item is found.
    /// A listing cut at the request cap throws <see cref="GitHubUnavailableException"/>, so keep the old <c>since</c>.
    /// </summary>
    IAsyncEnumerable<GhIssue> ListIssuesSinceAsync(string fullName, DateTimeOffset? since, CancellationToken ct);

    /// <summary>Every issue and pull request comment updated since the given time, oldest update first, once each.</summary>
    IAsyncEnumerable<GhComment> ListIssueCommentsSinceAsync(string fullName, DateTimeOffset? since, CancellationToken ct);

    Task<IReadOnlyList<GhLabel>> ListLabelsAsync(string fullName, CancellationToken ct);

    /// <summary>
    /// One issue or pull request by its number, or null when GitHub has it no more (404 or 410) while the repository
    /// still answers. A repository that answers 404 or 410 too throws <see cref="GitHubRepositoryGoneException"/>, and
    /// any other refusal of the repository throws <see cref="GitHubUnavailableException"/>, so nothing is removed.
    /// </summary>
    Task<GhIssue?> GetIssueAsync(string fullName, int number, CancellationToken ct);
}

/// <summary>GitHub could not answer now. The message never holds a response body or a token.</summary>
public sealed class GitHubUnavailableException : Exception
{
    public GitHubUnavailableException(string message, TimeSpan? retryAfter = null, Exception? innerException = null)
        : base(message, innerException) => RetryAfter = retryAfter;

    /// <summary>How long GitHub asked the caller to wait, or null when it did not say.</summary>
    public TimeSpan? RetryAfter { get; }
}

/// <summary>The repository is gone or no longer visible to the App (404 or 410). The message holds no response body.</summary>
public sealed class GitHubRepositoryGoneException(string fullName)
    : Exception($"The repository {fullName} is gone or not visible to the GitHub App.")
{
    public string FullName { get; } = fullName;
}

/// <summary>The App cannot work as set up, for example no owner installation, a bad key or refused credentials.</summary>
public sealed class GitHubConfigurationException(string message) : Exception(message);

public sealed partial class GitHubAppClient : IGitHubAppClient, IDisposable
{
    public const string HttpClientName = "GitHubApp";

    private const int MaxPages = 100;
    private const int PageSize = 100;
    private static readonly TimeSpan TokenRenewMargin = TimeSpan.FromMinutes(5);

    private readonly HttpClient _http;
    private readonly GitHubAppOptions _options;
    private readonly OwnerOptions _owner;
    private readonly TimeProvider _time;
    private readonly ILogger<GitHubAppClient> _logger;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private long? _installationId;
    private string? _token;
    private DateTimeOffset _tokenExpiresAt;

    public GitHubAppClient(
        HttpClient http,
        IOptions<GitHubAppOptions> options,
        IOptions<OwnerOptions> owner,
        TimeProvider time,
        ILogger<GitHubAppClient> logger)
    {
        _http = http;
        _options = options.Value;
        _owner = owner.Value;
        _time = time;
        _logger = logger;
    }

    public void Dispose() => _tokenLock.Dispose();

    public async Task<IReadOnlyList<GhRepository>> ListInstallationRepositoriesAsync(CancellationToken ct)
    {
        var repositories = new List<GhRepository>();
        await foreach (var page in PagesAsync<RepositoriesPage>("installation/repositories?per_page=100", null, ct))
            repositories.AddRange(page.Repositories);
        return repositories;
    }

    public IAsyncEnumerable<GhIssue> ListIssuesSinceAsync(string fullName, DateTimeOffset? since, CancellationToken ct) =>
        ListByUpdateAsync<GhIssue>($"repos/{fullName}/issues?state=all&sort=updated&direction=asc", fullName, since, i => i.Id, i => i.UpdatedAt, ct);

    public IAsyncEnumerable<GhComment> ListIssueCommentsSinceAsync(string fullName, DateTimeOffset? since, CancellationToken ct) =>
        ListByUpdateAsync<GhComment>($"repos/{fullName}/issues/comments?sort=updated&direction=asc", fullName, since, c => c.Id, c => c.UpdatedAt, ct);

    public async Task<IReadOnlyList<GhLabel>> ListLabelsAsync(string fullName, CancellationToken ct)
    {
        var labels = new List<GhLabel>();
        await foreach (var page in PagesAsync<List<GhLabel>>($"repos/{fullName}/labels?per_page=100", fullName, ct))
            labels.AddRange(page);
        return labels;
    }

    public async Task<GhIssue?> GetIssueAsync(string fullName, int number, CancellationToken ct)
    {
        var bearer = await GetInstallationTokenAsync(ct);
        try
        {
            using var response = await SendAsync(
                new HttpRequestMessage(HttpMethod.Get, new Uri($"repos/{fullName}/issues/{number}", UriKind.Relative)), bearer, ct);
            return await ReadAsync<GhIssue>(response, ct);
        }
        catch (StatusFailure failure) when (failure.Status is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            // GitHub answers 404 too when the App lost the repository, so the item counts as gone only when the
            // repository still answers.
        }
        catch (StatusFailure failure)
        {
            throw await TranslateAsync(failure.Status, fullName, installation: true, ct);
        }

        try
        {
            using var repository = await SendAsync(new HttpRequestMessage(HttpMethod.Get, new Uri($"repos/{fullName}", UriKind.Relative)), bearer, ct);
        }
        catch (StatusFailure failure) when (failure.Status is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            throw new GitHubRepositoryGoneException(fullName);
        }
        catch (StatusFailure failure) when (failure.Status == HttpStatusCode.Unauthorized)
        {
            throw await TranslateAsync(failure.Status, fullName, installation: true, ct);
        }
        catch (StatusFailure failure)
        {
            throw new GitHubUnavailableException($"GitHub answered {(int)failure.Status} for the repository.");
        }
        return null;
    }

    private static string SinceQuery(DateTimeOffset? since) =>
        since is null ? "" : "&since=" + since.Value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>
    /// Reads a list that is sorted by update time. An item that updates while the list is read moves to the end and
    /// shifts every later item one place back, so page numbers would skip one. Instead each round asks again from the
    /// newest update seen and drops what was already yielded. A page whose items share one timestamp cannot advance
    /// the time, so then the page number steps for that timestamp.
    /// </summary>
    private async IAsyncEnumerable<TItem> ListByUpdateAsync<TItem>(
        string path,
        string fullName,
        DateTimeOffset? since,
        Func<TItem, long> id,
        Func<TItem, DateTimeOffset> updated,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var seen = new HashSet<long>();
        var cursor = since;
        var pageNumber = 1;
        for (var requests = 0; ; requests++)
        {
            if (requests >= MaxPages)
                throw CutAtCap(fullName);

            var url = new Uri($"{path}&per_page={PageSize}&page={pageNumber}{SinceQuery(cursor)}", UriKind.Relative);
            var (items, _) = await FetchAsync<List<TItem>>(url, installation: true, fullName, ct);
            var fresh = items.Where(item => seen.Add(id(item))).ToList();
            foreach (var item in fresh)
                yield return item;

            if (fresh.Count == 0 || items.Count < PageSize)
                yield break;

            var oldest = items.Min(updated);
            var newest = items.Max(updated);
            if (oldest == newest)
            {
                pageNumber = newest == cursor ? pageNumber + 1 : 2;
                cursor = newest;
            }
            else
            {
                cursor = newest;
                pageNumber = 1;
            }
        }
    }

    private async IAsyncEnumerable<T> PagesAsync<T>(string firstUrl, string? repository, [EnumeratorCancellation] CancellationToken ct)
    {
        Uri? next = new(firstUrl, UriKind.Relative);
        for (var page = 1; next is not null; page++)
        {
            var (body, link) = await FetchAsync<T>(next, installation: true, repository, ct);
            yield return body;
            if (link is not null && page >= MaxPages)
                throw CutAtCap(repository ?? "the installation repositories");
            next = link;
        }
    }

    /// <summary>A listing that stops at the cap must not look complete, or the caller would move its since past the rest.</summary>
    private GitHubUnavailableException CutAtCap(string what)
    {
        LogPageCap(_logger, MaxPages);
        return new GitHubUnavailableException($"The listing of {what} was cut at the cap of {MaxPages} requests.");
    }

    /// <summary>Gets one page and maps every failure to the documented exceptions.</summary>
    private async Task<(T Body, Uri? Next)> FetchAsync<T>(Uri url, bool installation, string? repository, CancellationToken ct)
    {
        var bearer = installation ? await GetInstallationTokenAsync(ct) : CreateAppJwt();
        try
        {
            using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Get, url), bearer, ct);
            return (await ReadAsync<T>(response, ct), NextLink(response));
        }
        catch (StatusFailure failure)
        {
            throw await TranslateAsync(failure.Status, repository, installation, ct);
        }
    }

    private async Task<Exception> TranslateAsync(HttpStatusCode status, string? repository, bool installation, CancellationToken ct)
    {
        if (installation && status == HttpStatusCode.Unauthorized)
        {
            // The cached token was revoked or rotated, so the next call fetches a new one.
            await _tokenLock.WaitAsync(ct);
            try
            {
                _token = null;
            }
            finally
            {
                _tokenLock.Release();
            }
            return new GitHubUnavailableException("GitHub refused the installation token.");
        }
        // Any other refusal on a repository route (404, 410, 403, 451) skips that repository only.
        if (repository is not null)
            return new GitHubRepositoryGoneException(repository);
        return new GitHubConfigurationException($"GitHub answered {(int)status}.");
    }

    private Uri? NextLink(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Link", out var values))
            return null;
        foreach (var value in values)
        {
            var match = NextRelation().Match(value);
            if (!match.Success || !Uri.TryCreate(match.Groups[1].Value, UriKind.Absolute, out var uri))
                continue;
            var baseUri = _http.BaseAddress;
            // A link to another origin would carry the token there.
            if (baseUri is not null && uri.Scheme == baseUri.Scheme && uri.Host == baseUri.Host && uri.Port == baseUri.Port)
                return uri;
            LogForeignLink(_logger);
            return null;
        }
        return null;
    }

    private async Task<string> GetInstallationTokenAsync(CancellationToken ct)
    {
        await _tokenLock.WaitAsync(ct);
        try
        {
            if (_token is not null && _time.GetUtcNow() < _tokenExpiresAt - TokenRenewMargin)
                return _token;

            for (var attempt = 0; ; attempt++)
            {
                _installationId ??= await FindInstallationIdAsync(ct);
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, $"app/installations/{_installationId}/access_tokens");
                    using var response = await SendAsync(request, CreateAppJwt(), ct);
                    var issued = await ReadAsync<InstallationTokenResponse>(response, ct);
                    _token = issued.Token;
                    _tokenExpiresAt = issued.ExpiresAt;
                    return _token;
                }
                catch (StatusFailure failure) when (failure.Status is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized && attempt == 0)
                {
                    // The App may have been reinstalled, so look the installation up once more.
                    _installationId = null;
                    _token = null;
                }
                catch (StatusFailure failure)
                {
                    _installationId = null;
                    _token = null;
                    throw new GitHubConfigurationException($"GitHub refused the installation of the App, answer {(int)failure.Status}.");
                }
            }
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    private async Task<long> FindInstallationIdAsync(CancellationToken ct)
    {
        Uri? next = new("app/installations?per_page=100", UriKind.Relative);
        for (var page = 0; next is not null && page < MaxPages; page++)
        {
            var (installations, link) = await FetchAsync<List<InstallationResponse>>(next, installation: false, null, ct);
            var mine = installations.FirstOrDefault(i => i.Account is not null && _owner.IsOwner(i.Account.Id));
            if (mine is not null)
                return mine.Id;
            next = link;
        }
        throw new GitHubConfigurationException("The GitHub App is not installed on an owner account.");
    }

    private string CreateAppJwt()
    {
        if (string.IsNullOrWhiteSpace(_options.AppId) || string.IsNullOrWhiteSpace(_options.PrivateKey))
            throw new GitHubConfigurationException("GitHub:AppId and GitHub:PrivateKey must be set to use the GitHub App.");

        var seconds = _time.GetUtcNow().ToUnixTimeSeconds();
        var head = Base64Url(Encoding.UTF8.GetBytes("{\"alg\":\"RS256\",\"typ\":\"JWT\"}"));
        var claims = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new { iat = seconds - 60, exp = seconds + 9 * 60, iss = _options.AppId }));
        var signingInput = $"{head}.{claims}";
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(_options.PrivateKey.Replace("\\n", "\n", StringComparison.Ordinal));
            var signature = rsa.SignData(Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            return $"{signingInput}.{Base64Url(signature)}";
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            // The exception text could echo key material, so it is left out.
            throw new GitHubConfigurationException("The GitHub App private key could not be read.");
        }
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>
    /// Sends the request and returns the answer when it succeeded. The request is disposed here. A failed answer
    /// throws <see cref="GitHubUnavailableException"/> or a <see cref="StatusFailure"/> for the caller to map.
    /// </summary>
    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, string bearer, CancellationToken ct)
    {
        using (request)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            request.Headers.UserAgent.ParseAdd("tumo-issues");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");

            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(request, ct);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new GitHubUnavailableException("GitHub did not answer in time.");
            }
            catch (HttpRequestException ex)
            {
                throw new GitHubUnavailableException("GitHub could not be reached.", innerException: ex);
            }

            if (response.IsSuccessStatusCode)
                return response;
            using (response)
                throw await ErrorForAsync(response, ct);
        }
    }

    private async Task<Exception> ErrorForAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var status = (int)response.StatusCode;
        if (status >= 500)
            return new GitHubUnavailableException($"GitHub answered {status}.");
        if (response.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests))
            return new StatusFailure(response.StatusCode);

        return await GitHubRateLimit.WaitAsync(response, _time.GetUtcNow(), ct) is { } wait
            ? new GitHubUnavailableException($"GitHub rate limit reached, answer {status}.", wait)
            : new StatusFailure(response.StatusCode);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(ct)
                ?? throw new GitHubUnavailableException("GitHub sent an empty answer.");
        }
        catch (JsonException ex)
        {
            throw new GitHubUnavailableException("GitHub sent an answer that could not be read.", innerException: ex);
        }
    }

    [GeneratedRegex("<([^>]+)>\\s*;\\s*rel=\"next\"")]
    private static partial Regex NextRelation();

    [LoggerMessage(Level = LogLevel.Warning, Message = "GitHub paging stopped at the cap of {Pages} pages")]
    private static partial void LogPageCap(ILogger logger, int pages);

    [LoggerMessage(Level = LogLevel.Warning, Message = "GitHub paging stopped because the next link points to another origin")]
    private static partial void LogForeignLink(ILogger logger);

    /// <summary>An answer that is not a success and not a rate limit. It carries only the status.</summary>
    private sealed class StatusFailure(HttpStatusCode status) : Exception($"GitHub answered {(int)status}.")
    {
        public HttpStatusCode Status { get; } = status;
    }

    private sealed record RepositoriesPage([property: JsonPropertyName("repositories")] List<GhRepository> Repositories);

    private sealed record InstallationAccount([property: JsonPropertyName("id")] long Id);

    private sealed record InstallationResponse(
        [property: JsonPropertyName("id")] long Id,
        [property: JsonPropertyName("account")] InstallationAccount? Account);

    private sealed record InstallationTokenResponse(
        [property: JsonPropertyName("token")] string Token,
        [property: JsonPropertyName("expires_at")] DateTimeOffset ExpiresAt);
}
