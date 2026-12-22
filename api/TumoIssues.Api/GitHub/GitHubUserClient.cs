using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using SjolystInnovation.AppKit.Auth;
using SjolystInnovation.AppKit.GitHub;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.GitHub;

/// <summary>
/// Writes to GitHub as the signed-in owner, with the owner's own user token.
/// For an HTTP answer, callers must expect exactly these exceptions.
/// <see cref="GitHubSignInNeededException"/> means the owner has no valid token and must sign in again.
/// <see cref="GitHubUnavailableException"/> is transient. <see cref="GitHubNotFoundException"/> means the issue is gone.
/// <see cref="GitHubForbiddenException"/> means no permission. <see cref="GitHubRejectedException"/> means GitHub refused the input.
/// </summary>
public interface IGitHubUserClient
{
    Task<GhComment> CommentAsync(string fullName, int number, string body, CancellationToken ct);

    Task<GhIssue> SetStateAsync(string fullName, int number, IssueState state, CancellationToken ct);

    /// <summary>Replaces the labels of the issue and returns the issue as GitHub now has it.</summary>
    Task<GhIssue> SetLabelsAsync(string fullName, int number, IReadOnlyList<string> labels, CancellationToken ct);

    /// <summary>Adds one label to the issue and returns the issue's labels as GitHub now has them.</summary>
    Task<IReadOnlyList<GhLabel>> AddLabelAsync(string fullName, int number, string label, CancellationToken ct);

    /// <summary>Removes one label from the issue and returns the labels left, or null when the label was not on the issue.</summary>
    Task<IReadOnlyList<GhLabel>?> RemoveLabelAsync(string fullName, int number, string label, CancellationToken ct);
}

/// <summary>The app user whose GitHub token a write uses. A request reads it from its claims, a background job sets its own.</summary>
public interface IActingUser
{
    string? UserId { get; }
}

/// <summary>The signed-in user of the current request, or the user a background job set in <see cref="Override"/>.</summary>
public sealed class ActingUser(IHttpContextAccessor accessor) : IActingUser
{
    /// <summary>The user a background job acts for. It wins over the request's user.</summary>
    public string? Override { get; set; }

    public string? UserId => Override ?? accessor.HttpContext?.User.GetUserId();
}

/// <summary>
/// Whether a request of the scope's <see cref="GitHubUserClient"/> started to go out. A caller whose write failed in an
/// unexpected way reads it to tell a write GitHub never saw from one it may have taken.
/// </summary>
public sealed class GitHubRequestMarker
{
    public bool Sent { get; private set; }

    internal void MarkSent() => Sent = true;
}

public sealed class GitHubSignInNeededException(string message) : Exception(message);

public sealed class GitHubNotFoundException(string message) : Exception(message);

public sealed class GitHubForbiddenException(string message) : Exception(message);

public sealed class GitHubRejectedException(string message) : Exception(message);

/// <summary>Acts for the <see cref="IActingUser"/>. The token is read per call and is never logged.</summary>
public sealed class GitHubUserClient(HttpClient http, IGitHubUserTokens tokens, IActingUser user, TimeProvider time, GitHubRequestMarker marker)
    : IGitHubUserClient
{
    public const string HttpClientName = "GitHubUser";

    private static readonly HttpMethod Patch = new("PATCH");

    public async Task<GhComment> CommentAsync(string fullName, int number, string body, CancellationToken ct) =>
        await SendAsync<GhComment>(HttpMethod.Post, $"repos/{fullName}/issues/{number}/comments", new { body }, ct);

    public async Task<GhIssue> SetStateAsync(string fullName, int number, IssueState state, CancellationToken ct) =>
        await SendAsync<GhIssue>(
            Patch,
            $"repos/{fullName}/issues/{number}",
            state == IssueState.Closed ? new { state = "closed", state_reason = "completed" } : new { state = "open", state_reason = "reopened" },
            ct);

    public async Task<GhIssue> SetLabelsAsync(string fullName, int number, IReadOnlyList<string> labels, CancellationToken ct)
    {
        // PUT replaces the whole set in one call, where PATCH would need the old labels merged in first. It answers
        // with the labels only, so the issue is read again for its new update time. When that GET fails, the labels
        // are already set on GitHub and the webhook brings the issue up to date.
        await SendAsync<JsonElement>(HttpMethod.Put, $"repos/{fullName}/issues/{number}/labels", new { labels }, ct);
        return await SendAsync<GhIssue>(HttpMethod.Get, $"repos/{fullName}/issues/{number}", null, ct);
    }

    public async Task<IReadOnlyList<GhLabel>> AddLabelAsync(string fullName, int number, string label, CancellationToken ct) =>
        await SendAsync<List<GhLabel>>(HttpMethod.Post, $"repos/{fullName}/issues/{number}/labels", new { labels = new[] { label } }, ct);

    public async Task<IReadOnlyList<GhLabel>?> RemoveLabelAsync(string fullName, int number, string label, CancellationToken ct)
    {
        try
        {
            return await SendAsync<List<GhLabel>>(HttpMethod.Delete, $"repos/{fullName}/issues/{number}/labels/{Uri.EscapeDataString(label)}", null, ct);
        }
        catch (GitHubNotFoundException)
        {
            // GitHub answers 404 when the label is not on the issue.
            return null;
        }
    }

    private async Task<Exception> ErrorForAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var status = (int)response.StatusCode;
        if (status >= 500)
            return new GitHubUnavailableException($"GitHub answered {status}.");
        switch (response.StatusCode)
        {
            case HttpStatusCode.Unauthorized:
                return new GitHubSignInNeededException("GitHub refused the token of the owner.");
            case HttpStatusCode.NotFound or HttpStatusCode.Gone:
                return new GitHubNotFoundException($"GitHub answered {status}.");
            case HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests:
                return await GitHubRateLimit.WaitAsync(response, time.GetUtcNow(), ct) is { } wait
                    ? new GitHubUnavailableException($"GitHub rate limit reached, answer {status}.", wait)
                    : new GitHubForbiddenException("GitHub answered 403.");
            default:
                return new GitHubRejectedException($"GitHub answered {status}.");
        }
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        var userId = user.UserId;
        var token = userId is null ? null : await tokens.GetAccessTokenAsync(userId, ct);
        if (token is null)
            throw new GitHubSignInNeededException("The owner has no valid GitHub token.");

        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.UserAgent.ParseAdd("tumo-issues");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        if (body is not null)
            request.Content = JsonContent.Create(body);

        HttpResponseMessage response;
        marker.MarkSent();
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new GitHubUnavailableException("GitHub did not answer in time.");
        }
        catch (HttpRequestException ex)
        {
            throw new GitHubUnavailableException("GitHub could not be reached.", innerException: ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
                throw await ErrorForAsync(response, ct);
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
    }
}
