namespace TumoIssues.Api.GitHub;

/// <summary>The GitHub App settings, bound from the <c>GitHub</c> section. They are checked when the client first needs them.</summary>
public sealed class GitHubAppOptions
{
    /// <summary>The App ID. It is a string so an empty placeholder binds.</summary>
    public string AppId { get; set; } = "";

    /// <summary>The App private key as PEM. Escaped <c>\n</c> sequences are accepted.</summary>
    public string PrivateKey { get; set; } = "";

    public string ApiUrl { get; set; } = "https://api.github.com";
}
