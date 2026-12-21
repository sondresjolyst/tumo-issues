'use client';

import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { usePathname, useRouter, useSearchParams } from 'next/navigation';
import {
    closestCorners,
    DndContext,
    DragOverlay,
    KeyboardSensor,
    PointerSensor,
    TouchSensor,
    useSensor,
    useSensors,
    type DragEndEvent,
    type DragOverEvent,
    type DragStartEvent,
    type UniqueIdentifier,
} from '@dnd-kit/core';
import { sortableKeyboardCoordinates } from '@dnd-kit/sortable';
import { toast } from 'sonner';
import { Alert } from '@sjolystinnovation/app-kit/ui';
import { IssuePanel } from '@/components/inbox/IssuePanel';
import { actionErrorText, errorCode, PLAN_CONFLICT } from '@/lib/actionErrors';
import { storeHideBots, useStoredHideBots } from '@/lib/hideBotsStore';
import { issueFiltersToParams, parseIssueFilters, type IssueFilters } from '@/lib/issueFilters';
import { signInHref } from '@/lib/returnTo';
import { getBoard, moveBoardCard } from '@/services/board';
import { getLabels } from '@/services/labels';
import { getRepos } from '@/services/repos';
import type { Board, BoardCard as Card } from '@/services/types';
import type { MultiSelectOption } from '@/components/MultiSelect';
import { DraggedCard } from './BoardCard';
import { BoardFilters } from './BoardFilters';
import { BoardLane, laneDropId } from './BoardLane';
import { moveCard } from './boardOrder';

const POLL_MS = 30_000;
const BOARD_CONFLICT = 'boardConflict';
const CONFLICT_TEXT = 'The board changed. It shows the latest order now.';

/** The pointer sensor for mouse and pen only. Touch goes through the touch sensor, whose hold keeps phone scrolling free. */
class MouseSensor extends PointerSensor {
    static activators = [
        {
            eventName: 'onPointerDown' as const,
            handler: ({ nativeEvent: e }: { nativeEvent: PointerEvent }) => e.pointerType !== 'touch' && e.isPrimary && e.button === 0,
        },
    ];
}

const plural = (n: number, one: string, many: string) => `${n} ${n === 1 ? one : many}`;

/** Where a card sits: its column and its index there. */
function placeOf(board: Board, issueId: UniqueIdentifier): { columnId: number; index: number } | null {
    for (const lane of board.columns) {
        const index = lane.cards.findIndex((c) => c.issueId === issueId);
        if (index >= 0) return { columnId: lane.id, index };
    }
    return null;
}

/** The column and index a drop on `overId` means, a card or a lane's empty space. */
function dropSpot(board: Board, activeId: UniqueIdentifier, overId: UniqueIdentifier): { columnId: number; index: number } | null {
    const lane = board.columns.find((l) => laneDropId(l.id) === overId);
    if (lane) {
        const inLane = lane.cards.some((c) => c.issueId === activeId);
        return { columnId: lane.id, index: inLane ? lane.cards.length - 1 : lane.cards.length };
    }
    return placeOf(board, overId);
}

