'use client';

import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { usePathname, useRouter, useSearchParams } from 'next/navigation';
import { KeyboardSensor, PointerActivationConstraints, PointerSensor } from '@dnd-kit/dom';
import type { UniqueIdentifier } from '@dnd-kit/abstract';
import { move } from '@dnd-kit/helpers';
import { DragDropProvider, DragOverlay, type DragDropManager, type DragEndEvent, type DragMoveEvent, type DragOverEvent } from '@dnd-kit/react';
import { toast } from 'sonner';
import { Alert } from '@sjolystinnovation/app-kit/ui';
import { IssuePanel } from '@/components/inbox/IssuePanel';
import { actionErrorText, errorCode, PLAN_CONFLICT } from '@/lib/actionErrors';
import { forgetOtherFolds, readFolded, storeFolded } from '@/lib/foldedColumns';
import { storeHideBots, useStoredHideBots } from '@/lib/hideBotsStore';
import { useEscapeClose } from '@/lib/useEscapeClose';
import { useOutsideClose } from '@/lib/useOutsideClose';
import { usePanelLeave } from '@/lib/panelLeave';
import { useStaleOnError } from '@/lib/useStaleOnError';
import { useVisiblePolling } from '@/lib/useVisiblePolling';
import { issueFiltersToParams, parseIssueFilters, type IssueFilters } from '@/lib/issueFilters';
import { signInHref } from '@/lib/returnTo';
import { getBoard, moveBoardCard, type CardMoveRequest } from '@/services/board';
import { getLabels } from '@/services/labels';
import { getRepos } from '@/services/repos';
import type { Board, BoardCard as Card } from '@/services/types';
import type { MultiSelectOption } from '@/components/MultiSelect';
import { HeadingAside } from '@/components/HeadingAside';
import { DraggedCard } from './BoardCard';
import { BoardFilters } from './BoardFilters';
import { BoardLane, laneDropId } from './BoardLane';
import { moveCard } from './boardOrder';

const POLL_MS = 30_000;
const BOARD_CONFLICT = 'boardConflict';
const CONFLICT_TEXT = 'The board changed. It shows the latest order now.';

const sensors = [
    // Mouse and pen drag after 5 px. Touch drags only after a 200 ms hold, so a swipe scrolls the phone instead.
    PointerSensor.configure({
        activationConstraints: (event) =>
            event.pointerType === 'touch'
                ? [new PointerActivationConstraints.Delay({ value: 200, tolerance: 5 })]
                : [new PointerActivationConstraints.Distance({ value: 5 })],
    }),
    // Enter opens the card, Space picks it up.
    KeyboardSensor.configure({ keyboardCodes: { ...KeyboardSensor.defaults.keyboardCodes, start: ['Space'] } }),
];

const plural = (n: number, one: string, many: string) => `${n} ${n === 1 ? one : many}`;

