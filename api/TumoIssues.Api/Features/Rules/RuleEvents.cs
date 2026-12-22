using TumoIssues.Api.Models;
using LinksChangedEvent = TumoIssues.Api.Features.Rules.LinksChanged;

namespace TumoIssues.Api.Features.Rules;

/// <summary>
/// Something new on GitHub that rules can act on. <see cref="IssueId"/> is the issue the rule acts on. For a merged
/// pull request it is the linked issue, or the pull request itself when it links none, and
/// <see cref="PullRequestId"/> is the pull request whose author, labels and text the conditions read.
/// </summary>
public sealed record RuleEvent(RuleTrigger Trigger, string Key, long IssueId, string? Label, long? CommentId, long? PullRequestId = null);

/// <summary>An issue whose linked pull requests changed, so the close rule looks at it again.</summary>
public sealed record LinksChanged(long RepositoryId, int IssueNumber);

/// <summary>
/// Collects what <see cref="Sync.IssueWriter"/> stored that rules can act on. A caller that sees real new activity
/// hands it to <see cref="RuleEngine"/> in the same transaction. Every other caller clears it.
/// </summary>
public sealed class RuleEvents
{
    private readonly List<RuleEvent> _events = [];
    private readonly List<LinksChangedEvent> _links = [];

    public IReadOnlyList<RuleEvent> Events => _events;

    public IReadOnlyList<LinksChangedEvent> Links => _links;

    public bool IsEmpty => _events.Count == 0 && _links.Count == 0;

    public void Add(RuleEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        _events.Add(e);
    }

    public void LinksChanged(long repositoryId, IEnumerable<int> issueNumbers)
    {
        ArgumentNullException.ThrowIfNull(issueNumbers);
        foreach (var number in issueNumbers)
        {
            var change = new LinksChangedEvent(repositoryId, number);
            if (!_links.Contains(change))
                _links.Add(change);
        }
    }

    /// <summary>Drops the matching events, such as a rule write's own label in GitHub's answer, and returns how many.</summary>
    public int RemoveWhere(Predicate<RuleEvent> match) => _events.RemoveAll(match);

    public void Clear()
    {
        _events.Clear();
        _links.Clear();
    }
}
