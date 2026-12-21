using System.Text.RegularExpressions;

namespace TumoIssues.Api.Features.Inbox;

/// <summary>Turns a comment's Markdown into the short plain text the inbox shows.</summary>
public static partial class Excerpt
{
    public const int MaxLength = 140;

    public static string From(string markdown)
    {
        var text = HtmlComment().Replace(markdown, "");
        text = HtmlTag().Replace(text, "");
        text = FenceLine().Replace(text, "");
        text = Image().Replace(text, "$1");
        text = Link().Replace(text, "$1");
        text = InlineCode().Replace(text, "$1");
        text = text.Replace("`", "", StringComparison.Ordinal);
        text = Heading().Replace(text, "");
        text = Quote().Replace(text, "");
        text = ListMarker().Replace(text, "");
        text = EmphasisRun().Replace(text, "");
        text = EmphasisUnderscore().Replace(text, "");
        text = Whitespace().Replace(text, " ").Trim();
        if (text.Length <= MaxLength)
            return text;
        var cut = char.IsHighSurrogate(text[MaxLength - 1]) ? MaxLength - 1 : MaxLength;
        return text[..cut];
    }

    [GeneratedRegex(@"^[ \t]*(```|~~~).*$", RegexOptions.Multiline)]
    private static partial Regex FenceLine();

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex HtmlComment();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlTag();

    [GeneratedRegex(@"^[ \t]*(?:[-*+]|\d+\.)[ \t]+", RegexOptions.Multiline)]
    private static partial Regex ListMarker();

    [GeneratedRegex(@"!\[([^\]]*)\]\([^)]*\)")]
    private static partial Regex Image();

    [GeneratedRegex(@"\[([^\]]*)\]\([^)]*\)")]
    private static partial Regex Link();

    [GeneratedRegex(@"`([^`]*)`")]
    private static partial Regex InlineCode();

    [GeneratedRegex(@"^[ \t]{0,3}#{1,6}[ \t]+", RegexOptions.Multiline)]
    private static partial Regex Heading();

    [GeneratedRegex(@"^[ \t]*>[ \t]?", RegexOptions.Multiline)]
    private static partial Regex Quote();

    [GeneratedRegex(@"\*+|~~")]
    private static partial Regex EmphasisRun();

    /// <summary>An underscore at a word edge is emphasis. One inside a word, as in snake_case, stays.</summary>
    [GeneratedRegex(@"(?<!\w)_+|_+(?!\w)")]
    private static partial Regex EmphasisUnderscore();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
