import { moveCard } from '@/components/board/boardOrder';
import { board, card } from './fixtures';

const ids = (lanes: ReturnType<typeof moveCard>['lanes'], columnId: number) => lanes.find((l) => l.id === columnId)!.cards.map((c) => c.issueId);

describe('moveCard', () => {
    // Inbox 11, 12, 13. Next 21, 22. Doing empty.
    const lanes = board([
        [card(11), card(12), card(13)],
        [card(21), card(22)],
        [],
        [],
    ]).columns;

    it('gives the neighbours at the drop spot', () => {
        const down = moveCard(lanes, 11, 1, 2);
        expect(ids(down.lanes, 1)).toEqual([12, 13, 11]);
        expect(down).toMatchObject({ aboveIssueId: 13, belowIssueId: null });

        const up = moveCard(lanes, 13, 1, 0);
        expect(ids(up.lanes, 1)).toEqual([13, 11, 12]);
        expect(up).toMatchObject({ aboveIssueId: null, belowIssueId: 11 });

        const top = moveCard(lanes, 12, 2, 0);
        expect(ids(top.lanes, 1)).toEqual([11, 13]);
        expect(ids(top.lanes, 2)).toEqual([12, 21, 22]);
        expect(top).toMatchObject({ aboveIssueId: null, belowIssueId: 21 });

        const end = moveCard(lanes, 12, 2, 2);
        expect(ids(end.lanes, 2)).toEqual([21, 22, 12]);
        expect(end).toMatchObject({ aboveIssueId: 22, belowIssueId: null });

        const empty = moveCard(lanes, 12, 3, 0);
        expect(ids(empty.lanes, 3)).toEqual([12]);
        expect(empty).toMatchObject({ aboveIssueId: null, belowIssueId: null });
        // The counts follow the card.
        expect(empty.lanes.find((l) => l.id === 1)!.total).toBe(2);
        expect(empty.lanes.find((l) => l.id === 3)!.total).toBe(1);

        // The input is left as it was, so a failed move can go back to it.
        expect(ids(lanes, 1)).toEqual([11, 12, 13]);
    });
});
