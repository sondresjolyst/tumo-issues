using System.Diagnostics.CodeAnalysis;

namespace TumoIssues.Api.Infrastructure;

/// <summary>
/// The result of a change that an endpoint and an MCP tool share. <see cref="Code"/> names the refusal, such as
/// <c>notFound</c> or <c>planConflict</c>, and each caller answers it in its own way.
/// </summary>
[SuppressMessage("Design", "CA1000", Justification = "A refusal carries no value to infer T from, so Outcome<PlanDto>.Fail(code) names it.")]
public sealed record Outcome<T>(T? Value, string? Code)
{
    public static Outcome<T> Ok(T value) => new(value, null);

    public static Outcome<T> Fail(string code) => new(default, code);
}

public static class Outcome
{
    public const string NotFound = "notFound";
    public const string PlanConflict = "planConflict";
    public const string BoardConflict = "boardConflict";

    /// <summary>The API's answer to a refusal: 404 for <see cref="NotFound"/>, otherwise 409 with the code.</summary>
    public static IResult Refusal(string code) => code == NotFound
        ? Results.NotFound()
        : Results.Json(new { code }, statusCode: StatusCodes.Status409Conflict);
}
