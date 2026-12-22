using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SjolystInnovation.AppKit.GitHub;
using TumoIssues.Api.Models;
using TumoIssues.Api.Tests.Fakes;
using TumoIssues.Api.Tests.Infrastructure;
using Xunit;

namespace TumoIssues.Api.Tests.Mcp;

public sealed class McpWiringTests : IClassFixture<ApiFactory>
{
    private const string ReadWrite = "content:read content:write";

    private readonly ApiFactory _factory;

    public McpWiringTests(ApiFactory factory)
    {
        _factory = factory;
        _factory.GitHub.Reset();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static bool SetsFlowCookie(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var cookies)
        && cookies.Any(c => c.StartsWith(".AppKitMcp.Flow=", StringComparison.Ordinal));

    [Fact]
    public async Task Mcp_without_a_token_answers_401_with_resource_metadata()
    {
        using var client = McpTestClient.Browser(_factory);

        var response = await McpTestClient.PostAsync(client, null, "tools/list");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(
            "Bearer resource_metadata=\"https://localhost/.well-known/oauth-protected-resource/mcp\"",
            response.Headers.WwwAuthenticate.ToString());
    }

    [Fact]
    public async Task Mcp_with_the_apps_own_jwt_answers_401()
    {
        using var signedIn = await _factory.SignedInClientAsync();
        using var client = McpTestClient.Browser(_factory);

        var response = await McpTestClient.PostAsync(client, signedIn.DefaultRequestHeaders.Authorization!.Parameter, "tools/list");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Api_with_an_mcp_token_answers_401()
    {
        var token = await McpTestClient.ConnectAsync(_factory, ReadWrite);
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/inbox");
        request.Headers.Authorization = new("Bearer", token);

        var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Login_page_offers_github_and_no_password()
    {
        using var browser = McpTestClient.Browser(_factory, "nb");

        var response = await McpTestClient.LoginPageAsync(browser, McpTestClient.AuthorizeUrl(McpTestClient.Pkce().Challenge, ReadWrite));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync(Ct);
        Assert.Equal("Sign in with GitHub", Assert.Single(McpTestClient.Links(html)).Text);
        Assert.Contains("Sign in with the GitHub account that owns Tumo Issues.", html, StringComparison.Ordinal);
        Assert.DoesNotContain("type=\"password\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Owner_connects_through_github_and_the_github_tokens_are_stored()
    {
        _factory.GitHub.AccessToken = "gho_from_mcp_sign_in";

        var token = await McpTestClient.ConnectAsync(_factory, ReadWrite);

        using var client = McpTestClient.Browser(_factory);
        var tools = await McpTestClient.PostAsync(client, token, "tools/list");
        Assert.Equal(HttpStatusCode.OK, tools.StatusCode);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var owner = await db.Users.SingleAsync(u => u.GitHubId == FakeGitHub.Owner.Id, Ct);
        var stored = await scope.ServiceProvider.GetRequiredService<IGitHubUserTokens>().GetAccessTokenAsync(owner.Id, Ct);
        Assert.Equal("gho_from_mcp_sign_in", stored);
    }

    [Fact]
    public async Task Github_user_outside_the_allowlist_cannot_connect()
    {
        _factory.GitHub.User = FakeGitHub.Stranger;
        using var browser = McpTestClient.Browser(_factory);

        var callback = await McpTestClient.SignInWithGitHubAsync(browser, McpTestClient.AuthorizeUrl(McpTestClient.Pkce().Challenge, ReadWrite));

        Assert.Equal(HttpStatusCode.Forbidden, callback.StatusCode);
        Assert.Contains("Your account cannot connect apps to Tumo Issues.", await callback.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.False(SetsFlowCookie(callback));
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.Users.AnyAsync(u => u.GitHubId == FakeGitHub.Stranger.Id, Ct));
    }

    [Fact]
    public async Task External_start_is_rate_limited()
    {
        // A host of its own, so the other tests' sign-ins do not count.
        await using var host = _factory.StartAgain();
        using var browser = McpTestClient.Browser(host);
        var start = "/oauth/external/github?ReturnUrl=" + Uri.EscapeDataString(McpTestClient.AuthorizeUrl(McpTestClient.Pkce().Challenge, ReadWrite));

        for (var i = 0; i < 20; i++)
            Assert.Equal(HttpStatusCode.Redirect, (await browser.GetAsync(start, Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.TooManyRequests, (await browser.GetAsync(start, Ct)).StatusCode);
    }

    [Fact]
    public async Task Connections_need_the_owners_session()
    {
        await McpTestClient.ConnectAsync(_factory, ReadWrite);
        using var anonymous = _factory.CreateClient();
        using var signedIn = await _factory.SignedInClientAsync();

        var refused = await anonymous.GetAsync(new Uri("/api/mcp/connections", UriKind.Relative), Ct);
        var listed = await signedIn.GetAsync(new Uri("/api/mcp/connections", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        var connections = await listed.Content.ReadFromJsonAsync<JsonElement[]>(Ct);
        Assert.Contains(connections!, c => c.GetProperty("clientName").GetString() == "Claude Code"
            && c.GetProperty("clientHost").GetString() == "claude.ai");
    }
}
