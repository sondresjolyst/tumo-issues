namespace TumoIssues.Api.Models;

/// <summary>A webhook delivery already handled, so a redelivery can be ignored.</summary>
public sealed class WebhookDelivery
{
    public Guid DeliveryId { get; set; }
    public string Event { get; set; } = "";
    public DateTimeOffset ReceivedAt { get; set; }
}
