import { CollisionPriority, CollisionType, type Collision, type CollisionDetector } from '@dnd-kit/abstract';
import { defaultCollisionDetection, pointerIntersection, shapeIntersection } from '@dnd-kit/collision';
import type { Draggable, Droppable } from '@dnd-kit/dom';
import { isSortable } from '@dnd-kit/dom/sortable';

// The board registers only DOM cards and lanes.
const dom = (droppable: unknown) => droppable as Droppable;

function lastIndex(droppables: Iterable<unknown>, group: unknown) {
    let last = -1;
    for (const entry of droppables) {
        const card = dom(entry);
        if (isSortable(card) && card.sortable.group === group) last = Math.max(last, card.sortable.index);
    }
    return last;
}

/**
 * dnd-kit's own rule, for the part of a lane on screen. The board measures every card after a move, and a card out of view
 * keeps that spot above or below the list while the lane scrolls, so the card would land there out of sight.
 */
function inView(input: Parameters<CollisionDetector>[0], registry: { droppables: { get(id: unknown): unknown } }) {
    const droppable = dom(input.droppable);
    const box = droppable.shape?.boundingRectangle;
    const list = isSortable(droppable) ? dom(registry.droppables.get(droppable.sortable.group))?.shape?.boundingRectangle : undefined;
    if (!box || !list) return defaultCollisionDetection(input);
    if (box.bottom <= list.top || box.top >= list.bottom) return null;
    const { y } = input.dragOperation.position.current;
    // Over a lane's header the cards it shows count by how far the dragged card covers them.
    return y >= list.top && y <= list.bottom ? defaultCollisionDetection(input) : shapeIntersection(input);
}

/**
 * A pointer drag passes a card in its own lane only where the dragged card lands after the move, so the pointer is over
 * the dragged card again once the cards have moved. Elsewhere in its lane the dragged card stays the target, and the card
 * moves once the pointer reaches that spot on another card. Above the first card, the lane header included, and below
 * the last card, the card goes to that end of the lane. Other lanes keep dnd-kit's own rule for the cards they show, and
 * keyboard moves keep it throughout.
 */
export const cardCollision: CollisionDetector = (input) => {
    const { dragOperation } = input;
    const source = dragOperation.source as Draggable | null;
    const droppable = dom(input.droppable);
    const pointer = dragOperation.position.current;
    if (!isSortable(source) || !pointer || dragOperation.activatorEvent instanceof KeyboardEvent) return defaultCollisionDetection(input);
    const group = source.sortable.group;
    const registry = droppable.manager?.registry;
    const lane = group === undefined ? undefined : registry?.droppables.get(group);
    const section = dom(lane)?.element?.closest('section')?.getBoundingClientRect();
    const inLane = section && pointer.x >= section.left && pointer.x <= section.right && pointer.y >= section.top && pointer.y <= section.bottom;
    if (!registry) return defaultCollisionDetection(input);
    if (!inLane) return inView(input, registry);

    const pointerOn = (value: number): Collision => ({ id: droppable.id, value, type: CollisionType.PointerIntersection, priority: CollisionPriority.High });
    if (droppable.id === source.id) {
        // A value of 0 ranks below every card the pointer is over, since those score by their distance.
        return pointerIntersection(input) ?? pointerOn(0);
    }
    if (!isSortable(droppable) || droppable.sortable.group !== group) return inView(input, registry);

    // dnd-kit drops the measurements of a card scrolled out of view, the dragged card included, and the board's own
    // measurements of such cards go stale as the lane scrolls. So the lane order comes from the card indices.
    const index = droppable.sortable.index;
    const box = droppable.shape?.boundingRectangle;
    const list = lane?.shape?.boundingRectangle;
    const inList = list === undefined || (pointer.y >= list.top && pointer.y <= list.bottom);
    // Cards scrolled out of view lie under the header and below the list. Over them the card would wander through the
    // lane while it scrolls.
    const hit = box && inList ? pointerIntersection(input) : null;
    if (box && hit) {
        const own = registry.droppables.get(source.id)?.shape ?? dragOperation.shape?.current;
        const height = own?.boundingRectangle.height ?? 0;
        const landed = index > source.sortable.index ? pointer.y >= box.bottom - height : pointer.y <= box.top + height;
        return landed ? hit : null;
    }

    const above = (box !== undefined && pointer.y < box.top) || (list !== undefined && pointer.y < list.top);
    const below = (box !== undefined && pointer.y > box.bottom) || (list !== undefined && pointer.y > list.bottom);
    const end = (above && index === 0) || (below && index === lastIndex(registry.droppables, group));
    if (!end) return null;
    const middle = box ? (box.top + box.bottom) / 2 : above ? list?.top : list?.bottom;
    // Above the dragged card's own fallback of 0.
    return pointerOn(1 / (1 + Math.abs(pointer.y - (middle ?? pointer.y))));
};
