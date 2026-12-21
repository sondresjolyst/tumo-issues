using System.Globalization;
using System.Net;
using System.Text;

namespace TumoIssues.Api.GitHub;

/// <summary>Tells a GitHub rate limit from a plain refusal. Both GitHub clients map their 403 and 429 answers with it.</summary>
internal static class GitHubRateLimit
{
    private const int BodyPeekBytes = 512;
    private static readonly TimeSpan SecondaryLimitWait = TimeSpan.FromSeconds(60);

    /// <summary>How long to wait when the 403 or 429 answer is a rate limit, or null when it is a refusal.</summary>
    public static async Task<TimeSpan?> WaitAsync(HttpResponseMessage response, DateTimeOffset now, CancellationToken ct)
    {
        var remaining = HeaderValue(response, "x-ratelimit-remaining");
        var retryAfter = HeaderValue(response, "retry-after");
        TimeSpan? wait = null;
        if (long.TryParse(retryAfter, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
            wait = TimeSpan.FromSeconds(seconds);
        else if (remaining == "0" && long.TryParse(HeaderValue(response, "x-ratelimit-reset"), NumberStyles.None, CultureInfo.InvariantCulture, out var reset))
            wait = TimeSpan.FromSeconds(Math.Max(0, reset - now.ToUnixTimeSeconds()));

        var limited = remaining == "0" || retryAfter is not null || response.StatusCode == HttpStatusCode.TooManyRequests;
        if (!limited && await MentionsRateLimitAsync(response, ct))
            limited = true;
        // A secondary limit comes with no reset time, so wait a default.
        return limited ? wait ?? SecondaryLimitWait : null;
    }

    /// <summary>Reads the start of a 403 body to tell a secondary rate limit from a refusal. The text is never kept or logged.</summary>
    private static async Task<bool> MentionsRateLimitAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            var buffer = new byte[BodyPeekBytes];
            var read = 0;
            while (read < buffer.Length)
            {
                var count = await stream.ReadAsync(buffer.AsMemory(read), ct);
                if (count == 0)
                    break;
                read += count;
            }
            var text = Encoding.UTF8.GetString(buffer, 0, read);
            return text.Contains("secondary rate limit", StringComparison.OrdinalIgnoreCase)
                || text.Contains("rate-limit", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return false;
        }
    }

    private static string? HeaderValue(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;
}
