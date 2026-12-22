using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Models;
using TumoIssues.Api.Runner;
using TumoIssues.Api.Tests.Infrastructure;
using Xunit;

namespace TumoIssues.Api.Tests.Runner;

public sealed class RunnerStatusTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private readonly ReadSeed _seed = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() =>
        await _seed.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("TRUNCATE \"OwnerWrites\", \"BulkRuns\" CASCADE", Ct));

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static OwnerWrite Write(OwnerWriteStatus status, long? bulkRunId = null, int position = 0) => new()
    {
        Kind = OwnerWriteKind.Close,
        IssueId = 1,
        Status = status,
        BulkRunId = bulkRunId,
        Position = position,
        CreatedAt = ReadSeed.T0,
        NotBefore = ReadSeed.T0,
    };

    [Fact]
    public async Task Runner_status_counts_waiting_rule_writes_and_active_bulk_runs()
    {
        // Signing in wakes the runner and requeues waiting writes, so the client comes first.
        using var client = await factory.SignedInClientAsync();
        var active = new BulkRun { Action = "label", Label = "customer", Total = 3, CreatedAt = ReadSeed.T0 };
        var finished = new BulkRun { Action = "close", Total = 1, CreatedAt = ReadSeed.T0 };
        await _seed.SaveAsync(db => db.BulkRuns.AddRange(active, finished));
        await _seed.SaveAsync(db => db.OwnerWrites.AddRange(
            Write(OwnerWriteStatus.Waiting),
            Write(OwnerWriteStatus.Waiting),
            Write(OwnerWriteStatus.Queued),
            Write(OwnerWriteStatus.Done, active.Id, 0),
            Write(OwnerWriteStatus.Running, active.Id, 1),
            Write(OwnerWriteStatus.Queued, active.Id, 2),
            Write(OwnerWriteStatus.Done, finished.Id, 0)));

        var status = (await client.GetFromJsonAsync<RunnerStatusDto>("/api/runner", ReadSeed.Json, Ct))!;

        Assert.Equal(2, status.WaitingForSignIn);
        var run = Assert.Single(status.ActiveBulkRuns);
        Assert.Equal((active.Id, "label", "customer", 3, 1), (run.Id, run.Action, run.Label, run.Total, run.Finished));
    }
}
