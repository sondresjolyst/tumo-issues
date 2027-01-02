using SjolystInnovation.AppKit.GitHub;

namespace TumoIssues.Api.GitHub;

/// <summary>The codes and HTTP answers for the failures of an owner's GitHub write, see <see cref="IGitHubUserClient"/>.</summary>
public static class GitHubErrors
{
    public const string SignInNeeded = "githubSignInNeeded";
    public const string Unavailable = "githubUnavailable";
    public const string Forbidden = "githubForbidden";
    public const string Rejected = "githubRejected";
    public const string IssueGone = "issueGone";

    /// <summary>The code for a failure of the GitHub call, or null for any other exception.</summary>
    public static string? CodeOf(Exception ex) => ex switch
    {
        GitHubSignInNeededException => SignInNeeded,
        GitHubUnavailableException => Unavailable,
        GitHubNotFoundException => IssueGone,
        GitHubForbiddenException => Forbidden,
        GitHubRejectedException => Rejected,
        _ => null,
    };

    /// <summary>The answer for an owner write that failed with <paramref name="code"/>.</summary>
    public static IResult ToResult(string? code) => Results.Json(new { code }, statusCode: code switch
    {
        IssueGone => StatusCodes.Status404NotFound,
        Forbidden => StatusCodes.Status403Forbidden,
        Rejected => StatusCodes.Status422UnprocessableEntity,
        _ => StatusCodes.Status503ServiceUnavailable,
    });

    /// <summary>The answer for a failure of the GitHub call, or null for any other exception.</summary>
    public static IResult? ToResult(Exception ex) => ex switch
    {
        GitHubSignInNeededException => Results.Json(new { code = SignInNeeded }, statusCode: StatusCodes.Status409Conflict),
        GitHubUnavailableException => Results.Json(new { code = Unavailable }, statusCode: StatusCodes.Status503ServiceUnavailable),
        GitHubNotFoundException => Results.NotFound(),
        GitHubForbiddenException => Results.Json(new { code = Forbidden }, statusCode: StatusCodes.Status403Forbidden),
        GitHubRejectedException => Results.Json(new { code = Rejected }, statusCode: StatusCodes.Status422UnprocessableEntity),
        _ => null,
    };
}
