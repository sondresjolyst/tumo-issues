using TumoIssues.Api.Features.Rules;
using Xunit;

namespace TumoIssues.Api.Tests.Features;

public sealed class ClosingReferencesTests
{
    private const string Repo = "sondresjolyst/repo-a";

    [Theory]
    [InlineData("Closes #12")]
    [InlineData("fixes: #12")]
    [InlineData("RESOLVED #12")]
    [InlineData("fix sondresjolyst/repo-a#12")]
    [InlineData("Fixes https://github.com/sondresjolyst/repo-a/issues/12")]
    public void Parse_finds_every_keyword_form(string body) =>
        Assert.Equal(new HashSet<int> { 12 }, ClosingReferences.Parse(body, Repo));

    [Fact]
    public void Parse_finds_several_references() =>
        Assert.Equal(new HashSet<int> { 12, 15 }, ClosingReferences.Parse("Closes #12, fixes #15", Repo));

    [Theory]
    [InlineData("Fixes other/repo#3")]
    [InlineData("Before\n```\nCloses #4\n```\nAfter")]
    [InlineData("Run `fixes #5` here")]
    [InlineData("hotfixes #6")]
    [InlineData("Closes #")]
    [InlineData("Refs #7")]
    public void Parse_ignores_other_repos_code_and_partial_words(string body) =>
        Assert.Empty(ClosingReferences.Parse(body, Repo));
}
