using System.Globalization;
using System.Text.RegularExpressions;

namespace TumoIssues.Api.Features.Rules;

/// <summary>
/// The issues a pull request body closes, the way GitHub reads Closes, Fixes and Resolves. References to another
/// repository and references inside code are left out. Any change to what it reads needs a higher
/// <see cref="PullRequestLinks.RulesVersion"/>.
/// </summary>
public static partial class ClosingReferences
{
    public static IReadOnlySet<int> Parse(string? body, string repositoryFullName)
    {
        var numbers = new HashSet<int>();
        if (string.IsNullOrEmpty(body))
            return numbers;

        var text = InlineCode().Replace(FencedBlock().Replace(body, " "), " ");
        foreach (Match match in Reference().Matches(text))
        {
            var repo = match.Groups["repo"];
            if (repo.Success && !string.Equals(repo.Value, repositoryFullName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (int.TryParse(match.Groups["n"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                numbers.Add(number);
        }
        return numbers;
    }

    [GeneratedRegex(@"\b(?:close[sd]?|fix(?:e[sd])?|resolve[sd]?):?\s+(?:(?<repo>[\w.-]+/[\w.-]+)#|https://github\.com/(?<repo>[\w.-]+/[\w.-]+)/issues/|#)(?<n>\d+)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Reference();

    /// <summary>A fenced code block. One left open runs to the end of the text, as in Markdown.</summary>
    [GeneratedRegex(@"^[ \t]{0,3}(?<fence>```|~~~).*?(?:^[ \t]{0,3}\k<fence>|\z)", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex FencedBlock();

    [GeneratedRegex(@"(?<ticks>`+).+?\k<ticks>", RegexOptions.Singleline)]
    private static partial Regex InlineCode();
}
