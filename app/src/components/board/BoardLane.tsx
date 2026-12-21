'use client';

import { useDroppable } from '@dnd-kit/core';
import { SortableContext, verticalListSortingStrategy } from '@dnd-kit/sortable';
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
    const { setNodeRef, isOver } = useDroppable({ id: laneDropId(lane.id) });
    return (
        <section
            aria-label={`${lane.name} column`}
            className={`flex max-h-[calc(100dvh-6rem)] w-[280px] shrink-0 flex-col gap-2.5 rounded-xl p-3 min-[780px]:max-h-full ${isOver ? 'bg-blue-50' : 'bg-gray-100'}`}
        >
            <div className="flex items-center justify-between gap-2 px-1 pt-1">
                <h2 className="truncate text-sm font-semibold">{lane.name}</h2>
                <span className="shrink-0 text-xs text-gray-600">{lane.role === 'Done' ? `Last 14 days · ${lane.total}` : lane.total}</span>
            </div>
            <SortableContext id={laneDropId(lane.id)} items={lane.cards.map((c) => c.issueId)} strategy={verticalListSortingStrategy}>
                <div ref={setNodeRef} className="-m-1 flex min-h-16 flex-col gap-2.5 overflow-y-auto p-1">
                    {lane.cards.map((card) => (
                        <BoardCard key={card.issueId} card={card} open={card.issueId === openIssueId} onOpen={onOpen} cardRef={cardRef} />
                    ))}
                    {lane.cards.length === 0 && (
                        <p className="rounded-[10px] border border-dashed border-gray-300 px-3 py-5 text-center text-[13px] text-gray-600">
                            No issues
                        </p>
                    )}
                </div>
            </SortableContext>
        </section>
    );
}
