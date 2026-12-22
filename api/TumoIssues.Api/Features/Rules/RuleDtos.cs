using TumoIssues.Api.Models;

namespace TumoIssues.Api.Features.Rules;

public sealed record RuleConditionsDto(long[] RepositoryIds, AuthorKind? Author, string[] Labels, string? Text);

public sealed record RuleActionDto(RuleActionKind Kind, string? Label, long? ColumnId, long? SavedReplyId);

public sealed record RuleRequest(
    string Name, bool Enabled, RuleTrigger Trigger, string? TriggerLabel, RuleConditionsDto Conditions, RuleActionDto[] Actions);

public sealed record RuleEnabledRequest(bool Enabled);

/// <summary>
/// One action of a rule run. <see cref="Status"/> is the state of its GitHub write, or the step's own result when it
/// wrote nothing. <see cref="ValueIsComment"/> is true when <see cref="Value"/> is the comment text itself and not a
/// saved reply title.
/// </summary>
public sealed record RuleRunStepDto(RuleActionKind Kind, string? Value, string Status, string? Code, bool ValueIsComment);

public sealed record RuleRunDto(long Id, string RepoName, int Number, long IssueId, DateTimeOffset FiredAt, RuleRunStepDto[] Steps);

/// <summary>A rule with the number of times it acted in the last seven days.</summary>
public sealed record RuleDto(
    long Id,
    string Name,
    bool Enabled,
    bool IsBuiltIn,
    RuleTrigger Trigger,
    string? TriggerLabel,
    RuleConditionsDto Conditions,
    RuleActionDto[] Actions,
    int RunsLast7Days);
