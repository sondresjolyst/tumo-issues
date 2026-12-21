using TumoIssues.Api.Features.Inbox;
using Xunit;

namespace TumoIssues.Api.Tests.Features;

public sealed class ExcerptTests
{
    [Theory]
    [InlineData("**Bold** and _italic_ and ~~gone~~", "Bold and italic and gone")]
    [InlineData("# Title\n## Sub\ntext", "Title Sub text")]
    [InlineData("![screenshot](https://x.test/a.png) after", "screenshot after")]
    [InlineData("Read [the guide](https://x.test/guide) now", "Read the guide now")]
    [InlineData("Use `dotnet test` here", "Use dotnet test here")]
    [InlineData("Before\n```csharp\nvar x = 1;\n```\nAfter", "Before var x = 1; After")]
    [InlineData("> quoted\n> more", "quoted more")]
    [InlineData("set my_snake_case_name", "set my_snake_case_name")]
    [InlineData("<!-- note -->Hi <b>there</b>\n- one\n* two\n1. three", "Hi there one two three")]
    [InlineData("  lots \n\n of\t space  ", "lots of space")]
    public void Strips_markdown_to_plain_text(string markdown, string expected) =>
        Assert.Equal(expected, Excerpt.From(markdown));

    [Fact]
    public void Cuts_at_140_characters()
    {
        var text = Excerpt.From(new string('a', 300));

        Assert.Equal(140, text.Length);
    }

    [Fact]
    public void Does_not_split_a_surrogate_pair_at_the_cut()
    {
        var text = Excerpt.From(new string('a', 139) + "\U0001F600 tail");

        Assert.Equal(139, text.Length);
    }
}
