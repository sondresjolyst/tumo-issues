'use client';

import { useEffect, useRef } from 'react';
import { CollisionPriority, type CollisionDetector } from '@dnd-kit/abstract';
import { defaultCollisionDetection, pointerIntersection } from '@dnd-kit/collision';
import { useDroppable } from '@dnd-kit/react';
import type { BoardCard as Card, BoardLane as Lane } from '@/services/types';
import { BoardCard } from './BoardCard';

/** The drop target ID of a lane. Card IDs are issue IDs, numbers, so the two never clash. */
export const laneDropId = (columnId: number) => `lane-${columnId}`;

// The detectors carry the priority, since dnd-kit keeps the first collisionPriority a droppable gets and a lane folds while mounted.
// Cards win over their lane, so the lane is the target only where no card is near, such as an empty lane.
const laneCollision: CollisionDetector = (input) => {
    const collision = defaultCollisionDetection(input);
    return collision && { ...collision, priority: CollisionPriority.Low };
};
// A folded lane shows no cards. It is the target while the pointer is on the strip, over cards near it in other lanes.
const foldedCollision: CollisionDetector = (input) => {
    const collision = pointerIntersection(input);
    return collision && { ...collision, priority: CollisionPriority.Highest };
};

export interface BoardLaneProps {
    lane: Lane;
    /** A folded lane shows only its header, as a narrow strip. A card dropped on it goes to the top. */
    folded: boolean;
    onFold: (folded: boolean) => void;
    openIssueId: number | null;
    onOpen: (card: Card) => void;
    cardRef: (issueId: number, el: HTMLButtonElement | null) => void;
}

function FoldIcon({ folded }: { folded: boolean }) {
    return (
        <svg width="14" height="14" viewBox="0 0 14 14" fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
            <path d={folded ? 'M3.5 3.5L7 7l-3.5 3.5M7.5 3.5L11 7l-3.5 3.5' : 'M10.5 3.5L7 7l3.5 3.5M6.5 3.5L3 7l3.5 3.5'} />
        </svg>
    );
}

export function BoardLane({ lane, folded, onFold, openIssueId, onOpen, cardRef }: BoardLaneProps) {
    const group = laneDropId(lane.id);
    const { ref, isDropTarget } = useDroppable({ id: group, collisionDetector: folded ? foldedCollision : laneCollision });

    // The fold button moves between the two layouts, so it keeps the focus after a click.
    const button = useRef<HTMLButtonElement>(null);
    const toggled = useRef(false);
    useEffect(() => {
        if (!toggled.current) return;
        toggled.current = false;
        button.current?.focus();
    }, [folded]);

    const label = `${folded ? 'Unfold' : 'Fold'} ${lane.name}`;
    const foldButton = (
        <button
            ref={button}
            type="button"
            aria-expanded={!folded}
            aria-label={label}
            title={label}
            onClick={() => {
                toggled.current = true;
                onFold(!folded);
            }}
            className="flex size-7 shrink-0 items-center justify-center rounded-md text-gray-600 hover:bg-gray-200 hover:text-gray-900 focus-visible:outline-2 focus-visible:outline-blue-700"
        >
            <FoldIcon folded={folded} />
        </button>
    );
    const background = isDropTarget ? 'bg-blue-50' : 'bg-gray-100';

    if (folded) {
        return (
            <section
                ref={ref}
                aria-label={`${lane.name} column`}
                className={`flex max-h-[calc(100dvh-6rem)] w-11 shrink-0 flex-col items-center gap-2 self-stretch rounded-xl py-2 min-[780px]:max-h-full ${background}`}
            >
                {foldButton}
                <span className="text-xs text-gray-600">{lane.total}</span>
                <h2 className="min-h-0 overflow-hidden text-sm font-semibold text-ellipsis whitespace-nowrap [writing-mode:vertical-rl]">{lane.name}</h2>
            </section>
        );
    }

    return (
        <section
            aria-label={`${lane.name} column`}
            className={`flex max-h-[calc(100dvh-6rem)] w-[280px] shrink-0 flex-col gap-2.5 rounded-xl p-3 min-[780px]:max-h-full ${background}`}
        >
            <div className="-my-1 flex items-center gap-2 pl-1">
                <h2 className="min-w-0 flex-1 truncate text-sm font-semibold">{lane.name}</h2>
                <span className="shrink-0 text-xs text-gray-600">{lane.role === 'Done' ? `Last 14 days · ${lane.total}` : lane.total}</span>
                {foldButton}
            </div>
            <div ref={ref} className="-m-1 flex min-h-16 flex-col gap-2.5 overflow-y-auto p-1">
                {lane.cards.map((card, index) => (
                    <BoardCard
                        // A card that closes or reopens mounts anew, so the drag attributes of the old state never stay behind.
                        key={`${card.issueId}-${card.state}`}
                        card={card}
                        index={index}
                        group={group}
                        open={card.issueId === openIssueId}
                        onOpen={onOpen}
                        cardRef={cardRef}
                    />
                ))}
                {lane.cards.length === 0 && (
                    <p className="rounded-[10px] border border-dashed border-gray-300 px-3 py-5 text-center text-[13px] text-gray-600">
                        No issues
                    </p>
                )}
            </div>
        </section>
    );
}
