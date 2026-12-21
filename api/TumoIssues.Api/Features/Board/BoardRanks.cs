using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Features.Board;

/// <summary>
/// Rank keys for the ends of a column. When the stored keys leave no room, the column is ranked again from scratch
/// in its current order, and the key is taken from the fresh ranks.
/// </summary>
public sealed class BoardRanks(AppDbContext db)
{
    /// <summary>A key that sorts before every card in the column.</summary>
    public Task<string> TopOfAsync(long columnId, CancellationToken ct) =>
        KeyAsync(columnId, top: true, ct);

    /// <summary>A key that sorts after every card in the column.</summary>
    public Task<string> BottomOfAsync(long columnId, CancellationToken ct) =>
        KeyAsync(columnId, top: false, ct);

    /// <summary>Gives the column's cards evenly spread keys in their current order and saves them.</summary>
    public async Task RebalanceAsync(long columnId, CancellationToken ct)
    {
        var items = await db.PlanItems
            .Where(p => p.ColumnId == columnId)
            .OrderBy(p => p.Rank)
            .ThenBy(p => p.IssueId)
            .ToListAsync(ct);
        var keys = RankKeys.Sequence(items.Count);
        for (var i = 0; i < items.Count; i++)
            items[i].Rank = keys[i];
        await db.SaveChangesAsync(ct);
    }

    private async Task<string> KeyAsync(long columnId, bool top, CancellationToken ct)
    {
        for (var tries = 1; ; tries++)
        {
            var ranks = db.PlanItems.Where(p => p.ColumnId == columnId).Select(p => p.Rank);
            var end = await (top ? ranks.OrderBy(r => r) : ranks.OrderByDescending(r => r)).FirstOrDefaultAsync(ct);
            try
            {
                return top ? RankKeys.Between(null, end) : RankKeys.Between(end, null);
            }
            catch (ArgumentException) when (tries == 1)
            {
                // An empty or odd key at the end leaves no room, which fresh keys always do.
                await RebalanceAsync(columnId, ct);
            }
        }
    }
}
