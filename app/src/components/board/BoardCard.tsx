'use client';

import { useCallback } from 'react';
import { SortableKeyboardPlugin } from '@dnd-kit/dom/sortable';
import { useSortable } from '@dnd-kit/react/sortable';
import { LabelChip } from '@/components/inbox/LabelChip';
import type { BoardCard as Card } from '@/services/types';
import { cardCollision } from './cardCollision';

const cardClass = 'flex w-full flex-col gap-2 rounded-[10px] border bg-white p-3 text-left';

// The board renders every move itself, so the plugin that reorders the cards in the DOM behind React stays off.
const sortablePlugins = [SortableKeyboardPlugin];
// A closed card takes drops but never drags.
const closedDisabled = { draggable: true, droppable: false };

/** What a card shows, in the lane and under the pointer while it is dragged. */
export function CardBody({ card }: { card: Card }) {
    const closed = card.state === 'Closed';
    const muted = closed || card.authorIsBot;
    return (
        <>
            <span className="flex justify-between gap-2 text-xs text-gray-600">
                <span className="truncate">
                    {card.repoName} #{card.number}
                </span>
                {closed ? (
                    <span className="font-semibold text-violet-700">Closed</span>
                ) : (
                    <span className={card.priority === 'High' ? 'font-semibold text-red-700' : ''}>{card.priority}</span>
                )}
            </span>
            <span className={`text-sm leading-[1.35] font-semibold wrap-anywhere ${muted ? 'text-gray-700' : 'text-gray-900'}`}>{card.title}</span>
            {(card.labels.length > 0 || card.authorIsBot) && (
                <span className="flex flex-wrap gap-1.5">
                    {card.labels.map((l) => (
                        <LabelChip key={l.name} label={l} />
                    ))}
                    {card.authorIsBot && (
                        <span className="rounded-full border border-gray-200 bg-gray-100 px-2 text-xs text-gray-700">bot</span>
                    )}
                </span>
            )}
            {card.pullRequests && (
                <span className="text-xs text-gray-600">
                    {card.pullRequests.merged} of {card.pullRequests.total} {card.pullRequests.total === 1 ? 'PR' : 'PRs'} merged
                </span>
            )}
        </>
    );
}

export interface BoardCardProps {
    card: Card;
    /** The card's place in its lane. */
    index: number;
    /** The drop target ID of the card's lane. */
    group: string;
    open: boolean;
    onOpen: (card: Card) => void;
    cardRef: (issueId: number, el: HTMLButtonElement | null) => void;
}

/** A card on the board. Open cards drag, closed ones only open the issue, since a closed card leaves the board outside Done. */
export function BoardCard({ card, index, group, open, onOpen, cardRef }: BoardCardProps) {
    const closed = card.state === 'Closed';
    const { ref, targetRef, isDragging } = useSortable({
        id: card.issueId,
        index,
        group,
        disabled: closed ? closedDisabled : false,
        plugins: sortablePlugins,
        collisionDetector: cardCollision,
    });
    // A closed card is only a drop target, so cards still drop between closed ones in Done and it carries no drag attributes.
    const attach = useCallback(
        (el: HTMLButtonElement | null) => {
            (closed ? targetRef : ref)(el);
            cardRef(card.issueId, el);
        },
        [closed, ref, targetRef, cardRef, card.issueId],
    );
    return (
        <button
            type="button"
            ref={attach}
            data-issue-id={card.issueId}
            onClick={() => onOpen(card)}
            className={`${cardClass} ${open ? 'border-blue-700 ring-1 ring-blue-700' : 'border-gray-200'} ${closed ? 'cursor-pointer' : 'cursor-grab touch-manipulation'} ${isDragging ? 'opacity-40' : ''} hover:border-gray-300 focus-visible:outline-2 focus-visible:outline-blue-700`}
        >
            <CardBody card={card} />
        </button>
    );
}

/** The card under the pointer while it is dragged. */
export function DraggedCard({ card }: { card: Card }) {
    // The tilt sits on the inner box. Drop targets are found from the outer box, which a tilt would widen past the lane edge.
    return (
        <div>
            <div className={`${cardClass} -rotate-[1.5deg] cursor-grabbing border-2 border-blue-700 p-[11px] shadow-[0_8px_20px_rgba(17,24,39,.15)]`}>
                <CardBody card={card} />
            </div>
        </div>
    );
}
