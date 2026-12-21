using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Features.Settings;

public sealed record BotDto(long Id, string Login, bool Hidden, DateTimeOffset LastSeenAt);

public sealed record BotHiddenRequest(bool Hidden);

/// <summary>The bots the owner can hide. A bot is an actor flagged as a bot on an inbox entry or an issue.</summary>
public sealed class BotEndpoints : IEndpoint
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/bots", ListAsync);
        app.MapPut("/api/bots/{id:long}", SetHiddenAsync);
    }

    private sealed record Seen(long Id, string Login, DateTimeOffset At);

    /// <summary>Every bot with its latest activity, or only the bot with the given ID. Hidden bots with no activity left come last.</summary>
    private static async Task<List<BotDto>> LoadAsync(AppDbContext db, long? id, CancellationToken ct)
    {
        var entries = await db.InboxEntries
            .Where(e => e.ActorIsBot && (id == null || e.ActorId == id))
            .GroupBy(e => e.ActorId)
            .Select(g => new Seen(g.Key, g.OrderByDescending(e => e.OccurredAt).Select(e => e.ActorLogin).First(), g.Max(e => e.OccurredAt)))
            .ToListAsync(ct);
        var authors = await db.Issues
            .Where(i => i.AuthorIsBot && (id == null || i.AuthorId == id))
            .GroupBy(i => i.AuthorId)
            .Select(g => new Seen(g.Key, g.OrderByDescending(i => i.CreatedAt).Select(i => i.AuthorLogin).First(), g.Max(i => i.CreatedAt)))
            .ToListAsync(ct);
        var hidden = await db.HiddenBots.Where(b => id == null || b.ActorId == id).ToDictionaryAsync(b => b.ActorId, ct);

        var latest = entries.Concat(authors)
            .GroupBy(s => s.Id)
            .ToDictionary(g => g.Key, g => g.MaxBy(s => s.At)!);
        foreach (var bot in hidden.Values)
            latest.TryAdd(bot.ActorId, new Seen(bot.ActorId, bot.Login, bot.HiddenAt));

        return latest.Values
            .Select(s => new BotDto(s.Id, s.Login, hidden.ContainsKey(s.Id), s.At))
            .OrderBy(b => b.Login, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static async Task<IResult> ListAsync(AppDbContext db, CancellationToken ct) =>
        Results.Ok(await LoadAsync(db, null, ct));

    private static async Task<IResult> SetHiddenAsync(
        long id, BotHiddenRequest request, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var bot = (await LoadAsync(db, id, ct)).SingleOrDefault();
        if (bot is null)
            return Results.NotFound();

        if (request.Hidden)
        {
            var now = clock.GetUtcNow();
            await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO "HiddenBots" ("ActorId", "Login", "HiddenAt") VALUES ({id}, {bot.Login}, {now})
                ON CONFLICT ("ActorId") DO UPDATE SET "Login" = EXCLUDED."Login"
                """, ct);
        }
        else
        {
            await db.HiddenBots.Where(b => b.ActorId == id).ExecuteDeleteAsync(ct);
        }

        return Results.NoContent();
    }
}
