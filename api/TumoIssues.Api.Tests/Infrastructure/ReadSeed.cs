using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TumoIssues.Api.Models;
using Xunit;

namespace TumoIssues.Api.Tests.Infrastructure;

/// <summary>Puts rows straight into the database for the read tests and reads answers the way the app does.</summary>
public sealed class ReadSeed(ApiFactory factory)
{
    /// <summary>Now, to the second. The clock stays real, because the sign-in token is checked against the real time.</summary>
    public static readonly DateTimeOffset T0 = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async Task ResetAsync()
    {
        factory.GitHub.Reset();
        factory.Clock.Now = null;
        await WithDbAsync(db => db.Database.ExecuteSqlRawAsync(
            "TRUNCATE \"HiddenBots\", \"Repositories\", \"Issues\", \"Comments\", \"InboxEntries\", \"PlanItems\", \"SyncStates\", \"WebhookDeliveries\" CASCADE",
            Ct));
    }

    public async Task<T> WithDbAsync<T>(Func<AppDbContext, Task<T>> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    public Task SaveAsync(Action<AppDbContext> add) => WithDbAsync(async db =>
    {
        add(db);
        await db.SaveChangesAsync(Ct);
        return 0;
    });

    public static Repository Repo(long id, string name, Action<Repository>? edit = null)
    {
        var repo = new Repository { Id = id, Name = name, FullName = $"owner/{name}", Private = true, HtmlUrl = $"https://github.test/owner/{name}" };
        edit?.Invoke(repo);
        return repo;
    }

    public static Issue Issue(Repository repo, int number, long authorId = 5005, Action<Issue>? edit = null)
    {
        var issue = new Issue
        {
            Id = (repo.Id * 1000) + number,
            RepositoryId = repo.Id,
            Number = number,
            Title = $"Issue {number}",
            Body = "Body",
            State = IssueState.Open,
            AuthorId = authorId,
            AuthorLogin = $"user{authorId}",
            CreatedAt = T0.AddDays(-10),
            UpdatedAt = T0.AddDays(-10),
            HtmlUrl = $"https://github.test/{repo.FullName}/issues/{number}",
            LastOtherActivityAt = T0.AddDays(-10),
        };
        edit?.Invoke(issue);
        return issue;
    }

    public static Comment Comment(Issue issue, long id, long authorId, string body, DateTimeOffset at) => new()
    {
        Id = id,
        IssueId = issue.Id,
        AuthorId = authorId,
        AuthorLogin = $"user{authorId}",
        Body = body,
        CreatedAt = at,
        UpdatedAt = at,
    };

    public static InboxEntry Entry(Issue issue, DateTimeOffset at, long actorId = 5005, Comment? comment = null, Action<InboxEntry>? edit = null)
    {
        var entry = new InboxEntry
        {
            IssueId = issue.Id,
            CommentId = comment?.Id,
            Kind = comment is null ? InboxKind.IssueOpened : InboxKind.CommentCreated,
            ActorId = actorId,
            ActorLogin = $"user{actorId}",
            OccurredAt = at,
        };
        edit?.Invoke(entry);
        return entry;
    }
}