/** The board: plan columns across all repos, drag to move and reorder. The filters and the open issue live in the URL. */
export function BoardView() {
    const params = useSearchParams();
    const router = useRouter();
    const pathname = usePathname();
    const storedHideBots = useStoredHideBots();

    const paramsKey = params.toString();
    const filters = useMemo(
        () => parseIssueFilters(new URLSearchParams(paramsKey), storedHideBots),
        [paramsKey, storedHideBots],
    );
    const issueNumber = Number(params.get('issue'));
    const issueParam = Number.isSafeInteger(issueNumber) && issueNumber > 0 ? issueNumber : null;

    const [board, setBoard] = useState<Board | null>(null);
    const [loadError, setLoadError] = useState<string | null>(null);
    const [repos, setRepos] = useState<MultiSelectOption<number>[]>([]);
    const [reposLoading, setReposLoading] = useState(true);
    const [labels, setLabels] = useState<MultiSelectOption<string>[]>([]);
    const [labelsLoading, setLabelsLoading] = useState(true);
    const [dragged, setDragged] = useState<Card | null>(null);
    const [githubSignInNeeded, setGithubSignInNeeded] = useState(false);

    // The handlers read the board from here, since a drag fires several of them before React renders again.
    const boardRef = useRef<Board | null>(null);
    const show = (next: Board) => {
        boardRef.current = next;
        setBoard(next);
    };
    const beforeDrag = useRef<Board | null>(null);
    const dragging = useRef(false);
    const moving = useRef(0);
    const cards = useRef(new Map<number, HTMLButtonElement>());
    const headingRef = useRef<HTMLHeadingElement>(null);

    // Only the newest request may show its answer. A drag or a move in flight holds every answer back, the order on screen wins.
    const sequence = useRef(0);
    const load = useCallback(async (f: IssueFilters) => {
        const mine = ++sequence.current;
        try {
            const next = await getBoard(f);
            if (mine !== sequence.current || dragging.current || moving.current > 0) return;
            boardRef.current = next;
            setBoard(next);
            setLoadError(null);
        } catch (err) {
            if (mine !== sequence.current) return;
            setLoadError(actionErrorText(err, 'Could not load the board.'));
        }
    }, []);

    // Loads now and every 30 s while the tab is visible, never during a drag.
    useEffect(() => {
        let timer: ReturnType<typeof setInterval> | undefined;
        const start = () => {
            void load(filters);
            timer = setInterval(() => {
                if (!dragging.current) void load(filters);
            }, POLL_MS);
        };
        const stop = () => {
            clearInterval(timer);
            timer = undefined;
        };
        const onVisibility = () => {
            stop();
            if (document.visibilityState === 'visible') start();
        };
        if (document.visibilityState === 'visible') start();
        document.addEventListener('visibilitychange', onVisibility);
        return () => {
            stop();
            document.removeEventListener('visibilitychange', onVisibility);
        };
    }, [load, filters]);

    useEffect(() => {
        let active = true;
        getRepos()
            .then(
                (list) => active && setRepos(list.rows.map((r) => ({ value: r.id, label: r.name }))),
                () => {},
            )
            .finally(() => active && setReposLoading(false));
        getLabels()
            .then(
                (groups) => active && setLabels(groups.map((g) => ({ value: g.name, label: g.name }))),
                () => {},
            )
            .finally(() => active && setLabelsLoading(false));
        return () => {
            active = false;
        };
    }, []);

    const replaceUrl = useCallback(
        (next: URLSearchParams) => {
            const qs = next.toString();
            router.replace(qs ? `${pathname}?${qs}` : pathname, { scroll: false });
        },
        [router, pathname],
    );

    const setFilters = (next: IssueFilters) => {
        if (next.hideBots !== filters.hideBots) storeHideBots(next.hideBots);
        replaceUrl(issueFiltersToParams(next, params));
    };

    const open = (card: Card) => {
        const next = new URLSearchParams(params.toString());
        next.set('issue', String(card.issueId));
        replaceUrl(next);
    };

    const close = useCallback(() => {
        const closed = issueParam;
        const next = new URLSearchParams(params.toString());
        next.delete('issue');
        replaceUrl(next);
        // Focus goes back to the card, or to the heading when the card is gone.
        ((closed !== null ? cards.current.get(closed) : undefined) ?? headingRef.current)?.focus();
    }, [issueParam, params, replaceUrl]);

    useEffect(() => {
        if (issueParam === null) return;
        const onKey = (e: KeyboardEvent) => {
            if (e.key !== 'Escape' || e.defaultPrevented) return;
            // A reply being written stays open, the draft is not thrown away by Escape.
            const target = e.target;
            if (target instanceof HTMLTextAreaElement && target.hasAttribute('data-reply-box') && target.value.trim() !== '') return;
            close();
        };
        document.addEventListener('keydown', onKey);
        return () => document.removeEventListener('keydown', onKey);
    }, [issueParam, close]);

    const cardRef = useCallback((issueId: number, el: HTMLButtonElement | null) => {
        if (el) cards.current.set(issueId, el);
        else cards.current.delete(issueId);
    }, []);

    const sensors = useSensors(
        useSensor(MouseSensor, { activationConstraint: { distance: 5 } }),
        useSensor(TouchSensor, { activationConstraint: { delay: 200, tolerance: 5 } }),
        // Enter opens the card, Space picks it up.
        useSensor(KeyboardSensor, {
            coordinateGetter: sortableKeyboardCoordinates,
            keyboardCodes: { start: ['Space'], cancel: ['Escape'], end: ['Space', 'Enter', 'Tab'] },
        }),
    );

    const onDragStart = ({ active }: DragStartEvent) => {
        const current = boardRef.current;
        if (!current) return;
        dragging.current = true;
        beforeDrag.current = current;
        setDragged(current.columns.flatMap((l) => l.cards).find((c) => c.issueId === active.id) ?? null);
    };

    // A card dragged over another column joins it at once, so the cards there make room.
    const onDragOver = ({ active, over }: DragOverEvent) => {
        const current = boardRef.current;
        if (!current || !over) return;
        const from = placeOf(current, active.id);
        const to = dropSpot(current, active.id, over.id);
        if (!from || !to || from.columnId === to.columnId) return;
        show({ ...current, columns: moveCard(current.columns, Number(active.id), to.columnId, to.index).lanes });
    };

    const endDrag = () => {
        dragging.current = false;
        setDragged(null);
        const before = beforeDrag.current;
        beforeDrag.current = null;
        return before;
    };

    const onDragCancel = () => {
        const before = endDrag();
        if (before) show(before);
    };

    const onDragEnd = ({ active, over }: DragEndEvent) => {
        const before = endDrag();
        const current = boardRef.current;
        if (!before || !current) return;
        const to = over ? dropSpot(current, active.id, over.id) : null;
        const was = placeOf(before, active.id);
        if (!to || !was) {
            show(before);
            return;
        }
        const issueId = Number(active.id);
        const moved = moveCard(current.columns, issueId, to.columnId, to.index);
        const now = placeOf({ ...current, columns: moved.lanes }, issueId);
        if (now && now.columnId === was.columnId && now.index === was.index) {
            show(before);
            return;
        }
        show({ ...current, columns: moved.lanes });
        void save(issueId, to.columnId, moved.aboveIssueId, moved.belowIssueId, before);
    };

    const save = async (issueId: number, columnId: number, aboveIssueId: number | null, belowIssueId: number | null, before: Board) => {
        moving.current++;
        let failure: unknown = null;
        try {
            await moveBoardCard(issueId, { columnId, aboveIssueId, belowIssueId });
        } catch (err) {
            failure = err;
        }
        moving.current--;
        if (failure === null) return;
        const code = errorCode(failure);
        if (code === BOARD_CONFLICT || code === PLAN_CONFLICT) {
            // The owner saw an order that no longer holds, so the board shows the real one.
            toast(CONFLICT_TEXT);
            await load(filters);
            return;
        }
        show(before);
        toast.error(actionErrorText(failure, 'Could not move the card.'));
    };

    const returnTo = params.toString() ? `${pathname}?${params.toString()}` : pathname;

    return (
        <div className="flex flex-col gap-5">
            <div className="flex flex-wrap items-baseline justify-between gap-3">
                <h1 ref={headingRef} tabIndex={-1} className="text-[28px] font-bold outline-none">
                    Board
                </h1>
                {board && (
                    <div className="text-sm text-gray-600">
                        {plural(board.openCount, 'open issue', 'open issues')} across {plural(board.repoCount, 'repo', 'repos')}
                    </div>
                )}
            </div>

            <BoardFilters
                filters={filters}
                onChange={setFilters}
                repos={repos}
                reposLoading={reposLoading}
                labels={labels}
                labelsLoading={labelsLoading}
            />

            {loadError && <Alert variant="error">{loadError}</Alert>}
            {!board && !loadError && <p className="text-sm text-gray-600">Loading...</p>}
            {board && (
                <DndContext
                    sensors={sensors}
                    collisionDetection={closestCorners}
                    onDragStart={onDragStart}
                    onDragOver={onDragOver}
                    onDragEnd={onDragEnd}
                    onDragCancel={onDragCancel}
                >
                    <div className="-mx-8 overflow-x-auto px-8 pb-2">
                        <div className="flex items-start gap-4">
                            {board.columns.map((lane) => (
                                <BoardLane key={lane.id} lane={lane} openIssueId={issueParam} onOpen={open} cardRef={cardRef} />
                            ))}
                        </div>
                    </div>
                    <DragOverlay>{dragged && <DraggedCard card={dragged} />}</DragOverlay>
                </DndContext>
            )}

            {issueParam !== null && (
                <div className="fixed inset-y-0 right-0 z-30 flex w-full flex-col overflow-y-auto bg-white shadow-[0_0_32px_rgba(17,24,39,.18)] min-[780px]:w-[520px]">
                    <IssuePanel
                        key={issueParam}
                        issueId={issueParam}
                        signInHref={signInHref(returnTo)}
                        githubSignInNeeded={githubSignInNeeded}
                        onGitHubSignInNeeded={() => setGithubSignInNeeded(true)}
                        onClose={close}
                        onChanged={() => void load(filters)}
                    />
                </div>
            )}
        </div>
    );
}
