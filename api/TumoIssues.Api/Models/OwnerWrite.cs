namespace TumoIssues.Api.Models;

public enum OwnerWriteKind
{
    AddLabel,
    RemoveLabel,
    Close,
    Comment,
    Reopen,
}

/// <summary>Who started a write. It decides how the runner handles a missing token, GitHub's limits and the rules.</summary>
public enum OwnerWriteOrigin
{
    Rule,
    Bulk,

    /// <summary>An AI agent through the MCP tools, on the owner's behalf.</summary>
    Agent,

    /// <summary>The owner in the issue panel. Runs like an agent write.</summary>
    Panel,
}

public enum OwnerWriteStatus
{
    Queued,

    /// <summary>The owner has no GitHub token, so the write waits for the next sign-in.</summary>
    Waiting,

    Running,
    Done,

    /// <summary>The stored issue already showed the result, so GitHub was not called.</summary>
    Unchanged,

    Failed,

    /// <summary>An earlier write of the same bulk run failed in a way that stops the rest.</summary>
    NotAttempted,
}

/// <summary>
/// One GitHub write made as the owner in the background, for a rule run, a bulk run, an agent or the issue panel. Writes run one at a time in
/// <see cref="Id"/> order. The issue has no foreign key, so a write outlives a deleted issue and fails with a code.
/// </summary>
public sealed class OwnerWrite
{
    public long Id { get; set; }
    public OwnerWriteKind Kind { get; set; }
    public long IssueId { get; set; }

    /// <summary>The label for a label write, the comment body for a comment.</summary>
    public string? Value { get; set; }

    public OwnerWriteStatus Status { get; set; }
    public OwnerWriteOrigin Origin { get; set; }
    public string? Code { get; set; }
    public long? RuleRunId { get; set; }
    public long? BulkRunId { get; set; }

    /// <summary>The order within the bulk run or the rule run.</summary>
    public int Position { get; set; }

    public int Attempts { get; set; }

    /// <summary>How many runs failed here before GitHub was called. They are no try, but a row keeps failing this way only so often.</summary>
    public int LocalFailures { get; set; }

    /// <summary>
    /// Set while a write of a label or comment may still come back by webhook. A rule write's echo fires no rules. A
    /// bulk or agent write's webhook is its own change and is never taken as a rule write's echo. The first match
    /// clears it, and so does a stored answer or an end that GitHub surely did not take.
    /// </summary>
    public bool EchoPending { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The write is not taken before this time, such as after a rate limit.</summary>
    public DateTimeOffset NotBefore { get; set; }

    /// <summary>
    /// When the runner took the row, or when a runner first saw it running after an older release took it. A row
    /// running for longer than <see cref="Runner.OwnerWriteRunner.RunLease"/> belongs to a stopped instance.
    /// </summary>
    public DateTimeOffset? ClaimedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }
}
