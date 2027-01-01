import { CollisionPriority, CollisionType, type Collision, type CollisionDetector } from '@dnd-kit/abstract';
import { defaultCollisionDetection, pointerIntersection } from '@dnd-kit/collision';
import type { Draggable, Droppable } from '@dnd-kit/dom';
import { isSortable } from '@dnd-kit/dom/sortable';

// The board registers only DOM cards and lanes.
const dom = (droppable: unknown) => droppable as Droppable;

function laneEnds(droppables: Iterable<unknown>, group: unknown) {
    let top = Infinity;
    let bottom = -Infinity;
    for (const entry of droppables) {
        const card = dom(entry);
        if (!isSortable(card) || card.sortable.group !== group || !card.shape) continue;
        top = Math.min(top, card.shape.boundingRectangle.top);
        bottom = Math.max(bottom, card.shape.boundingRectangle.top);
    }
    return { top, bottom };
}

/**
 * A pointer drag passes a card in its own lane only where the dragged card lands after the move, so the pointer is over
 * the dragged card again once the cards have moved. Elsewhere in its lane the dragged card stays the target, and the card
 * moves once the pointer reaches that spot on another card. Above the first card, the lane header included, and below
 * the last card, the card goes to that end of the lane. Keyboard moves and other lanes keep dnd-kit's own rule.
 */
export const cardCollision: CollisionDetector = (input) => {
    const { dragOperation } = input;
    const source = dragOperation.source as Draggable | null;
    const droppable = dom(input.droppable);
    const pointer = dragOperation.position.current;
    if (!isSortable(source) || !pointer || dragOperation.activatorEvent instanceof KeyboardEvent) return defaultCollisionDetection(input);
    const group = source.sortable.group;
    const registry = droppable.manager?.registry;
    const own = registry?.droppables.get(source.id)?.shape?.boundingRectangle;
    const lane = group === undefined ? undefined : registry?.droppables.get(group);
    const section = dom(lane)?.element?.closest('section')?.getBoundingClientRect();
    const inLane = section && pointer.x >= section.left && pointer.x <= section.right && pointer.y >= section.top && pointer.y <= section.bottom;
    if (!registry || !own || !inLane) return defaultCollisionDetection(input);

    const pointerOn = (value: number): Collision => ({ id: droppable.id, value, type: CollisionType.PointerIntersection, priority: CollisionPriority.High });
    if (droppable.id === source.id) {
        // A value of 0 ranks below every card the pointer is over, since those score by their distance.
        return pointerIntersection(input) ?? pointerOn(0);
    }
    if (!isSortable(droppable) || droppable.sortable.group !== group) return defaultCollisionDetection(input);
    const box = droppable.shape?.boundingRectangle;
    if (!box) return null;
    const hit = pointerIntersection(input);
    if (hit) {
        const landed = box.top > own.top ? pointer.y >= box.bottom - own.height : pointer.y <= box.top + own.height;
        return landed ? hit : null;
    }

    const ends = laneEnds(registry.droppables, group);
    // A scrolled lane can hide its first or last card, so the visible list counts as well.
    const list = lane?.shape?.boundingRectangle;
    const first = box.top === ends.top && (pointer.y < box.top || (list !== undefined && pointer.y < list.top));
    const last = box.top === ends.bottom && (pointer.y > box.bottom || (list !== undefined && pointer.y > list.bottom));
    // Above the dragged card's own fallback of 0.
    return first || last ? pointerOn(1 / (1 + Math.abs(pointer.y - (box.top + box.bottom) / 2))) : null;
};
