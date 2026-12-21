namespace TumoIssues.Api.Tests.Infrastructure;

/// <summary>A clock a test can stop at a set time. Timers still run on the real clock.</summary>
public sealed class TestClock : TimeProvider
{
    /// <summary>The time to report, or null for the real time.</summary>
    public DateTimeOffset? Now { get; set; }

    public override DateTimeOffset GetUtcNow() => Now ?? base.GetUtcNow();
}
