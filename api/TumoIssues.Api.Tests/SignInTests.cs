using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SjolystInnovation.AppKit.GitHub;
using TumoIssues.Api.Features.Profile;
using TumoIssues.Api.Models;
using TumoIssues.Api.Tests.Fakes;
using TumoIssues.Api.Tests.Infrastructure;
using Xunit;

namespace TumoIssues.Api.Tests;

public sealed class SignInTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public SignInTests(ApiFactory factory)
    {
        _factory = factory;
        _factory.GitHub.Reset();
    }

    [Fact]
    public async Task Owner_signs_in_with_github_and_gets_tokens()
    {
        using var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/auth/external/github", ApiFactory.SignInBody(), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tokens = await response.Content.ReadFromJsonAsync<ApiFactory.SignInTokens>(TestContext.Current.CancellationToken);
        Assert.False(string.IsNullOrEmpty(tokens?.Token));
        Assert.False(string.IsNullOrEmpty(tokens?.RefreshToken));

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.Users.SingleAsync(u => u.GitHubId == FakeGitHub.Owner.Id, TestContext.Current.CancellationToken);
        Assert.Equal(FakeGitHub.Owner.Login, user.GitHubLogin);
    }

    [Fact]
    public async Task A_rename_on_github_updates_the_login_at_the_next_sign_in()
    {
        using var client = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/external/github", ApiFactory.SignInBody(), TestContext.Current.CancellationToken)).StatusCode);
        _factory.GitHub.User = FakeGitHub.Owner with { Login = "owner-renamed" };

        var response = await client.PostAsJsonAsync("/api/auth/external/github", ApiFactory.SignInBody(), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.Users.SingleAsync(u => u.GitHubId == FakeGitHub.Owner.Id, TestContext.Current.CancellationToken);
        Assert.Equal("owner-renamed", user.GitHubLogin);
    }

    [Fact]
    public void Only_the_session_endpoints_of_password_sign_in_are_mapped()
    {
        var routes = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Select(e => e.RoutePattern.RawText?.TrimStart('/'))
            .Where(r => r?.StartsWith("api/auth/", StringComparison.Ordinal) == true)
            .Order(StringComparer.Ordinal);

        Assert.Equal(["api/auth/external/{provider}", "api/auth/logout", "api/auth/refresh-token"], routes);
    }

    [Fact]
    public async Task Someone_else_is_refused()
    {
        _factory.GitHub.User = FakeGitHub.Stranger;
        using var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/auth/external/github", ApiFactory.SignInBody(), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("notAllowed", body.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Me_gives_the_github_login_and_not_the_email()
    {
        using var client = await _factory.SignedInClientAsync();

        var me = await client.GetFromJsonAsync<MeDto>(new Uri("/api/me", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(FakeGitHub.Owner.Login, me?.Login);
    }

    [Fact]
    public async Task Me_gives_the_github_avatar_of_the_signed_in_user()
    {
        using var client = await _factory.SignedInClientAsync();

        var me = await client.GetFromJsonAsync<MeDto>(new Uri("/api/me", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal($"https://avatars.githubusercontent.com/u/{FakeGitHub.Owner.Id}?s=64", me?.AvatarUrl);
    }

    [Fact]
    public async Task Api_routes_need_a_signed_in_user()
    {
        using var anonymous = _factory.CreateClient();
        var refused = await anonymous.GetAsync(new Uri("/api/repos", UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        var me = await anonymous.GetAsync(new Uri("/api/me", UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);

        using var signedIn = await _factory.SignedInClientAsync();
        var allowed = await signedIn.GetAsync(new Uri("/api/repos", UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    [Fact]
    public async Task Endpoints_need_a_signed_in_user_unless_they_opt_out()
    {
        using var anonymous = _factory.CreateClient();
        var refused = await anonymous.GetAsync(new Uri(ApiFactory.UnmarkedRoute, UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        foreach (var probe in new[] { "/health", "/health/ready" })
        {
            var health = await anonymous.GetAsync(new Uri(probe, UriKind.Relative), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        }

        using var signedIn = await _factory.SignedInClientAsync();
        var allowed = await signedIn.GetAsync(new Uri(ApiFactory.UnmarkedRoute, UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    [Fact]
    public async Task Removed_from_the_allowlist_loses_access()
    {
        using var client = _factory.CreateClient();
        var signIn = await client.PostAsJsonAsync("/api/auth/external/github", ApiFactory.SignInBody(), TestContext.Current.CancellationToken);
        var tokens = await signIn.Content.ReadFromJsonAsync<ApiFactory.SignInTokens>(TestContext.Current.CancellationToken);
        using var before = new HttpRequestMessage(HttpMethod.Get, new Uri("/api/repos", UriKind.Relative));
        before.Headers.Authorization = new("Bearer", tokens!.Token);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(before, TestContext.Current.CancellationToken)).StatusCode);

        await using var narrowed = _factory.StartAgain(allowedUserIds: [FakeGitHub.Stranger.Id]);
        using var after = narrowed.CreateClient();
        using var call = new HttpRequestMessage(HttpMethod.Get, new Uri("/api/repos", UriKind.Relative));
        call.Headers.Authorization = new("Bearer", tokens.Token);
        var refused = await after.SendAsync(call, TestContext.Current.CancellationToken);
        var refresh = await after.PostAsJsonAsync("/api/auth/refresh-token", new { token = tokens.Token, refreshToken = tokens.RefreshToken }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
    }

    [Fact]
    public async Task Github_tokens_survive_a_restart()
    {
        var first = _factory.StartAgain();
        using (var client = first.CreateClient())
        {
            var response = await client.PostAsJsonAsync("/api/auth/external/github", ApiFactory.SignInBody(), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        await first.DisposeAsync();

        await using var second = _factory.StartAgain();
        using var scope = second.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.Users.SingleAsync(u => u.GitHubId == FakeGitHub.Owner.Id, TestContext.Current.CancellationToken);
        var tokens = scope.ServiceProvider.GetRequiredService<IGitHubUserTokens>();

        var token = await tokens.GetAccessTokenAsync(user.Id, TestContext.Current.CancellationToken);

        Assert.Equal(_factory.GitHub.AccessToken, token);
        // The key ring lives in the database, not in a folder that a new pod would not have.
        Assert.True(await db.DataProtectionKeys.AnyAsync(TestContext.Current.CancellationToken));
    }
}