/** Where a card sits: its column and its index there. */
function placeOf(board: Board, issueId: number): { columnId: number; index: number } | null {
    for (const lane of board.columns) {
        const index = lane.cards.findIndex((c) => c.issueId === issueId);
        if (index >= 0) return { columnId: lane.id, index };
    }
    return null;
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
    const { loadError, reconnecting, succeeded, failed } = useStaleOnError(filters);
    const [repos, setRepos] = useState<MultiSelectOption<number>[]>([]);
    const [reposLoading, setReposLoading] = useState(true);
    const [labels, setLabels] = useState<MultiSelectOption<string>[]>([]);
    const [labelsLoading, setLabelsLoading] = useState(true);
    const [githubSignInNeeded, setGithubSignInNeeded] = useState(false);

    // The handlers read the board from here, since a drag fires several of them before React renders again.
    const boardRef = useRef<Board | null>(null);
    const show = (next: Board) => {
        boardRef.current = next;
        setBoard(next);
    };
    const beforeDrag = useRef<Board | null>(null);
    const dragging = useRef(false);
    // A pointer drag over a card in another lane, before the pointer is inside that lane. See onDragOver.
    const joining = useRef<{ columnId: number; target: UniqueIdentifier } | null>(null);
    // The pointer's last spot in a drag. dnd-kit moves the drag only after its dragmove handlers have run.
    const pointer = useRef<{ x: number; y: number } | null>(null);
    const moving = useRef(0);
    const cards = useRef(new Map<number, HTMLButtonElement>());
    const headingRef = useRef<HTMLHeadingElement>(null);
    const panelRef = useRef<HTMLDivElement>(null);
    const { leaveRef, afterLeave } = usePanelLeave(params.toString());

    // The folded columns, read from storage once per column when a load first shows it.
    const [folds, setFolds] = useState<Record<number, boolean>>({});
    const foldsRef = useRef(folds);
    const isFolded = (columnId: number) => folds[columnId] === true;
    const setFoldsNow = (next: Record<number, boolean>) => {
        foldsRef.current = next;
        setFolds(next);
    };
    const fold = (columnId: number, folded: boolean) => {
        storeFolded(columnId, folded);
        setFoldsNow({ ...foldsRef.current, [columnId]: folded });
    };
    const [dragActive, setDragActive] = useState(false);
    /** The folded lane a drag is over, if any. */
    const foldedTarget = (current: Board, targetId: unknown) =>
        current.columns.find((l) => laneDropId(l.id) === targetId && isFolded(l.id));

    // Only the newest request may show its answer. A drag or a move in flight holds every answer back, the order on screen wins.
    const sequence = useRef(0);
    const load = useCallback(async (f: IssueFilters) => {
        const mine = ++sequence.current;
        try {
            const next = await getBoard(f);
            if (mine !== sequence.current || dragging.current || moving.current > 0) return;
            const ids = next.columns.map((c) => c.id);
            const unread = ids.filter((id) => !(id in foldsRef.current));
            if (unread.length > 0) {
                setFoldsNow({ ...foldsRef.current, ...readFolded(unread) });
                forgetOtherFolds(ids);
            }
            boardRef.current = next;
            setBoard(next);
            succeeded();
        } catch (err) {
            if (mine !== sequence.current) return;
            failed(err, actionErrorText(err, 'Could not load the board.'));
        }
    }, [succeeded, failed]);

    // Loads now and every 30 s while the tab is visible, never during a drag.
    const poll = useCallback(() => {
        if (!dragging.current) void load(filters);
    }, [load, filters]);
    useVisiblePolling(poll, POLL_MS);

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

    const open = (card: Card) =>
        afterLeave(() => {
            const next = new URLSearchParams(params.toString());
            next.set('issue', String(card.issueId));
            replaceUrl(next);
        });

    const close = useCallback(
        () =>
            afterLeave(() => {
                const closed = issueParam;
                const next = new URLSearchParams(params.toString());
                next.delete('issue');
                replaceUrl(next);
                // Focus goes back to the card, or to the heading when the card is gone.
                ((closed !== null ? cards.current.get(closed) : undefined) ?? headingRef.current)?.focus();
            }),
        [issueParam, params, replaceUrl, afterLeave],
    );

    useEscapeClose(issueParam !== null, close);
    useOutsideClose(issueParam !== null, panelRef, close);

    const cardRef = useCallback((issueId: number, el: HTMLButtonElement | null) => {
        if (el) cards.current.set(issueId, el);
        else cards.current.delete(issueId);
    }, []);

    const onDragStart = () => {
        const current = boardRef.current;
        if (!current) return;
        dragging.current = true;
        setDragActive(true);
        beforeDrag.current = current;
        joining.current = null;
        pointer.current = null;
    };

    // dnd-kit's arrow keys go to the nearest card, which can lie past a folded column. So a step sideways into a folded
    // column is taken here, and the card moves onto its strip.
    const onDragMove = (event: DragMoveEvent, manager: DragDropManager) => {
        if (!(event.operation.activatorEvent instanceof KeyboardEvent)) {
            joinOnceInside(event, manager);
            return;
        }
        const current = boardRef.current;
        const { source, target } = event.operation;
        const step = event.by?.x ?? 0;
        if (!current || !source || !step) return;
        const onStrip = foldedTarget(current, target?.id);
        const from = onStrip ? onStrip.id : placeOf(current, Number(source.id))?.columnId;
        const index = current.columns.findIndex((l) => l.id === from);
        const next = index < 0 ? undefined : current.columns[index + Math.sign(step)];
        if (!next || !isFolded(next.id)) return;
        const strip = manager.registry.droppables.get(laneDropId(next.id));
        if (!strip?.element) return;
        event.preventDefault();
        strip.element.scrollIntoView({ block: 'nearest', inline: 'nearest' });
        const box = strip.element.getBoundingClientRect();
        const { y } = manager.dragOperation.position.current;
        const to = { x: box.left + box.width / 2, y: Math.min(Math.max(y, box.top + 20), box.bottom - 20) };
        void manager.actions.setDropTarget(strip.id).then(() => manager.actions.move({ to }));
    };

    const laneShape = (manager: DragDropManager, columnId: number) => manager.registry.droppables.get(laneDropId(columnId))?.shape;

    // The card that waits for the pointer to get inside its lane is the target again once it does, and onDragOver moves
    // the dragged card next to it. It checks the spot kept here, since dnd-kit moves the drag only after this handler.
    const joinOnceInside = (event: DragMoveEvent, manager: DragDropManager) => {
        if (event.to) pointer.current = event.to;
        const wait = joining.current;
        if (!wait || !event.to || !laneShape(manager, wait.columnId)?.containsPoint(event.to)) return;
        // The collisions are still those at the last spot, which is where the card became the one to join.
        if (!manager.collisionObserver.collisions.some((c) => c.id === wait.target)) return;
        joining.current = null;
        queueMicrotask(() => void manager.actions.setDropTarget(wait.target));
    };

    // The card moves on screen while it is dragged, within its column and into others, so the cards there make room.
    const onDragOver = (event: DragOverEvent, manager: DragDropManager) => {
        const current = boardRef.current;
        const source = event.operation.source;
        if (!current || !source) return;
        if (event.operation.target?.id !== source.id) joining.current = null;
        // A folded lane shows no cards, so the card stays where it is on screen until the drop puts it at the top.
        if (foldedTarget(current, event.operation.target?.id)) return;
        const issueId = Number(source.id);
        const items = Object.fromEntries(current.columns.map((l) => [laneDropId(l.id), l.cards.map((c) => c.issueId)]));
        const next = move(items, event);
        if (next === items) return;
        const lane = current.columns.find((l) => next[laneDropId(l.id)]?.includes(issueId));
        if (!lane) return;
        // A pointer between two lanes overlaps cards in both, and the card would swap lanes back and forth.
        // So a pointer drag joins another lane only once the pointer is inside it. Keyboard moves go by the arrow keys.
        // Until then the dragged card is the target. dnd-kit picks a new target only when the cards under the drag change,
        // which they need not do on the way in, so onDragMove makes the card the target again once the pointer is inside.
        const keyboard = event.operation.activatorEvent instanceof KeyboardEvent;
        const target = event.operation.target;
        if (!keyboard && lane.id !== placeOf(current, issueId)?.columnId) {
            if (!laneShape(manager, lane.id)?.containsPoint(pointer.current ?? event.operation.position.current)) {
                joining.current = target ? { columnId: lane.id, target: target.id } : null;
                queueMicrotask(() => void manager.actions.setDropTarget(source.id));
                return;
            }
        }
        show({ ...current, columns: moveCard(current.columns, issueId, lane.id, next[laneDropId(lane.id)].indexOf(issueId)).lanes });

        // Once the cards have moved, the dragged card is the target again, so the pointer can move it on to the next spot.
        // In its own lane the pointer is over the dragged card after a move, see cardCollision.
        // dnd-kit's own optimistic sorting does this too. The board turns that plugin off, since React renders every move here.
        // The pointer may move on while React renders, so the cards are measured anew and checked at its last spot.
        const { collisionObserver, actions, renderer, registry } = manager;
        collisionObserver.disable();
        void renderer.rendering
            .then(() => {
                for (const droppable of registry.droppables) droppable.refreshShape();
                return actions.setDropTarget(source.id);
            })
            .then(() => {
                collisionObserver.enable();
                collisionObserver.forceUpdate();
            });
    };

    // The board already shows the card where it was dropped. A drop saves that spot, a cancel puts the card back.
    const onDragEnd = (event: DragEndEvent) => {
        dragging.current = false;
        joining.current = null;
        setDragActive(false);
        const before = beforeDrag.current;
        beforeDrag.current = null;
        const current = boardRef.current;
        const source = event.operation.source;
        if (!before || !current || !source) return;
        const issueId = Number(source.id);
        const was = placeOf(before, issueId);
        const folded = event.canceled ? undefined : foldedTarget(current, event.operation.target?.id);
        if (folded && was && folded.id !== was.columnId) {
            // The top of the whole column, also above cards a filter hides.
            show({ ...current, columns: moveCard(before.columns, issueId, folded.id, 0).lanes });
            void save(issueId, { columnId: folded.id, aboveIssueId: null, belowIssueId: null, top: true }, before);
            return;
        }
        const now = placeOf(current, issueId);
        if (event.canceled || !was || !now || (now.columnId === was.columnId && now.index === was.index)) {
            show(before);
            return;
        }
        // The index on screen counts the card itself, which is the same spot counted without it.
        const moved = moveCard(before.columns, issueId, now.columnId, now.index);
        show({ ...current, columns: moved.lanes });
        void save(issueId, { columnId: now.columnId, aboveIssueId: moved.aboveIssueId, belowIssueId: moved.belowIssueId }, before);
    };

    const cardById = (id: number) => board?.columns.flatMap((l) => l.cards).find((c) => c.issueId === id);

    const save = async (issueId: number, request: CardMoveRequest, before: Board) => {
        moving.current++;
        let failure: unknown = null;
        try {
            await moveBoardCard(issueId, request);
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
        <DragDropProvider sensors={sensors} onDragStart={onDragStart} onDragMove={onDragMove} onDragOver={onDragOver} onDragEnd={onDragEnd}>
            {/* On a wide screen the board fills the window below main's padding, so the lane row and its scrollbar stay on screen. */}
            <div className="flex flex-col gap-5 min-[780px]:h-[calc(100dvh-4rem)]">
                <div className="flex flex-wrap items-baseline justify-between gap-3">
                    <h1 ref={headingRef} tabIndex={-1} className="text-[28px] font-bold outline-none">
                        Board
                    </h1>
                    <HeadingAside reconnecting={reconnecting}>
                        {board && (
                            <>
                                {plural(board.openCount, 'open issue', 'open issues')} across {plural(board.repoCount, 'repo', 'repos')}
                            </>
                        )}
                    </HeadingAside>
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
                    <div className="min-h-0 flex-1 overflow-x-auto pb-2">
                        <div className="flex h-full items-start gap-4">
                            {board.columns.map((lane) => (
                                <BoardLane
                                    key={lane.id}
                                    lane={lane}
                                    folded={isFolded(lane.id)}
                                    onFold={(f) => fold(lane.id, f)}
                                    foldDisabled={dragActive}
                                    openIssueId={issueParam}
                                    onOpen={open}
                                    cardRef={cardRef}
                                />
                            ))}
                        </div>
                    </div>
                )}

                {issueParam !== null && (
                    <div
                        ref={panelRef}
                        className="fixed inset-y-0 right-0 z-30 flex w-full flex-col overflow-y-auto bg-white [&>section]:min-[1140px]:self-stretch shadow-[0_0_32px_rgba(17,24,39,.18)] min-[780px]:w-[520px]"
                    >
                        <IssuePanel
                            key={issueParam}
                            leaveRef={leaveRef}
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
            {/* The overlay leaves an empty box in the page, outside the board's layout. A dragged card floats above the page.
                A drop lands at once, since dnd-kit starts no new drag while a drop animation runs. */}
            <DragOverlay dropAnimation={null}>
                {(source) => {
                    const card = cardById(Number(source.id));
                    return card ? <DraggedCard card={card} /> : null;
                }}
            </DragOverlay>
        </DragDropProvider>
    );
}

