using System.Text;

namespace TumoIssues.Api.Features.Board;

/// <summary>Fractional rank keys. Keys sort by ordinal string order and never end in the first digit.</summary>
public static class RankKeys
{
    public const string Digits = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";

    /// <summary>A key strictly between the two, where null means the open end.</summary>
    public static string Between(string? above, string? below)
    {
        if (above is not null && below is not null && string.CompareOrdinal(above, below) >= 0)
            throw new ArgumentException("The upper neighbour must sort before the lower one.");

        var key = Midpoint(above ?? "", below);
        if (key.EndsWith(Digits[0]))
            throw new ArgumentException("No key fits between these neighbours.");
        return key;
    }

    /// <summary>Increasing keys of equal length, evenly spread, none ending in the first digit.</summary>
    public static IReadOnlyList<string> Sequence(int count)
    {
        if (count <= 0) return [];

        // Pick a length whose step is at least 2, so adding 1 to a key never reaches the next one.
        long space = Digits.Length;
        var length = 1;
        while (space / (count + 1) < 2)
        {
            space *= Digits.Length;
            length++;
        }

        var step = space / (count + 1);
        var keys = new List<string>(count);
        for (var i = 1; i <= count; i++)
        {
            var value = i * step;
            if (value % Digits.Length == 0) value++;
            keys.Add(Encode(value, length));
        }
        return keys;
    }

    private static string Encode(long value, int length)
    {
        var chars = new char[length];
        for (var i = length - 1; i >= 0; i--)
        {
            chars[i] = Digits[(int)(value % Digits.Length)];
            value /= Digits.Length;
        }
        return new string(chars);
    }

    private static string Midpoint(string a, string? b)
    {
        if (b is not null)
        {
            var n = 0;
            while (n < b.Length && (n < a.Length ? a[n] : Digits[0]) == b[n]) n++;
            if (n == b.Length) throw new ArgumentException("No key fits between these neighbours.");
            if (n > 0) return b[..n] + Midpoint(a.Length > n ? a[n..] : "", b[n..]);
        }

        var da = a.Length == 0 ? 0 : Digits.IndexOf(a[0]);
        var db = b is null ? Digits.Length : Digits.IndexOf(b[0]);
        if (db - da > 1) return Digits[(da + db) / 2].ToString();
        if (b is not null && b.Length > 1) return b[..1];
        return Digits[da] + Midpoint(a.Length == 0 ? "" : a[1..], null);
    }
}
