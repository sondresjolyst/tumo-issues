using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Models;
using TumoIssues.Api.Tests.Infrastructure;
using Xunit;

namespace TumoIssues.Api.Tests.Models;

public sealed class ModelTests(PostgresFixture postgres) : IAsyncLifetime
{
    private string _connectionString = "";

    public async ValueTask InitializeAsync()
    {
        _connectionString = await postgres.CreateDatabaseAsync();
        await using var db = NewContext();
        await db.Database.MigrateAsync(TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private AppDbContext NewContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(_connectionString).Options);

    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    private static Issue NewIssue(long id = 10, long repositoryId = 1) => new()
    {
        Id = id,
        RepositoryId = repositoryId,
        Number = 1,
        Title = "Title",
        Body = "Body",
        State = IssueState.Open,
        AuthorId = 5,
        AuthorLogin = "someone",
        CreatedAt = Now,
        UpdatedAt = Now,
        HtmlUrl = "https://github.com/o/r/issues/1",
        LastOtherActivityAt = Now,
    };

    private static Repository NewRepository() => new()
    {
        Id = 1,
        Name = "r",
        FullName = "o/r",
        HtmlUrl = "https://github.com/o/r",
    };

    private async Task SeedIssueAsync()
    {
        await using var db = NewContext();
        db.Repositories.Add(NewRepository());
        db.Issues.Add(NewIssue());
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static InboxEntry NewInbox(long? commentId) => new()
    {
        IssueId = 10,
        CommentId = commentId,
        Kind = commentId is null ? InboxKind.IssueOpened : InboxKind.CommentCreated,
        ActorId = 5,
        ActorLogin = "someone",
        OccurredAt = Now,
    };

    [Theory]
    [InlineData(null)]
    [InlineData(100L)]
    public async Task Inbox_entry_is_unique_per_issue_and_comment(long? commentId)
    {
        await SeedIssueAsync();
        await using (var db = NewContext())
        {
            if (commentId is not null)
                db.Comments.Add(new Comment { Id = commentId.Value, IssueId = 10, AuthorId = 5, AuthorLogin = "someone", Body = "x", CreatedAt = Now, UpdatedAt = Now });
            db.InboxEntries.Add(NewInbox(commentId));
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using var second = NewContext();
        second.InboxEntries.Add(NewInbox(commentId));
        await Assert.ThrowsAsync<DbUpdateException>(() => second.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Deleting_an_issue_row_removes_its_inbox_entries_and_plan_item()
    {
        await SeedIssueAsync();
        await using (var db = NewContext())
        {
            db.Comments.Add(new Comment { Id = 100, IssueId = 10, AuthorId = 5, AuthorLogin = "someone", Body = "x", CreatedAt = Now, UpdatedAt = Now });
            db.InboxEntries.Add(NewInbox(null));
            db.InboxEntries.Add(NewInbox(100));
            db.PlanItems.Add(new PlanItem { IssueId = 10, Column = "Todo", Rank = "a" });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using (var db = NewContext())
        {
            await db.Issues.Where(i => i.Id == 10).ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        }

        await using var check = NewContext();
        Assert.Empty(await check.InboxEntries.ToListAsync(TestContext.Current.CancellationToken));
        Assert.Empty(await check.PlanItems.ToListAsync(TestContext.Current.CancellationToken));
        Assert.Empty(await check.Comments.ToListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Deleting_a_comment_removes_its_inbox_entry()
    {
        await SeedIssueAsync();
        await using (var db = NewContext())
        {
            db.Comments.Add(new Comment { Id = 100, IssueId = 10, AuthorId = 5, AuthorLogin = "someone", Body = "x", CreatedAt = Now, UpdatedAt = Now });
            db.InboxEntries.Add(NewInbox(100));
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using (var db = NewContext())
        {
            await db.Comments.Where(c => c.Id == 100).ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        }

        await using var check = NewContext();
        Assert.Empty(await check.InboxEntries.ToListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Labels_round_trip_as_json()
    {
        await SeedIssueAsync();
        await using (var db = NewContext())
        {
            var issue = await db.Issues.SingleAsync(TestContext.Current.CancellationToken);
            issue.Labels = [new IssueLabel { Name = "bug", Color = "d73a4a" }, new IssueLabel { Name = "help wanted", Color = "008672" }];
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using var check = NewContext();
        var loaded = await check.Issues.SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["bug", "help wanted"], loaded.Labels.Select(l => l.Name));
        Assert.Equal(["d73a4a", "008672"], loaded.Labels.Select(l => l.Color));
    }

    [Fact]
    public async Task Two_repositories_can_share_a_full_name()
    {
        await using (var db = NewContext())
        {
            var old = NewRepository();
            old.RemovedAt = Now;
            db.Repositories.Add(old);
            var recreated = NewRepository();
            recreated.Id = 2;
            db.Repositories.Add(recreated);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using var check = NewContext();
        Assert.Equal(2, await check.Repositories.CountAsync(r => r.FullName == "o/r", TestContext.Current.CancellationToken));
    }
}
