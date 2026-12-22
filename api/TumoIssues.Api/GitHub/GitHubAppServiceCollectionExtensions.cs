using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace TumoIssues.Api.GitHub;

public static class GitHubAppServiceCollectionExtensions
{
    /// <summary>How long one GitHub request may take before it counts as unanswered.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Adds <see cref="IGitHubAppClient"/> as a singleton, because it holds the installation token, and the scoped
    /// <see cref="IGitHubUserClient"/> that writes with the token of the signed-in owner.
    /// The settings are checked when the client first needs them, so the app starts with empty placeholders.
    /// </summary>
    public static IServiceCollection AddGitHubAppClient(this IServiceCollection services, IConfiguration section)
    {
        services.Configure<GitHubAppOptions>(section);
        services.TryAddSingleton(TimeProvider.System);
        services.AddHttpClient(GitHubAppClient.HttpClientName, (sp, client) =>
            {
                var apiUrl = sp.GetRequiredService<IOptions<GitHubAppOptions>>().Value.ApiUrl;
                client.BaseAddress = new Uri(apiUrl.TrimEnd('/') + "/");
                client.Timeout = RequestTimeout;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) });
        services.AddHttpClient(GitHubUserClient.HttpClientName, (sp, client) =>
            {
                var apiUrl = sp.GetRequiredService<IOptions<GitHubAppOptions>>().Value.ApiUrl;
                client.BaseAddress = new Uri(apiUrl.TrimEnd('/') + "/");
                client.Timeout = RequestTimeout;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) });
        services.AddHttpContextAccessor();
        services.AddScoped<ActingUser>();
        services.AddScoped<GitHubRequestMarker>();
        services.AddScoped<IActingUser>(sp => sp.GetRequiredService<ActingUser>());
        services.AddScoped<IGitHubUserClient>(sp => ActivatorUtilities.CreateInstance<GitHubUserClient>(
            sp, sp.GetRequiredService<IHttpClientFactory>().CreateClient(GitHubUserClient.HttpClientName)));
        services.AddSingleton<IGitHubAppClient>(sp => ActivatorUtilities.CreateInstance<GitHubAppClient>(
            sp, sp.GetRequiredService<IHttpClientFactory>().CreateClient(GitHubAppClient.HttpClientName)));
        return services;
    }
}
