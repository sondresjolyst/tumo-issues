using System.Buffers;
using System.Security.Cryptography;
using System.Text;

namespace TumoIssues.Api.Features.Webhooks;

/// <summary>The webhook settings, bound from the <c>GitHub</c> section.</summary>
public sealed class WebhookOptions
{
    /// <summary>The secret GitHub signs each delivery with. While it is empty every delivery is refused.</summary>
    public string WebhookSecret { get; set; } = "";

    /// <summary>The GitHub web address, used for repository links a payload leaves out.</summary>
    public string WebUrl { get; set; } = "https://github.com";
}

/// <summary>Checks the <c>X-Hub-Signature-256</c> header GitHub sends with each delivery.</summary>
public static class WebhookSignature
{
    public const string HeaderName = "X-Hub-Signature-256";

    private const string Prefix = "sha256=";
    private const int HashBytes = 32;

    /// <summary>
    /// Whether <paramref name="header"/> is <c>sha256=</c> and the hex HMAC SHA-256 of <paramref name="body"/>
    /// with <paramref name="secret"/>. An empty secret never matches, so an unset secret cannot be signed with.
    /// </summary>
    public static bool IsValid(string? secret, ReadOnlySpan<byte> body, string? header)
    {
        if (string.IsNullOrWhiteSpace(secret) || header is null || !header.StartsWith(Prefix, StringComparison.Ordinal))
            return false;

        var hex = header.AsSpan(Prefix.Length);
        if (hex.Length != HashBytes * 2)
            return false;

        Span<byte> given = stackalloc byte[HashBytes];
        if (Convert.FromHexString(hex, given, out _, out var written) != OperationStatus.Done || written != HashBytes)
            return false;

        Span<byte> expected = stackalloc byte[HashBytes];
        HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body, expected);
        return CryptographicOperations.FixedTimeEquals(given, expected);
    }
}
