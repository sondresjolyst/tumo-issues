import { CollisionType, type CollisionDetector } from '@dnd-kit/abstract';
import { cardCollision } from '@/components/board/cardCollision';

vi.mock('@dnd-kit/dom/sortable', () => ({ isSortable: (entry: { sortable?: unknown } | null) => entry?.sortable !== undefined }));

const rect = (top: number, height: number, left = 0, width = 260) => ({
    boundingRectangle: { top, left, width, height, right: left + width, bottom: top + height },
    center: { x: left + width / 2, y: top + height / 2 },
    area: width * height,
    containsPoint: (p: { x: number; y: number }) => p.x >= left && p.x <= left + width && p.y >= top && p.y <= top + height,
    intersectionArea(other: { boundingRectangle: { top: number; left: number; right: number; bottom: number } }) {
        const o = other.boundingRectangle;
        const w = Math.min(left + width, o.right) - Math.max(left, o.left);
        const h = Math.min(top + height, o.bottom) - Math.max(top, o.top);
        return w > 0 && h > 0 ? w * h : 0;
    },
});
type Shape = ReturnType<typeof rect>;

const CARD = 69;
const DRAGGED = 'dragged';

/**
 * Two lanes of 40 cards, both scrolled to their end. Each section starts at 40 with its header at 60, and each visible
 * list spans 100 to 500. The Inbox is at x 0 and Next at x 300. dnd-kit has no shape for a card out of view. After a
 * move the board measures every card, and a card out of view keeps that shape, above or below the list.
 */
function board(inbox: Record<number, Shape>, dragged: { index: number; shape?: Shape }, next: Record<number, Shape> = {}) {
    const byId = new Map<unknown, object>();
    const registry = { droppables: { get: (id: unknown) => byId.get(id), [Symbol.iterator]: () => byId.values() } };
    const manager = { registry };
    const lane = (group: string, left: number, shapes: Record<number, Shape>, skip?: number) => {
        const section = document.createElement('section');
        section.getBoundingClientRect = () => ({ top: 40, bottom: 520, left, right: left + 280, width: 280, height: 480, x: left, y: 40, toJSON: () => ({}) });
        const list = document.createElement('div');
        section.append(list);
        byId.set(group, { id: group, shape: rect(100, 400, left + 10), element: list, manager });
        for (let index = 0; index < 40; index++) {
            if (index !== skip) byId.set(`${group}-${index}`, { id: `${group}-${index}`, shape: shapes[index], sortable: { group, index }, manager });
        }
    };
    lane('inbox', 0, inbox, dragged.index);
    lane('next', 300, next);
    byId.set(DRAGGED, { id: DRAGGED, shape: dragged.shape, sortable: { group: 'inbox', index: dragged.index }, manager });
    return byId;
}

const detect = (byId: Map<unknown, object>, id: unknown, pointer: { x: number; y: number }) =>
    cardCollision({
        dragOperation: {
            source: byId.get(DRAGGED),
            shape: { current: rect(pointer.y - CARD / 2, CARD, pointer.x - 130) },
            position: { current: pointer },
            activatorEvent: new MouseEvent('pointerdown'),
        },
        droppable: byId.get(id),
    } as unknown as Parameters<CollisionDetector>[0]);

const inboxHeader = { x: 140, y: 60 };

describe('cardCollision in a scrolled lane', () => {
    it('takes the last card to the top over the header, with the first card never measured', () => {
        const byId = board({ 38: rect(350, CARD, 10) }, { index: 39, shape: rect(430, CARD, 10) });
        expect(detect(byId, 'inbox-0', inboxHeader)).not.toBeNull();
    });

    it('takes the card to the top over the header, past a card out of view there', () => {
        // After a swap the board measured the cards out of view, where they were then.
        const byId = board({ 0: rect(-2340, CARD, 10), 30: rect(30, CARD, 10) }, { index: 38, shape: rect(350, CARD, 10) });
        expect(detect(byId, 'inbox-30', inboxHeader)).toBeNull();
        expect(detect(byId, 'inbox-0', inboxHeader)).not.toBeNull();
    });

    it('keeps the card at the top while the lane scrolls on under the header', () => {
        // The card moved to the top and out of view, so dnd-kit dropped its shape. Card 1 lies under the header.
        const byId = board({ 1: rect(30, CARD, 10) }, { index: 0 });
        expect(detect(byId, 'inbox-1', inboxHeader)).toBeNull();
        expect(detect(byId, DRAGGED, inboxHeader)).toEqual(expect.objectContaining({ value: 0 }));
    });

    it('passes a taller card in view only once the pointer reaches its landing spot, with the dragged card out of view', () => {
        const byId = board({ 30: rect(300, 120, 10) }, { index: 0 });
        expect(detect(byId, 'inbox-30', { x: 140, y: 330 })).toBeNull();
        expect(detect(byId, 'inbox-30', { x: 140, y: 400 })).not.toBeNull();
    });

    it('ignores a card out of view when the pointer is above the lane', () => {
        const byId = board({ 0: rect(-2311, CARD, 10), 29: rect(-20, CARD, 10) }, { index: 38, shape: rect(350, CARD, 10) });
        expect(detect(byId, 'inbox-29', { x: 140, y: 20 })).toBeNull();
    });

    it('joins another lane at the card it shows under its header, not at a card out of view there', () => {
        // Next scrolled on under the pointer. Card 33 is out of view, with the shape the board measured before. The top
        // of card 34 lies under the header, with the pointer on it.
        const byId = board({ 37: rect(270, CARD, 10) }, { index: 38, shape: rect(350, CARD, 10) }, { 33: rect(-29, CARD, 310), 34: rect(50, CARD, 310) });
        const nextHeader = { x: 440, y: 60 };
        expect(detect(byId, 'next-33', nextHeader)).toBeNull();
        expect(detect(byId, 'next-34', nextHeader)).toEqual(expect.objectContaining({ type: CollisionType.ShapeIntersection }));
        // Along the Inbox header the dragged card reaches over into Next.
        expect(detect(byId, 'next-33', { x: 270, y: 60 })).toBeNull();
    });
});
