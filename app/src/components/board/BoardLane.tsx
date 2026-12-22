'use client';

import { CollisionPriority } from '@dnd-kit/abstract';
import { useDroppable } from '@dnd-kit/react';
import type { BoardCard as Card, BoardLane as Lane } from '@/services/types';
import { BoardCard } from './BoardCard';

/** The drop target ID of a lane. Card IDs are issue IDs, numbers, so the two never clash. */
export const laneDropId = (columnId: number) => `lane-${columnId}`;

export interface BoardLaneProps {
    lane: Lane;
    openIssueId: number | null;
    onOpen: (card: Card) => void;
    cardRef: (issueId: number, el: HTMLButtonElement | null) => void;
}

export function BoardLane({ lane, openIssueId, onOpen, cardRef }: BoardLaneProps) {
    const group = laneDropId(lane.id);
    // Cards win over their lane, so the lane is the target only where no card is near, such as an empty lane.
    const { ref, isDropTarget } = useDroppable({ id: group, collisionPriority: CollisionPriority.Low });
    return (
        <section
            aria-label={`${lane.name} column`}
            className={`flex max-h-[calc(100dvh-6rem)] w-[280px] shrink-0 flex-col gap-2.5 rounded-xl p-3 min-[780px]:max-h-full ${isDropTarget ? 'bg-blue-50' : 'bg-gray-100'}`}
        >
            <div className="flex items-center justify-between gap-2 px-1 pt-1">
                <h2 className="truncate text-sm font-semibold">{lane.name}</h2>
                <span className="shrink-0 text-xs text-gray-600">{lane.role === 'Done' ? `Last 14 days · ${lane.total}` : lane.total}</span>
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
