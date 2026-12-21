using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Features.Issues;
using TumoIssues.Api.Features.Settings;
using TumoIssues.Api.Tests.Infrastructure;
using Xunit;

namespace TumoIssues.Api.Tests.Features;

public sealed class SavedReplyTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private readonly ReadSeed _seed = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _seed.ResetAsync();
        await _seed.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("TRUNCATE \"SavedReplies\"", Ct));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string title, string body) =>
        client.PostAsJsonAsync("/api/saved-replies", new SavedReplyRequest(title, body), Ct);

    private static async Task<SavedReplyDto[]> ListAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<SavedReplyDto[]>("/api/saved-replies", ReadSeed.Json, Ct))!;

    [Fact]
    public async Task Saved_replies_round_trip_sorted_by_title()
    {
        using var client = await factory.SignedInClientAsync();

        var created = await PostAsync(client, "  zebra  ", "Last one");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var zebra = (await created.Content.ReadFromJsonAsync<SavedReplyDto>(ReadSeed.Json, Ct))!;
        Assert.Equal("zebra", zebra.Title);
        await PostAsync(client, "Apple", "First one");

        Assert.Equal(["Apple", "zebra"], (await ListAsync(client)).Select(r => r.Title));

        var updated = await client.PutAsJsonAsync($"/api/saved-replies/{zebra.Id}", new SavedReplyRequest("Banana", "Changed"), Ct);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var replies = await ListAsync(client);
        Assert.Equal(["Apple", "Banana"], replies.Select(r => r.Title));
        Assert.Equal("Changed", replies[1].Body);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/saved-replies/{zebra.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/saved-replies/{zebra.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.PutAsJsonAsync($"/api/saved-replies/{zebra.Id}", new SavedReplyRequest("Again", "x"), Ct)).StatusCode);
        Assert.Equal(["Apple"], (await ListAsync(client)).Select(r => r.Title));
    }

    [Fact]
    public async Task Title_taken_ignoring_case_is_refused()
    {
        using var client = await factory.SignedInClientAsync();
        await PostAsync(client, "Thanks", "Thanks for the report.");
        var other = (await (await PostAsync(client, "Duplicate", "Closing as a duplicate.")).Content
            .ReadFromJsonAsync<SavedReplyDto>(ReadSeed.Json, Ct))!;

        var created = await PostAsync(client, "tHANKS", "Again");
        var renamed = await client.PutAsJsonAsync($"/api/saved-replies/{other.Id}", new SavedReplyRequest("THANKS", "x"), Ct);
        var kept = await client.PutAsJsonAsync($"/api/saved-replies/{other.Id}", new SavedReplyRequest("duplicate", "New body"), Ct);

        Assert.Equal(HttpStatusCode.Conflict, created.StatusCode);
        Assert.Equal("savedReplyTitleTaken", (await created.Content.ReadFromJsonAsync<Dictionary<string, string>>(ReadSeed.Json, Ct))!["code"]);
        Assert.Equal(HttpStatusCode.Conflict, renamed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, kept.StatusCode);
    }

    [Fact]
    public async Task Body_longer_than_a_github_comment_is_refused()
    {
        using var client = await factory.SignedInClientAsync();

        var tooLong = await PostAsync(client, "Long", new string('a', CommentRequestValidator.MaxBody + 1));
        var atLimit = await PostAsync(client, "Limit", new string('a', CommentRequestValidator.MaxBody));

        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Contains("body", await tooLong.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.Created, atLimit.StatusCode);
    }
}
