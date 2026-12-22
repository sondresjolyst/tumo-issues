using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentValidation.Results;
using ModelContextProtocol.Protocol;

namespace TumoIssues.Api.Features.Mcp;

/// <summary>Tool answers as JSON text like the API's, and refusals as plain text with <c>isError</c> set.</summary>
public static class ToolResults
{
    /// <summary>The largest answer in UTF-8 bytes. A larger one is refused whole, so an agent never reads cut JSON.</summary>
    public const int MaxBytes = 100_000;

    public const string TooLarge = "The result is too large. Ask for a smaller page or fewer comments.";

    public const string GitHubUnavailable = "GitHub is not answering. Try again in a few minutes.";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>The value as JSON, or <paramref name="tooLarge"/> as an error when it is over <see cref="MaxBytes"/>.</summary>
    public static CallToolResult Ok(object value, string tooLarge = TooLarge)
    {
        var json = JsonSerializer.Serialize(value, Json);
        return Encoding.UTF8.GetByteCount(json) > MaxBytes
            ? Error(tooLarge)
            : new() { Content = [new TextContentBlock { Text = json }] };
    }

    public static CallToolResult Error(string text) =>
        new() { IsError = true, Content = [new TextContentBlock { Text = text }] };

    /// <summary>One line per field, the field named as the tool's parameter.</summary>
    public static CallToolResult Invalid(ValidationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var lines = result.Errors
            .GroupBy(e => JsonNamingPolicy.CamelCase.ConvertName(e.PropertyName))
            .Select(g => $"{g.Key}: {string.Join(" ", g.Select(e => e.ErrorMessage).Distinct())}");
        return Error(string.Join("\n", lines));
    }
}
