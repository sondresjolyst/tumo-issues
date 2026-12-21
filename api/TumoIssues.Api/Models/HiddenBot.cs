namespace TumoIssues.Api.Models;

/// <summary>A bot account the owner hid. Its inbox entries and issues are left out everywhere.</summary>
public sealed class HiddenBot
{
    /// <summary>The numeric GitHub ID of the bot account.</summary>
    public long ActorId { get; set; }

    /// <summary>The login when the bot was hidden, kept so the bot still has a name once it has no activity left.</summary>
    public string Login { get; set; } = "";

    public DateTimeOffset HiddenAt { get; set; }
}
