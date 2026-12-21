using System.Net;
using System.Net.Http.Json;
using TumoIssues.Api.Features.Inbox;
using TumoIssues.Api.Features.Repos;
using TumoIssues.Api.Features.Settings;
using TumoIssues.Api.Models;
using TumoIssues.Api.Tests.Infrastructure;
using Xunit;

namespace TumoIssues.Api.Tests.Features;

public sealed class BotTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private const long Renovate = 9001;
    private const long Dependabot = 9002;

    private static readonly DateTimeOffset T0 = ReadSeed.T0;
    private static readonly Repository Repo = ReadSeed.Repo(840001, "repo-a");

    private readonly ReadSeed _seed = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await _seed.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static void AsBot(InboxEntry entry, string login)
    {
        entry.ActorIsBot = true;
        entry.ActorLogin = login;
    }

    private static Action<Issue> BotAuthor(string login) => i =>
    {
        i.AuthorIsBot = true;
        i.AuthorLogin = login;
    };

    private async Task<HttpResponseMessage> SetHiddenAsync(long id, bool hidden)
    {
        using var client = await factory.SignedInClientAsync();
        return await client.PutAsJsonAsync($"/api/bots/{id}", new BotHiddenRequest(hidden), Ct);
    }

    private async Task<BotDto[]> BotsAsync()
    {
        using var client = await factory.SignedInClientAsync();
        return (await client.GetFromJsonAsync<BotDto[]>("/api/bots", ReadSeed.Json, Ct))!;
    }

    private async Task<InboxPageDto> InboxAsync()
    {
        using var client = await factory.SignedInClientAsync();
        return (await client.GetFromJsonAsync<InboxPageDto>("/api/inbox", ReadSeed.Json, Ct))!;
    }

    private async Task<RepoListDto> ReposAsync()
    {
        using var client = await factory.SignedInClientAsync();
        return (await client.GetFromJsonAsync<RepoListDto>("/api/repos", ReadSeed.Json, Ct))!;
    }

    [Fact]
    public async Task Bots_lists_each_bot_once_with_its_last_activity()
    {
        var byRenovate = ReadSeed.Issue(Repo, 1, Renovate, BotAuthor("renovate[bot]"));
        var byRenovateAgain = ReadSeed.Issue(Repo, 2, Renovate, BotAuthor("renovate[bot]"));
        var byDependabot = ReadSeed.Issue(Repo, 3, Dependabot, BotAuthor("dependabot[bot]"));
        var byPerson = ReadSeed.Issue(Repo, 4);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(Repo);
            db.Issues.AddRange(byRenovate, byRenovateAgain, byDependabot, byPerson);
            db.InboxEntries.AddRange(
                ReadSeed.Entry(byRenovate, T0.AddHours(-5), Renovate, edit: e => AsBot(e, "renovate[bot]")),
                ReadSeed.Entry(byRenovateAgain, T0.AddHours(-2), Renovate, edit: e => AsBot(e, "renovate[bot]")),
                ReadSeed.Entry(byPerson, T0.AddHours(-1)));
        });

        var bots = await BotsAsync();

        Assert.Equal(["dependabot[bot]", "renovate[bot]"], bots.Select(b => b.Login));
        Assert.Equal(T0.AddHours(-2), bots.Single(b => b.Id == Renovate).LastSeenAt);
        Assert.Equal(T0.AddDays(-10), bots.Single(b => b.Id == Dependabot).LastSeenAt);
        Assert.All(bots, b => Assert.False(b.Hidden));
    }

    [Fact]
    public async Task Hidden_bot_leaves_the_inbox_and_the_untriaged_counts()
    {
        var byPerson = ReadSeed.Issue(Repo, 1);
        var byRenovate = ReadSeed.Issue(Repo, 2, Renovate, BotAuthor("renovate[bot]"));
        var byDependabot = ReadSeed.Issue(Repo, 3, Dependabot, BotAuthor("dependabot[bot]"));
        var thanks = ReadSeed.Comment(byRenovate, 7001, 5005, "Thanks", T0.AddHours(-1));
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(Repo);
            db.Issues.AddRange(byPerson, byRenovate, byDependabot);
            db.Comments.Add(thanks);
            db.InboxEntries.AddRange(
                ReadSeed.Entry(byPerson, T0.AddHours(-4)),
                ReadSeed.Entry(byRenovate, T0.AddHours(-3), Renovate, edit: e => AsBot(e, "renovate[bot]")),
                ReadSeed.Entry(byDependabot, T0.AddHours(-2), Dependabot, edit: e => AsBot(e, "dependabot[bot]")),
                // A person commenting on the bot's issue stays in the inbox.
                ReadSeed.Entry(byRenovate, T0.AddHours(-1), comment: thanks));
        });
        var inboxBefore = await InboxAsync();
        var reposBefore = await ReposAsync();
        Assert.Equal(4, inboxBefore.UntriagedCount);
        Assert.Equal(4, reposBefore.Totals.Untriaged);
        Assert.Equal(3, reposBefore.Totals.Open);

        Assert.Equal(HttpStatusCode.NoContent, (await SetHiddenAsync(Renovate, true)).StatusCode);

        var inbox = await InboxAsync();
        Assert.DoesNotContain(inbox.Items, i => i.ActorLogin == "renovate[bot]");
        Assert.Contains(inbox.Items, i => i.ActorLogin == "dependabot[bot]");
        Assert.Equal(3, inbox.UntriagedCount);
        var repos = await ReposAsync();
        Assert.Equal(3, repos.Totals.Untriaged);
        // The bot's own issue also leaves the open count, so the row matches the repo's issue list.
        Assert.Equal(2, repos.Totals.Open);
        Assert.True((await BotsAsync()).Single(b => b.Id == Renovate).Hidden);
    }

    [Fact]
    public async Task Showing_a_bot_again_brings_its_entries_back()
    {
        var issue = ReadSeed.Issue(Repo, 1, Renovate, BotAuthor("renovate[bot]"));
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(Repo);
            db.Issues.Add(issue);
            db.InboxEntries.Add(ReadSeed.Entry(issue, T0.AddHours(-1), Renovate, edit: e => AsBot(e, "renovate[bot]")));
        });
        await SetHiddenAsync(Renovate, true);
        Assert.Equal(0, (await InboxAsync()).UntriagedCount);

        Assert.Equal(HttpStatusCode.NoContent, (await SetHiddenAsync(Renovate, false)).StatusCode);

        Assert.Equal(1, (await InboxAsync()).UntriagedCount);
        Assert.Equal(1, (await ReposAsync()).Totals.Open);
        Assert.False((await BotsAsync()).Single().Hidden);
    }

    [Fact]
    public async Task Hidden_bot_stays_listed_after_its_activity_is_gone()
    {
        var issue = ReadSeed.Issue(Repo, 1, Renovate, BotAuthor("renovate[bot]"));
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(Repo);
            db.Issues.Add(issue);
        });
        await SetHiddenAsync(Renovate, true);
        await _seed.SaveAsync(db => db.Issues.Remove(db.Issues.Single(i => i.Id == issue.Id)));

        var bot = Assert.Single(await BotsAsync());

        Assert.Equal("renovate[bot]", bot.Login);
        Assert.True(bot.Hidden);
    }

    [Fact]
    public async Task Unknown_bot_is_404()
    {
        var byPerson = ReadSeed.Issue(Repo, 1);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(Repo);
            db.Issues.Add(byPerson);
            db.InboxEntries.Add(ReadSeed.Entry(byPerson, T0.AddHours(-1)));
        });

        Assert.Equal(HttpStatusCode.NotFound, (await SetHiddenAsync(5005, true)).StatusCode);
    }
}
