namespace TumoIssues.Api.Models;

/// <summary>The event that makes a rule look at an issue.</summary>
public enum RuleTrigger
{
    IssueOpened,
    CommentCreated,
    LabelAdded,
    PullRequestMerged,
}

/// <summary>Who wrote the issue, comment or pull request that fired the event.</summary>
public enum AuthorKind
{
    Owner,
    Person,
    Bot,
}

public enum RuleActionKind
{
    AddLabel,
    RemoveLabel,
    MoveToColumn,
    Close,
    PostSavedReply,
    MarkTriaged,
}

/// <summary>What an event must match for a rule to act. An empty list or a null value matches everything.</summary>
public sealed class RuleConditions
{
    public long[] RepositoryIds { get; set; } = [];
    public AuthorKind? Author { get; set; }
    public string[] Labels { get; set; } = [];
    public string? Text { get; set; }
}

/// <summary>One step a rule takes. Only the field its kind needs is set.</summary>
public sealed class RuleAction
{
    public RuleActionKind Kind { get; set; }
    public string? Label { get; set; }
    public long? ColumnId { get; set; }
    public long? SavedReplyId { get; set; }
}

/// <summary>
/// A step the owner would otherwise take by hand, run when its trigger fires and the event matches its conditions.
/// Names are unique ignoring case. Built-in rules can be switched off but not changed.
/// </summary>
public sealed class Rule
{
    /// <summary>The built-in rule that closes an issue once all its linked pull requests have merged.</summary>
    public const long CloseRuleId = 1;

    public long Id { get; set; }
    public string Name { get; set; } = "";
    public bool Enabled { get; set; }
    public bool IsBuiltIn { get; set; }
    public RuleTrigger Trigger { get; set; }

    /// <summary>The label a <see cref="RuleTrigger.LabelAdded"/> rule waits for, or null for any label.</summary>
    public string? TriggerLabel { get; set; }

    public RuleConditions Conditions { get; set; } = new();
    public List<RuleAction> Actions { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
