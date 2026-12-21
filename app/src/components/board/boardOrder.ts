import type { BoardLane } from '@/services/types';

export interface CardMove {
    lanes: BoardLane[];
    /** The card above the drop spot, null at the top of the column. */
    aboveIssueId: number | null;
    /** The card below the drop spot, null at the end of the column. */
    belowIssueId: number | null;
}

/**
 * Takes the card out of its lane and puts it at `toIndex` in the target lane, counted without the card.
 * Returns new lanes and the neighbours the API needs to place it the same way.
 */
export function moveCard(lanes: BoardLane[], issueId: number, toColumnId: number, toIndex: number): CardMove {
    const card = lanes.flatMap((l) => l.cards).find((c) => c.issueId === issueId);
    if (!card) return { lanes, aboveIssueId: null, belowIssueId: null };

    let aboveIssueId: number | null = null;
    let belowIssueId: number | null = null;
    const next = lanes.map((lane) => {
        const had = lane.cards.some((c) => c.issueId === issueId);
        const cards = had ? lane.cards.filter((c) => c.issueId !== issueId) : lane.cards;
        if (lane.id !== toColumnId) return had ? { ...lane, cards, total: lane.total - 1 } : lane;

        const at = Math.max(0, Math.min(toIndex, cards.length));
        aboveIssueId = cards[at - 1]?.issueId ?? null;
        belowIssueId = cards[at]?.issueId ?? null;
        return { ...lane, cards: [...cards.slice(0, at), card, ...cards.slice(at)], total: had ? lane.total : lane.total + 1 };
    });
    return { lanes: next, aboveIssueId, belowIssueId };
}
