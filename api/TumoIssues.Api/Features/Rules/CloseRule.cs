using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Models;
using TumoIssues.Api.Runner;

namespace TumoIssues.Api.Features.Rules;

/// <summary>
/// The built-in rule that closes an issue once all its linked pull requests have closed and at least one merged. A
/// pull request closed without merging counts as neither. It closes the issue and then posts a comment that names the
/// merged pull requests, both as the owner. The comment goes only with a close that GitHub took, so an issue never
/// stays open with it. It never reopens an issue.
/// </summary>
public sealed class CloseRule(AppDbContext db, TimeProvider time)
{
    /// <summary>The first key of the per-issue lock, kept apart from other two-key advisory locks.</summary>
    private const int LockNamespace = 7_302_001;

    /// <summary>
    /// Looks at the issue again after its linked pull requests changed. True when it queued GitHub writes. The caller
    /// runs it inside the transaction that stored the change.
    /// </summary>
    public async Task<bool> EvaluateAsync(long repositoryId, int issueNumber, CancellationToken ct)
    {
        if (!await db.Rules.AnyAsync(r => r.Id == Rule.CloseRuleId && r.Enabled, ct))
            return false;
        var issue = await db.Issues.AsNoTracking()
            .Where(i => i.RepositoryId == repositoryId && i.Number == issueNumber)
            .Select(i => new { i.Id, i.IsPullRequest, i.State, i.DeletedAt })
            .SingleOrDefaultAsync(ct);
        if (issue is null || issue.IsPullRequest || issue.State != IssueState.Open || issue.DeletedAt is not null)
            return false;

        // Two linked pull requests merging at once would each see the other still open and neither would close the
        // issue. The lock makes the later one wait and then see the earlier one's commit. The rule engine takes the
        // column lock before this one, and nothing takes them the other way round.
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({LockNamespace}, {(int)(issue.Id ^ (issue.Id >> 32))})", ct);

        var pulls = await db.PullRequestLinks
            .Where(l => l.RepositoryId == repositoryId && l.IssueNumber == issueNumber)
            .Join(db.Issues.Where(i => i.IsPullRequest),
                l => new { l.RepositoryId, Number = l.PullRequestNumber },
                i => new { i.RepositoryId, i.Number },
                (l, i) => new { i.Number, i.State, Merged = i.MergedAt != null })
            .ToListAsync(ct);
        if (pulls.Any(p => p.State == IssueState.Open))
            return false;
        var merged = pulls.Where(p => p.Merged).Select(p => p.Number).Order().ToList();
        if (merged.Count == 0)
            return false;

        // A close that has not run yet already covers this issue. A second one would post its comment again.
        var closeRuns = db.RuleRuns.Where(r => r.RuleId == Rule.CloseRuleId).Select(r => (long?)r.Id);
        if (await db.OwnerWrites.AnyAsync(w => w.IssueId == issue.Id && w.Kind == OwnerWriteKind.Close && closeRuns.Contains(w.RuleRunId)
                && (w.Status == OwnerWriteStatus.Queued || w.Status == OwnerWriteStatus.Waiting || w.Status == OwnerWriteStatus.Running), ct))
            return false;

        // The same merged set seen again, such as after an edit of a linked pull request, is skipped. The unique index only guards races.
        var key = $"close:{issue.Id}:{string.Join(',', merged)}";
        if (await db.RuleRuns.AnyAsync(r => r.RuleId == Rule.CloseRuleId && r.EventKey == key, ct))
            return false;

        var now = time.GetUtcNow();
        var comment = CloseComment(merged);
        var repoName = await db.Repositories.Where(r => r.Id == repositoryId).Select(r => r.Name).SingleAsync(ct);
        var commentStep = new RuleRunStep { Kind = RuleActionKind.PostSavedReply, Value = comment, Status = nameof(OwnerWriteStatus.Queued) };
        var closeStep = new RuleRunStep { Kind = RuleActionKind.Close, Status = nameof(OwnerWriteStatus.Queued) };
        var run = new RuleRun
        {
            RuleId = Rule.CloseRuleId,
            EventKey = key,
            IssueId = issue.Id,
            RepoName = repoName,
            Number = issueNumber,
            FiredAt = now,
            Steps = [closeStep, commentStep],
        };
        db.RuleRuns.Add(run);
        await db.SaveChangesAsync(ct);

        // Saved one by one, so the close gets the lower ID and the runner sends it before the comment.
        var notBefore = await OwnerWriteRequests.QueueTimeAsync(db, now, ct);
        var closeWrite = Write(OwnerWriteKind.Close, null, 0);
        await db.SaveChangesAsync(ct);
        var commentWrite = Write(OwnerWriteKind.Comment, comment, 1);
        await db.SaveChangesAsync(ct);
        commentStep.OwnerWriteId = commentWrite.Id;
        closeStep.OwnerWriteId = closeWrite.Id;
        await db.SaveChangesAsync(ct);
        return true;

        OwnerWrite Write(OwnerWriteKind kind, string? value, int position)
        {
            var write = new OwnerWrite
            {
                Kind = kind,
                IssueId = issue.Id,
                Value = value,
                Status = OwnerWriteStatus.Queued,
                Origin = OwnerWriteOrigin.Rule,
                RuleRunId = run.Id,
                Position = position,
                CreatedAt = now,
                NotBefore = notBefore,
            };
            db.OwnerWrites.Add(write);
            return write;
        }
    }

    /// <summary>The comment the rule posts after it closed the issue, such as "Closed by #12 and #15.".</summary>
    public static string CloseComment(IReadOnlyList<int> mergedNumbers)
    {
        ArgumentNullException.ThrowIfNull(mergedNumbers);
        if (mergedNumbers.Count == 0)
            throw new ArgumentException("At least one merged pull request is needed.", nameof(mergedNumbers));
        var numbers = mergedNumbers.Order().Select(n => $"#{n}").ToArray();
        var list = numbers.Length == 1 ? numbers[0] : $"{string.Join(", ", numbers[..^1])} and {numbers[^1]}";
        return $"Closed by {list}.";
    }
}
