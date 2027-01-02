using System.Text.Json.Serialization;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Serilog;
using SjolystInnovation.AppKit.Auth;
using SjolystInnovation.AppKit.GitHub;
using SjolystInnovation.AppKit.Hosting;
using TumoIssues.Api.Features.Board;
using TumoIssues.Api.Features.Issues;
using TumoIssues.Api.Features.Mcp;
using TumoIssues.Api.Features.Rules;
using TumoIssues.Api.Features.Webhooks;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;
using TumoIssues.Api.Runner;
using TumoIssues.Api.Sync;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSerilog(logger => logger
    .ReadFrom.Configuration(builder.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.Console());

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")));

// The stored GitHub tokens are encrypted with these keys, so they must outlive the pod.
builder.Services.AddDataProtection()
    .SetApplicationName("TumoIssues")
    .PersistKeysToDbContext<AppDbContext>()
    .ProtectKeysWithConfiguredCertificate(builder.Configuration);

builder.Services.AddAppKitIdentity<User, AppDbContext>();
builder.Services.AddAppKitAuth<AppDbContext>(builder.Configuration.GetSection("Jwt"));
builder.Services.AddAppKitGitHubSignIn(builder.Configuration.GetSection("GitHub"), User.FromGitHub, User.UpdateFromGitHub);
builder.Services.Configure<OwnerOptions>(builder.Configuration.GetSection("GitHub"));
builder.Services.AddGitHubAppClient(builder.Configuration.GetSection("GitHub"));
builder.Services.AddSingleton<SyncQueue>();
builder.Services.AddScoped<BoardRanks>();
builder.Services.AddScoped<IssueWriter>();
builder.Services.AddScoped<RuleEvents>();
builder.Services.AddScoped<CloseRule>();
builder.Services.AddScoped<RuleEngine>();
builder.Services.AddSingleton<OwnerWriteWaiter>();
builder.Services.AddScoped<OwnerWriteRequests>();
builder.Services.AddScoped<ActionServices>();
builder.Services.Configure<IssueActionOptions>(builder.Configuration.GetSection("IssueActions"));
builder.Services.AddSingleton<OwnerWriteRunner>();
builder.Services.AddSingleton<IOwnerWriteSignal>(sp => sp.GetRequiredService<OwnerWriteRunner>());
builder.Services.AddHostedService<OwnerWriteService>();
builder.Services.AddOptions<SyncOptions>()
    .Bind(builder.Configuration.GetSection("Sync"))
    .Validate(o => o.Interval > TimeSpan.Zero, "Sync:Interval must be longer than zero.")
    .ValidateOnStart();
builder.Services.AddSingleton<CatchUpSync>();
builder.Services.AddHostedService<CatchUpService>();
builder.Services.Configure<WebhookOptions>(builder.Configuration.GetSection("GitHub"));
builder.Services.AddScoped<IssueEventHandler>();
builder.Services.AddScoped<CommentEventHandler>();
builder.Services.AddScoped<PullRequestEventHandler>();
builder.Services.AddScoped<LabelEventHandler>();
builder.Services.AddScoped<RepositoryEventHandler>();
builder.Services.AddScoped<WebhookDispatcher>();

builder.Services.AddProblemDetails();
builder.Services.AddMemoryCache();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddValidatorsFromAssemblyContaining<Program>();

// A user stays active only while their GitHub ID is in the allowlist, so removing it ends their sessions.
// The monitor is set right after Build, before the first request can reach the check.
IOptionsMonitor<OwnerOptions>? owner = null;
bool IsActive(User user) => !user.IsDeleted && owner!.CurrentValue.IsOwner(user.GitHubId);

builder.Services.AddAppKitJwtBearer<User>(IsActive);
builder.Services.AddTumoIssuesMcp(builder.Configuration, IsActive);
builder.Services.Configure<McpToolOptions>(builder.Configuration.GetSection("McpTools"));
builder.Services.AddScoped<AgentWrites>();
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

builder.Services.AddAppKitHealthChecks<AppDbContext>();

var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy
    .WithOrigins(allowedOrigins)
    .AllowAnyMethod()
    .AllowAnyHeader()));

builder.Services.AddAppKitRateLimiting(builder.Configuration.GetSection("RateLimiting"));

var app = builder.Build();
owner = app.Services.GetRequiredService<IOptionsMonitor<OwnerOptions>>();

await app.Services.MigrateAppKitDatabaseAsync<AppDbContext>(app.Configuration);
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await StartupSeeds.RunAsync(db, owner.CurrentValue, CancellationToken.None);
}

app.UseAppKitForwardedHeaders();
app.UseExceptionHandler();
app.UseAppKitSecurityHeaders();
app.UseAppKitHttps();

app.UseRouting();
app.UseAppKitRequestLogging();
app.UseCors();
// Before authentication, so the limits also reach /oauth/token, which OpenIddict answers there.
app.UseAppKitRateLimiting();
app.UseAuthentication();
app.UseAuthorization();
app.UseAppKitBadRequests();

app.MapEndpoints();
// People sign in only with GitHub, so the password endpoints are left out.
app.MapAppKitAuth<User, AppDbContext>(configure: o =>
    {
        o.IsActive = IsActive;
        o.PasswordSignIn = false;
    })
    .MapAppKitExternalSignIn<User, AppDbContext>()
    .AddEndpointFilter<SignInWakeFilter>();
app.MapTumoIssuesMcp();
app.MapAppKitHealthChecks();

await app.RunAsync();

public partial class Program;
