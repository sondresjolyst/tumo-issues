using TumoIssues.Api.Features.Board;
using Xunit;

namespace TumoIssues.Api.Tests.Features;

public sealed class RankKeysTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData(null, "V")]
    [InlineData("V", null)]
    [InlineData("a", "b")]
    [InlineData("a", "a1")]
    [InlineData("Z", "a")]
    public void Between_is_strictly_between_its_neighbours(string? above, string? below)
    {
        var key = RankKeys.Between(above, below);

        if (above is not null) Assert.True(string.CompareOrdinal(above, key) < 0);
        if (below is not null) Assert.True(string.CompareOrdinal(key, below) < 0);
        Assert.False(key.EndsWith('0'));
    }

    [Fact]
    public void Repeated_inserts_at_the_same_spot_stay_ordered()
    {
        const string fixedKey = "V";
        var keys = new List<string>();
        string? above = null;

        for (var i = 0; i < 200; i++)
        {
            var key = RankKeys.Between(above, fixedKey);
            keys.Add(key);
            above = key;
        }

        for (var i = 1; i < keys.Count; i++)
            Assert.True(string.CompareOrdinal(keys[i - 1], keys[i]) < 0);
        Assert.True(string.CompareOrdinal(keys[^1], fixedKey) < 0);
        Assert.True(keys.Max(k => k.Length) < 50);
    }

    [Fact]
    public void Sequence_is_increasing_and_of_equal_length()
    {
        var keys = RankKeys.Sequence(500);

        Assert.Equal(500, keys.Count);
        Assert.Single(keys.Select(k => k.Length).Distinct());
        Assert.DoesNotContain(keys, k => k.EndsWith('0'));
        for (var i = 1; i < keys.Count; i++)
            Assert.True(string.CompareOrdinal(keys[i - 1], keys[i]) < 0);
    }

    [Theory]
    [InlineData("b", "a")]
    [InlineData("a", "a")]
    public void Between_refuses_crossed_neighbours(string above, string below) =>
        Assert.Throws<ArgumentException>(() => RankKeys.Between(above, below));
}
