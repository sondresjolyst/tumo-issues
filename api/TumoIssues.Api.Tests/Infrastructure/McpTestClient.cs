using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Xunit;

namespace TumoIssues.Api.Tests.Infrastructure;

/// <summary>
/// Connects as Claude Code would: authorize, the login page, GitHub sign-in against the fake, consent and the token
/// request. The client metadata document is served by <see cref="MetadataHandler"/>, so no test reaches claude.ai.
/// </summary>
public static partial class McpTestClient
{
    public const string ClientId = "https://claude.ai/oauth/claude-code-client-metadata";
    public const string Origin = "https://localhost";
    public const string ResourceUrl = Origin + "/mcp";

    /// <summary>A loopback redirect on a random port, as Claude Code sends it.</summary>
    public const string Redirect = "http://localhost:53123/callback";

    /// <summary>The same document as Claude Code's, with the two portless loopback redirects.</summary>
    private const string Document = $$"""
        {
          "client_id": "{{ClientId}}",
          "client_name": "Claude Code",
          "redirect_uris": ["http://localhost/callback", "http://127.0.0.1/callback"],
          "grant_types": ["authorization_code", "refresh_token"],
          "response_types": ["code"],
          "token_endpoint_auth_method": "none"
        }
        """;

    [GeneratedRegex("<input type=\"hidden\" name=\"([^\"]*)\" value=\"([^\"]*)\">")]
    private static partial Regex HiddenInput();

    [GeneratedRegex("<a class=\"[^\"]*\" href=\"([^\"]*)\">([^<]*)</a>")]
    private static partial Regex Link();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Serves Claude Code's metadata document to the client resolver of AppKit.Mcp.</summary>
    public sealed class MetadataHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(request.RequestUri!.AbsoluteUri == ClientId
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Document, Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    /// <summary>A browser on the https origin that keeps cookies and does not follow redirects.</summary>
    public static HttpClient Browser(ApiFactory factory, string? language = null)
    {
        var browser = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri(Origin), AllowAutoRedirect = false });
        if (language is not null)
            browser.DefaultRequestHeaders.AcceptLanguage.ParseAdd(language);
        return browser;
    }

    public static (string Verifier, string Challenge) Pkce()
    {
        var verifier = Base64UrlTextEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        return (verifier, Base64UrlTextEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
    }

    public static string AuthorizeUrl(string challenge, string scope) =>
        "/oauth/authorize" + QueryString.Create(new Dictionary<string, string?>
        {
            ["response_type"] = "code",
            ["client_id"] = ClientId,
            ["redirect_uri"] = Redirect,
            ["scope"] = scope,
            ["state"] = "state-1",
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
            ["resource"] = ResourceUrl,
        });

    /// <summary>The links on a page, as href and text.</summary>
    public static List<(string Href, string Text)> Links(string html) =>
        [.. Link().Matches(html).Select(m => (WebUtility.HtmlDecode(m.Groups[1].Value), WebUtility.HtmlDecode(m.Groups[2].Value)))];

    /// <summary>Opens the login page for <paramref name="authorizeUrl"/> and returns it.</summary>
    public static async Task<HttpResponseMessage> LoginPageAsync(HttpClient browser, string authorizeUrl)
    {
        var toLogin = await browser.GetAsync(authorizeUrl, Ct);
        Assert.Equal(HttpStatusCode.Redirect, toLogin.StatusCode);
        return await browser.GetAsync(toLogin.Headers.Location!.OriginalString, Ct);
    }

    /// <summary>
    /// Follows the GitHub link of the login page, comes back from the fake GitHub with a code, and returns the
    /// callback's answer. The fake signs in whoever <c>factory.GitHub.User</c> is.
    /// </summary>
    public static async Task<HttpResponseMessage> SignInWithGitHubAsync(HttpClient browser, string authorizeUrl)
    {
        var login = await LoginPageAsync(browser, authorizeUrl);
        var link = Links(await login.Content.ReadAsStringAsync(Ct)).Single(l => l.Text == "Sign in with GitHub");
        var toGitHub = await browser.GetAsync(link.Href, Ct);
        Assert.Equal(HttpStatusCode.Redirect, toGitHub.StatusCode);
        var state = QueryHelpers.ParseQuery(toGitHub.Headers.Location!.Query)["state"].ToString();
        return await browser.GetAsync("/oauth/external/github/callback" + QueryString.Create("code", "fake-code").Add("state", state), Ct);
    }

    /// <summary>Connects as the user the fake GitHub signs in, approves <paramref name="scope"/> and returns the access token.</summary>
    public static async Task<string> ConnectAsync(ApiFactory factory, string scope)
    {
        using var browser = Browser(factory);
        var (verifier, challenge) = Pkce();
        var authorizeUrl = AuthorizeUrl(challenge, scope);

        var callback = await SignInWithGitHubAsync(browser, authorizeUrl);
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        var toConsent = await browser.GetAsync(callback.Headers.Location!.OriginalString, Ct);
        Assert.Equal(HttpStatusCode.Redirect, toConsent.StatusCode);
        var consent = await browser.GetAsync(toConsent.Headers.Location!.OriginalString, Ct);
        Assert.Equal(HttpStatusCode.OK, consent.StatusCode);
        var decision = HiddenInput().Matches(await consent.Content.ReadAsStringAsync(Ct))
            .Select(m => new KeyValuePair<string, string>(WebUtility.HtmlDecode(m.Groups[1].Value), WebUtility.HtmlDecode(m.Groups[2].Value)))
            .Append(new("decision", "allow"));
        var allowed = await browser.PostAsync("/oauth/consent", new FormUrlEncodedContent(decision), Ct);
        Assert.Equal(HttpStatusCode.Redirect, allowed.StatusCode);
        var code = QueryHelpers.ParseQuery(allowed.Headers.Location!.Query)["code"].ToString();

        var token = await browser.PostAsync("/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = ClientId,
            ["code"] = code,
            ["redirect_uri"] = Redirect,
            ["code_verifier"] = verifier,
        }), Ct);
        Assert.Equal(HttpStatusCode.OK, token.StatusCode);
        using var json = JsonDocument.Parse(await token.Content.ReadAsStringAsync(Ct));
        return json.RootElement.GetProperty("access_token").GetString()!;
    }

    /// <summary>Posts one JSON-RPC request to the MCP endpoint with <paramref name="token"/>.</summary>
    public static async Task<HttpResponseMessage> PostAsync(HttpClient client, string? token, string method, string parameters = "{}")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent($$"""{"jsonrpc":"2.0","id":1,"method":"{{method}}","params":{{parameters}}}""", Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        if (token is not null)
            request.Headers.Authorization = new("Bearer", token);
        return await client.SendAsync(request, Ct);
    }
}
