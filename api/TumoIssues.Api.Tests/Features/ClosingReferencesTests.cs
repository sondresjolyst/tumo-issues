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

    /// <summary>
    /// What version 1 of the rules reads from bodies of every kind it handles. Stored links are rebuilt only when
    /// <see cref="PullRequestLinks.RulesVersion"/> goes up, so a change here without a higher version leaves stored
    /// pull requests with links from the old rules.
    /// </summary>
    private static readonly (string Body, int[] Closes)[] RulesVersion1 =
    [
        ("Closes #1, fixes: #2 and RESOLVED #3", [1, 2, 3]),
        ("close #4 closed #5 fix #6 fixed #7 resolve #8", [4, 5, 6, 7, 8]),
        ("fix sondresjolyst/repo-a#9 and Fixes https://github.com/sondresjolyst/repo-a/issues/10", [9, 10]),
        ("Fixes other/repo#11 and fixes https://github.com/other/repo/issues/12", []),
        ("Before\n```\nCloses #13\n```\nAfter, fixes #14", [14]),
        ("~~~\nCloses #15\nnever closed", []),
        ("Run `fixes #16` here, ``fixes #17`` too, closes #18", [18]),
        ("hotfixes #19, Refs #20, Closes #, Fixes #21abc", []),
        ("Fixes #22\n\nFixes #22", [22]),
    ];

    [Fact]
    public void Parse_reads_what_RulesVersion_1_read_raise_RulesVersion_when_this_changes()
    {
        var changed = RulesVersion1
            .Where(c => !ClosingReferences.Parse(c.Body, Repo).SetEquals(c.Closes))
            .Select(c => c.Body)
            .ToList();

        Assert.True(changed.Count == 0,
            "ClosingReferences reads these bodies differently now. Raise PullRequestLinks.RulesVersion, so stored links "
            + "are rebuilt on the next start, and update this corpus to the new version: " + string.Join(" | ", changed));
        Assert.Equal(1, PullRequestLinks.RulesVersion);
    }
}
