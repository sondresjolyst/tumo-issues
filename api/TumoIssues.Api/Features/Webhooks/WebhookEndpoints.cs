using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using TumoIssues.Api.Infrastructure;

namespace TumoIssues.Api.Features.Webhooks;

/// <summary>
/// The one webhook URL of the GitHub App. It is anonymous and has no rate limit, because GitHub signs each
/// delivery instead. The signature is checked on the raw body before anything is parsed.
/// </summary>
public sealed partial class WebhookEndpoints : IEndpoint
{
    public const string Route = "/api/github/webhook";
    public const int MaxBodyBytes = 5 * 1024 * 1024;

    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost(Route, HandleAsync)
            .AllowAnonymous()
            .DisableRateLimiting()
            .WithMetadata(new RequestSizeLimitAttribute(MaxBodyBytes))
            .ExcludeFromDescription();

    private static async Task<IResult> HandleAsync(
        HttpRequest request,
        IOptionsMonitor<WebhookOptions> options,
        IServiceProvider services,
        ILogger<WebhookEndpoints> logger,
        CancellationToken ct)
    {
        var body = await ReadBodyAsync(request, ct);
        if (body is null)
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

        if (!WebhookSignature.IsValid(options.CurrentValue.WebhookSecret, body, request.Headers[WebhookSignature.HeaderName]))
        {
            LogRefused(logger);
            return Results.Unauthorized();
        }

        var eventName = request.Headers["X-GitHub-Event"].ToString();
        if (!Guid.TryParse(request.Headers["X-GitHub-Delivery"].ToString(), out var deliveryId))
            return Results.BadRequest();
        if (eventName == "ping")
            return Results.Ok();
        if (!WebhookDispatcher.Events.Contains(eventName))
            return Results.NoContent();

        try
        {
            using var payload = JsonDocument.Parse(body);
            var outcome = await services.GetRequiredService<WebhookDispatcher>().DispatchAsync(deliveryId, eventName, payload.RootElement, ct);
            return outcome == WebhookOutcome.Handled ? Results.Ok() : Results.NoContent();
        }
        // Only a payload that is not JSON or lacks a field GitHub always sends is a bad request. Database errors stay 500.
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException)
        {
            LogUnreadable(logger, eventName, deliveryId, ex.GetType().Name);
            return Results.BadRequest();
        }
    }

    /// <summary>Reads the whole body, or returns null when it is larger than <see cref="MaxBodyBytes"/>.</summary>
    private static async Task<byte[]?> ReadBodyAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength > MaxBodyBytes)
            return null;

        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > MaxBodyBytes)
                return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refused a webhook delivery with a missing or wrong signature.")]
    private static partial void LogRefused(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not read the {Event} webhook delivery {DeliveryId}: {Error}.")]
    private static partial void LogUnreadable(ILogger logger, string @event, Guid deliveryId, string error);
}
