using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Tests.Fakes;
using Xunit;

namespace TumoIssues.Api.Tests.GitHub;

public sealed class GitHubAppClientTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeGitHub _gitHub = new();
    private readonly RSA _key = RSA.Create(2048);
    private readonly ClockStub _clock = new(Now);

    public GitHubAppClientTests() => _gitHub.InstallationTokenExpiresAt = Now.AddHours(1);

    public void Dispose() => _key.Dispose();

    private GitHubAppClient CreateClient(string? privateKey = null) => CreateClient(new HttpClient(_gitHub), privateKey);

    private GitHubAppClient CreateClient(HttpClient http, string? privateKey = null)
    {
        http.BaseAddress = new Uri("https://api.github.test/");
        return new GitHubAppClient(
            http,
            Options.Create(new GitHubAppOptions { AppId = "12345", PrivateKey = privateKey ?? _key.ExportRSAPrivateKeyPem() }),
            Options.Create(new OwnerOptions { AllowedUserIds = [FakeGitHub.Owner.Id] }),
            _clock,
            NullLogger<GitHubAppClient>.Instance);
    }

    private static GhIssue Issue(int number) => new(
        1000 + number, number, $"Issue {number}", null, "open", null, new GhUser(1, "owner", "User"), [], null,
        Now.AddDays(-2), Now.AddDays(-1).AddMinutes(number), null, $"https://github.test/o/r/issues/{number}");

    private int TokenRequests() => _gitHub.Requests.Count(r => r.Path.EndsWith("/access_tokens", StringComparison.Ordinal));

    [Fact]
    public async Task Lists_issues_across_pages()
    {
        _gitHub.Issues["o/r"] = [.. Enumerable.Range(1, 250).Select(Issue)];
        var client = CreateClient();

        var issues = new List<GhIssue>();
        await foreach (var issue in client.ListIssuesSinceAsync("o/r", null, TestContext.Current.CancellationToken))
            issues.Add(issue);

        Assert.Equal(Enumerable.Range(1, 250), issues.Select(i => i.Number));
        var pageRequests = _gitHub.Requests.Where(r => r.Path == "/repos/o/r/issues").ToList();
        Assert.Equal(3, pageRequests.Count);
        Assert.Contains("state=all", pageRequests[0].Query, StringComparison.Ordinal);
        Assert.Contains("per_page=100", pageRequests[0].Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Comment_knows_its_issue_number_from_the_issue_url()
    {
        _gitHub.Comments["o/r"] = [new GhComment(5, "https://api.github.test/repos/o/r/issues/42", null, "hi", Now, Now)];
        var client = CreateClient();

        var comments = new List<GhComment>();
        await foreach (var found in client.ListIssueCommentsSinceAsync("o/r", Now.AddDays(-1), TestContext.Current.CancellationToken))
            comments.Add(found);

        Assert.Equal(42, Assert.Single(comments).IssueNumber);
        var query = _gitHub.Requests.Single(r => r.Path.EndsWith("/comments", StringComparison.Ordinal)).Query;
        Assert.Contains("since=2026-12-19T12:00:00Z", Uri.UnescapeDataString(query), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Uses_the_installation_of_an_owner_account()
    {
        _gitHub.Installations.Clear();
        _gitHub.Installations.Add(new FakeInstallation(11, FakeGitHub.Stranger.Id));
        _gitHub.Installations.Add(new FakeInstallation(22, FakeGitHub.Owner.Id));
        var client = CreateClient();

        await client.ListInstallationRepositoriesAsync(TestContext.Current.CancellationToken);

        Assert.Contains(_gitHub.Requests, r => r.Path == "/app/installations/22/access_tokens");
        Assert.DoesNotContain(_gitHub.Requests, r => r.Path == "/app/installations/11/access_tokens");
    }

    [Fact]
    public async Task Reuses_the_installation_token_until_it_nears_expiry()
    {
        var client = CreateClient();
        var ct = TestContext.Current.CancellationToken;

        await client.ListLabelsAsync("o/r", ct);
        _clock.Now = Now.AddMinutes(54);
        await client.ListLabelsAsync("o/r", ct);
        Assert.Equal(1, TokenRequests());

        _clock.Now = Now.AddMinutes(56);
        _gitHub.InstallationTokenExpiresAt = Now.AddHours(2);
        await client.ListLabelsAsync("o/r", ct);

        Assert.Equal(2, TokenRequests());
        var labelCalls = _gitHub.Requests.Where(r => r.Path == "/repos/o/r/labels").ToList();
        Assert.Equal("Bearer ghs_fake_1", labelCalls[1].Authorization);
        Assert.Equal("Bearer ghs_fake_2", labelCalls[2].Authorization);
    }

    [Fact]
    public async Task Rate_limit_answer_throws_unavailable_with_retry_after()
    {
        var reset = Now.AddSeconds(90).ToUnixTimeSeconds();
        _gitHub.Map(HttpMethod.Get, "/installation/repositories", _ =>
        {
            var response = FakeGitHub.Json(new { message = "API rate limit exceeded for token ghs_secret" }, HttpStatusCode.Forbidden);
            response.Headers.Add("x-ratelimit-remaining", "0");
            response.Headers.Add("x-ratelimit-reset", reset.ToString(CultureInfo.InvariantCulture));
            return response;
        });
        var client = CreateClient();

        var error = await Assert.ThrowsAsync<GitHubUnavailableException>(() => client.ListInstallationRepositoriesAsync(TestContext.Current.CancellationToken));

        Assert.Equal(TimeSpan.FromSeconds(90), error.RetryAfter);
        Assert.DoesNotContain("ghs_", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Retry_after_header_wins_over_the_reset_time()
    {
        _gitHub.Map(HttpMethod.Get, "/repos/{owner}/{repo}/labels", _ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.Add("retry-after", "30");
            response.Headers.Add("x-ratelimit-reset", Now.AddSeconds(500).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
            return response;
        });
        var client = CreateClient();

        var error = await Assert.ThrowsAsync<GitHubUnavailableException>(() => client.ListLabelsAsync("o/r", TestContext.Current.CancellationToken));

        Assert.Equal(TimeSpan.FromSeconds(30), error.RetryAfter);
    }

    [Fact]
    public async Task Server_error_throws_unavailable_without_the_body()
    {
        _gitHub.Map(HttpMethod.Get, "/repos/{owner}/{repo}/labels", _ =>
            FakeGitHub.Json(new { message = "internal secret-detail" }, HttpStatusCode.BadGateway));
        var client = CreateClient();

        var error = await Assert.ThrowsAsync<GitHubUnavailableException>(() => client.ListLabelsAsync("o/r", TestContext.Current.CancellationToken));

        Assert.Null(error.RetryAfter);
        Assert.DoesNotContain("secret-detail", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Timeout_throws_unavailable()
    {
        var client = CreateClient(new HttpClient(new HangingHandler()) { Timeout = TimeSpan.FromMilliseconds(50) });

        var error = await Assert.ThrowsAsync<GitHubUnavailableException>(() => client.ListLabelsAsync("o/r", TestContext.Current.CancellationToken));

        Assert.Null(error.RetryAfter);
    }

    [Fact]
    public async Task Unreadable_key_fails_on_first_use_without_leaking_it()
    {
        var client = CreateClient("not a pem with secret-material");

        var error = await Assert.ThrowsAsync<GitHubConfigurationException>(() => client.ListLabelsAsync("o/r", TestContext.Current.CancellationToken));

        Assert.DoesNotContain("secret-material", error.Message, StringComparison.Ordinal);
        Assert.Null(error.InnerException);
    }

    [Fact]
    public async Task Item_updated_between_pages_is_not_skipped()
    {
        _gitHub.Issues["o/r"] = [.. Enumerable.Range(1, 150).Select(Issue)];
        var moved = false;
        _gitHub.AfterListPage = _ =>
        {
            if (moved)
                return;
            moved = true;
            _gitHub.Issues["o/r"][49] = Issue(50) with { UpdatedAt = Now };
        };
        var client = CreateClient();

        var numbers = new List<int>();
        await foreach (var issue in client.ListIssuesSinceAsync("o/r", null, TestContext.Current.CancellationToken))
            numbers.Add(issue.Number);

        Assert.Equal(Enumerable.Range(1, 150), numbers.Order());
    }

    [Fact]
    public async Task Page_of_identical_timestamps_does_not_loop()
    {
        _gitHub.Issues["o/r"] = [.. Enumerable.Range(1, 250).Select(n => Issue(n) with { UpdatedAt = Now })];
        var client = CreateClient();

        var numbers = new List<int>();
        await foreach (var issue in client.ListIssuesSinceAsync("o/r", null, TestContext.Current.CancellationToken))
            numbers.Add(issue.Number);

        Assert.Equal(Enumerable.Range(1, 250), numbers.Order());
        Assert.Equal(3, _gitHub.Requests.Count(r => r.Path == "/repos/o/r/issues"));
    }

    [Fact]
    public async Task Reinstalled_app_is_found_again()
    {
        var client = CreateClient();
        var ct = TestContext.Current.CancellationToken;
        await client.ListLabelsAsync("o/r", ct);
        _gitHub.Installations.Clear();
        _gitHub.Installations.Add(new FakeInstallation(88, FakeGitHub.Owner.Id));
        _clock.Now = Now.AddMinutes(56);
        _gitHub.InstallationTokenExpiresAt = Now.AddHours(2);

        await client.ListLabelsAsync("o/r", ct);

        Assert.Contains(_gitHub.Requests, r => r.Path == "/app/installations/77/access_tokens");
        Assert.Contains(_gitHub.Requests, r => r.Path == "/app/installations/88/access_tokens");
    }

    [Fact]
    public async Task Missing_owner_installation_is_a_configuration_error()
    {
        _gitHub.Installations.Clear();
        _gitHub.Installations.Add(new FakeInstallation(11, FakeGitHub.Stranger.Id));
        var client = CreateClient();

        await Assert.ThrowsAsync<GitHubConfigurationException>(() => client.ListLabelsAsync("o/r", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Gone)]
    public async Task Missing_repository_throws_gone_with_its_name(HttpStatusCode status)
    {
        _gitHub.Map(HttpMethod.Get, "/repos/{owner}/{repo}/issues", _ => FakeGitHub.Json(new { message = "secret-detail" }, status));
        var client = CreateClient();

        var error = await Assert.ThrowsAsync<GitHubRepositoryGoneException>(async () =>
        {
            await foreach (var unused in client.ListIssuesSinceAsync("o/r", null, TestContext.Current.CancellationToken))
                Assert.Fail("No issue expected.");
        });

        Assert.Equal("o/r", error.FullName);
        Assert.DoesNotContain("secret-detail", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Secondary_rate_limit_throws_unavailable_with_a_default_wait()
    {
        _gitHub.Map(HttpMethod.Get, "/repos/{owner}/{repo}/labels", _ => FakeGitHub.Json(
            new { message = "You have exceeded a secondary rate limit. Please wait." }, HttpStatusCode.Forbidden));
        var client = CreateClient();

        var error = await Assert.ThrowsAsync<GitHubUnavailableException>(() => client.ListLabelsAsync("o/r", TestContext.Current.CancellationToken));

        Assert.Equal(TimeSpan.FromSeconds(60), error.RetryAfter);
        Assert.DoesNotContain("secondary", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.UnavailableForLegalReasons)]
    public async Task Refused_repository_is_skipped_not_a_configuration_error(HttpStatusCode status)
    {
        _gitHub.Map(HttpMethod.Get, "/repos/{owner}/{repo}/labels", _ => FakeGitHub.Json(new { message = "Resource not accessible" }, status));
        var client = CreateClient();

        var error = await Assert.ThrowsAsync<GitHubRepositoryGoneException>(() => client.ListLabelsAsync("o/r", TestContext.Current.CancellationToken));

        Assert.Equal("o/r", error.FullName);
    }

    [Fact]
    public async Task Listing_past_the_cap_fails_instead_of_stopping_quietly()
    {
        _gitHub.Issues["o/r"] = [.. Enumerable.Range(1, 10_100).Select(n => Issue(n) with { UpdatedAt = Now })];
        var client = CreateClient();

        var yielded = 0;
        var error = await Assert.ThrowsAsync<GitHubUnavailableException>(async () =>
        {
            await foreach (var unused in client.ListIssuesSinceAsync("o/r", null, TestContext.Current.CancellationToken))
                yielded++;
        });

        Assert.Null(error.RetryAfter);
        Assert.Contains("o/r", error.Message, StringComparison.Ordinal);
        Assert.Contains("cap", error.Message, StringComparison.Ordinal);
        Assert.Equal(10_000, yielded);
    }

    [Fact]
    public async Task Next_link_to_another_host_is_not_followed()
    {
        _gitHub.Map(HttpMethod.Get, "/repos/{owner}/{repo}/labels", _ =>
        {
            var response = FakeGitHub.Json(new[] { new { name = "bug", color = "ff0000" } });
            response.Headers.Add("Link", "<https://evil.test/repos/o/r/labels?page=2>; rel=\"next\"");
            return response;
        });
        var client = CreateClient();

        var labels = await client.ListLabelsAsync("o/r", TestContext.Current.CancellationToken);

        Assert.Single(labels);
        Assert.Single(_gitHub.Requests, r => r.Path == "/repos/o/r/labels");
    }

    [Fact]
    public async Task App_jwt_is_signed_with_the_private_key()
    {
        var client = CreateClient(_key.ExportRSAPrivateKeyPem().ReplaceLineEndings("\\n"));

        await client.ListInstallationRepositoriesAsync(TestContext.Current.CancellationToken);

        var jwt = _gitHub.Requests.First(r => r.Path == "/app/installations").Authorization!["Bearer ".Length..];
        var parts = jwt.Split('.');
        var signed = Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}");
        Assert.True(_key.VerifyData(signed, Base64UrlDecode(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        using var header = JsonDocument.Parse(Base64UrlDecode(parts[0]));
        Assert.Equal("RS256", header.RootElement.GetProperty("alg").GetString());
        using var claims = JsonDocument.Parse(Base64UrlDecode(parts[1]));
        Assert.Equal(Now.ToUnixTimeSeconds() - 60, claims.RootElement.GetProperty("iat").GetInt64());
        Assert.Equal(Now.ToUnixTimeSeconds() + 540, claims.RootElement.GetProperty("exp").GetInt64());
        Assert.Equal("12345", claims.RootElement.GetProperty("iss").GetString());
    }

    private static byte[] Base64UrlDecode(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(padded.PadRight(padded.Length + ((4 - (padded.Length % 4)) % 4), '='));
    }

    private sealed class ClockStub(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class HangingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage();
        }
    }
}
