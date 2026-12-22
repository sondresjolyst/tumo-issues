using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Runner;
using TumoIssues.Api.Sync;
using TumoIssues.Api.Tests.Fakes;
using Xunit;

namespace TumoIssues.Api.Tests.Infrastructure;

/// <summary>
/// Hosts the API on a database of its own in the shared Postgres container, with GitHub replaced by
/// <see cref="GitHub"/>. Use it as a class fixture, so each test class gets a fresh database. The catch-up service
/// and the owner write loop do not run, so they cannot race the tests. Tests run queued writes with
/// <see cref="DrainAsync"/>. Add a service back with <c>WithWebHostBuilder</c> to test it.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string JwtKey = "test-signing-key-that-is-at-least-32-bytes";
    public const string RedirectUri = "https://issues.test/login/callback";
    public const string WebhookSecret = "test-webhook-secret";

    /// <summary>A route mapped with no authorization of its own, to prove the fallback policy covers it.</summary>
    public const string UnmarkedRoute = "/api/test/unmarked";

    /// <summary>The GitHub App key. The fake does not check the App JWT, so one key serves every host.</summary>
    private static readonly string AppPrivateKey = CreateAppPrivateKey();

    private readonly PostgresFixture? _postgres;
    private readonly long[] _allowedUserIds = [FakeGitHub.Owner.Id];
    private readonly Dictionary<long, string> _tokens = [];

    public ApiFactory(PostgresFixture postgres) => _postgres = postgres;

    private ApiFactory(string connectionString, FakeGitHub gitHub, long[] allowedUserIds)
    {
        ConnectionString = connectionString;
        GitHub = gitHub;
        _allowedUserIds = allowedUserIds;
    }

    public FakeGitHub GitHub { get; } = new();

    /// <summary>The time the API sees. It is the real time until a test sets <see cref="TestClock.Now"/>.</summary>
    public TestClock Clock { get; } = new();

    public string ConnectionString { get; private set; } = "";

    public async ValueTask InitializeAsync()
    {
        if (_postgres is not null)
            ConnectionString = await _postgres.CreateDatabaseAsync();
    }

    /// <summary>
    /// A second host on the same database and the same fake, as after a restart of the API. Pass
    /// <paramref name="allowedUserIds"/> to restart with another <c>GitHub:AllowedUserIds</c>.
    /// </summary>
    public ApiFactory StartAgain(long[]? allowedUserIds = null) => new(ConnectionString, GitHub, allowedUserIds ?? _allowedUserIds);

    private static string CreateAppPrivateKey()
    {
        using var key = RSA.Create(2048);
        return key.ExportRSAPrivateKeyPem();
    }

    /// <summary>The body the app posts to the GitHub sign-in endpoint.</summary>
    public static object SignInBody(string code = "fake-code") =>
        new { code, codeVerifier = "fake-verifier", redirectUri = RedirectUri };

    /// <summary>
    /// A client with the access token of <see cref="FakeGitHub.User"/>, from a sign-in through the real endpoint
    /// against the fake. The token is reused per GitHub user within this host, so tests stay under the sign-in
    /// rate limit. <see cref="ForgetSignIns"/> makes the next call sign in again.
    /// </summary>
    public async Task<HttpClient> SignedInClientAsync()
    {
        var gitHubId = GitHub.User.Id;
        if (!_tokens.TryGetValue(gitHubId, out var token))
        {
            using var anonymous = CreateClient();
            var response = await anonymous.PostAsJsonAsync("/api/auth/external/github", SignInBody());
            response.EnsureSuccessStatusCode();
            token = (await response.Content.ReadFromJsonAsync<SignInTokens>())!.Token;
            _tokens[gitHubId] = token;
        }
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    /// <summary>The runner of queued GitHub writes. Its loop does not run in tests.</summary>
    public OwnerWriteRunner Runner => Services.GetRequiredService<OwnerWriteRunner>();

    /// <summary>Runs every queued write that is due, one at a time, and returns how many ran.</summary>
    public Task<int> DrainAsync() => Runner.DrainAsync(TestContext.Current.CancellationToken);

    /// <summary>Drops the reused tokens of <see cref="SignedInClientAsync"/>.</summary>
    public void ForgetSignIns() => _tokens.Clear();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:DefaultConnection", ConnectionString);
        builder.UseSetting("Jwt:Key", JwtKey);
        builder.UseSetting("GitHub:ClientId", "Iv23test");
        builder.UseSetting("GitHub:ClientSecret", "test-client-secret");
        builder.UseSetting("GitHub:WebhookSecret", WebhookSecret);
        for (var i = 0; i < _allowedUserIds.Length; i++)
            builder.UseSetting($"GitHub:AllowedUserIds:{i}", _allowedUserIds[i].ToString(CultureInfo.InvariantCulture));
        builder.UseSetting("GitHub:ApiUrl", "https://api.github.test/");
        builder.UseSetting("GitHub:WebUrl", "https://github.test/");
        builder.UseSetting("GitHub:AppId", "12345");
        builder.UseSetting("GitHub:PrivateKey", AppPrivateKey);
        builder.UseSetting("Mcp:Issuer", McpTestClient.Origin + "/");
        builder.UseSetting("Mcp:ResourceUrl", McpTestClient.ResourceUrl);
        builder.UseSetting("Mcp:AllowedClientHosts:0", "claude.ai");
        builder.UseSetting("Mcp:AllowedRedirectUris:0", "http://localhost/callback");
        builder.ConfigureServices(services =>
        {
            services.AddHttpClient("GitHubOAuthClient").ConfigurePrimaryHttpMessageHandler(() => GitHub);
            services.AddHttpClient(GitHubAppClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => GitHub);
            services.AddHttpClient(GitHubUserClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => GitHub);
            // The client resolver of AppKit.Mcp is internal, so its named client gets the stub instead.
            services.AddHttpClient("AppKitMcp.Cimd").ConfigurePrimaryHttpMessageHandler(() => new McpTestClient.MetadataHandler());
            services.AddSingleton<TimeProvider>(Clock);
            foreach (var loop in services.Where(d => d.ServiceType == typeof(IHostedService)
                && (d.ImplementationType == typeof(CatchUpService) || d.ImplementationType == typeof(OwnerWriteService))).ToList())
                services.Remove(loop);
            services.AddSingleton<IEndpoint, UnmarkedEndpoint>();
        });
    }

    private sealed class UnmarkedEndpoint : IEndpoint
    {
        public void Map(IEndpointRouteBuilder app) => app.MapGet(UnmarkedRoute, () => Results.Ok());
    }

    public sealed record SignInTokens(string Token, string RefreshToken);
}
