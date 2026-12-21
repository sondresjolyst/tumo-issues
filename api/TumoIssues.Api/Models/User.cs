using Microsoft.AspNetCore.Identity;
using SjolystInnovation.AppKit.Auth;
using SjolystInnovation.AppKit.GitHub;

namespace TumoIssues.Api.Models;

/// <summary>The account of a person who signed in with GitHub.</summary>
public sealed class User : IdentityUser, IAppKitAccount, IPasswordResetUser
{
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
    public string? PasswordResetCodeHash { get; set; }
    public DateTime? PasswordResetCodeExpiration { get; set; }
    public int PasswordResetAttempts { get; set; }

    /// <summary>The numeric GitHub user ID.</summary>
    public long GitHubId { get; set; }

    /// <summary>The GitHub user name at the last sign-in.</summary>
    public string GitHubLogin { get; set; } = "";

    /// <summary>Makes the account for a first sign-in. The name splits at its first space, and a profile without a name uses the login.</summary>
    public static User FromGitHub(GitHubUser github)
    {
        ArgumentNullException.ThrowIfNull(github);
        var name = string.IsNullOrWhiteSpace(github.Name) ? github.Login : github.Name.Trim();
        var space = name.IndexOf(' ', StringComparison.Ordinal);
        return new User
        {
            GitHubId = github.Id,
            GitHubLogin = github.Login,
            FirstName = space < 0 ? name : name[..space],
            LastName = space < 0 ? "" : name[(space + 1)..].Trim(),
        };
    }

    /// <summary>Keeps the GitHub user name current after a rename on GitHub. Runs on every sign-in.</summary>
    public static void UpdateFromGitHub(User user, GitHubUser github)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(github);
        user.GitHubLogin = github.Login;
    }
}
