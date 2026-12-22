using TumoIssues.Api.Models;

namespace TumoIssues.Api.Features.Rules;

/// <summary>The built-in rule that closes an issue once all its linked pull requests have merged.</summary>
#pragma warning disable CS9113 // The parameters are read once the rule is filled in.
public sealed class CloseRule(AppDbContext db, TimeProvider time)
#pragma warning restore CS9113
{
    /// <summary>Looks at the issue again after its linked pull requests changed.</summary>
    public Task EvaluateAsync(long repositoryId, int issueNumber, CancellationToken ct) => Task.CompletedTask;
}
