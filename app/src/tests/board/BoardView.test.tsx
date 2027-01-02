import { createElement, type ComponentProps } from 'react';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { CollisionPriority } from '@dnd-kit/abstract';
import type { DragDropProvider } from '@dnd-kit/react';
import { toast } from 'sonner';
import { BoardView } from '@/components/board/BoardView';
import { getBoard, getColumns, moveBoardCard } from '@/services/board';
import { getIssue } from '@/services/issues';
import { getLabels } from '@/services/labels';
import { getRepos } from '@/services/repos';
import { nav } from '../inbox/navigation';
import { coded, columns, issue, repos } from '../inbox/fixtures';
import { board, card } from './fixtures';

type DndProps = ComponentProps<typeof DragDropProvider>;
const dnd = vi.hoisted(() => ({ props: null as DndProps | null, droppables: new Map<string, { collisionPriority?: number }>() }));

// The real provider, with its handlers kept so a test can drop a card without pointer geometry, which jsdom lacks.
vi.mock('@dnd-kit/react', async (importOriginal) => {
    const actual = await importOriginal<typeof import('@dnd-kit/react')>();
    return {
        ...actual,
        DragDropProvider: (props: DndProps) => {
            dnd.props = props;
            return createElement(actual.DragDropProvider, props);
        },
        useDroppable: (input: Parameters<typeof actual.useDroppable>[0]) => {
            const result = actual.useDroppable(input);
            dnd.droppables.set(String(input.id), result.droppable);
            return result;
        },
    };
});
vi.mock('next/navigation', async () => (await import('../inbox/navigation')).navigationMock());
vi.mock('sonner', () => ({ toast: Object.assign(vi.fn(), { error: vi.fn() }) }));
vi.mock('@/services/board', () => ({ getBoard: vi.fn(), moveBoardCard: vi.fn(), getColumns: vi.fn() }));
vi.mock('@/services/labels', () => ({ getLabels: vi.fn() }));
vi.mock('@/services/repos', () => ({ getRepos: vi.fn(), getRepoLabels: vi.fn() }));
vi.mock('@/services/savedReplies', () => ({ getSavedReplies: vi.fn().mockResolvedValue([]) }));
vi.mock('@/services/issues', () => ({
    getIssue: vi.fn(),
    savePlan: vi.fn(),
    postComment: vi.fn(),
    getPanelWrites: vi.fn().mockResolvedValue([]),
    setIssueState: vi.fn(),
    setIssueLabels: vi.fn(),
    changeIssueLabels: vi.fn(),
}));

// Inbox holds 11 and 12, Next holds 21, Done holds closed 41.
const start = () => board([[card(11), card(12)], [card(21)], [], [card(41, { state: 'Closed' })]]);

const laneIds = (name: string) =>
    within(screen.getByRole('region', { name: `${name} column` }))
        .queryAllByRole('button')
        .flatMap((b) => b.getAttribute('data-issue-id') ?? []);

/** Drags card 11 over the top half of card 21 in Next, then drops it there or cancels. */
const dragToNext = async (canceled = false) => {
    // The pointer sits above the middle of card 21, so the card goes in above it.
    const source = { id: 11, manager: { dragOperation: { position: { current: { x: 0, y: 0 } } } } };
    const target = { id: 21, shape: { center: { x: 0, y: 10 } } };
    const resolved = () => Promise.resolve();
    const manager = {
        collisionObserver: { disable: () => {}, enable: () => {}, forceUpdate: () => {} },
        actions: { setDropTarget: resolved },
        renderer: { rendering: resolved() },
        // The pointer is inside Next, so the card may join it.
        registry: { droppables: { get: () => ({ shape: { containsPoint: () => true } }), [Symbol.iterator]: function* () {} } },
    };
    await act(async () => {
        dnd.props!.onDragStart?.({ operation: { source, activatorEvent: null } } as never, manager as never);
        dnd.props!.onDragOver?.(
            { operation: { source, target, position: source.manager.dragOperation.position }, preventDefault: () => {} } as never,
            manager as never,
        );
    });
    expect(laneIds('Next')).toEqual(['11', '21']);
    await act(async () => {
        dnd.props!.onDragEnd?.({ operation: { source, target }, canceled } as never, manager as never);
    });
};
const dropOnNext = () => dragToNext();

describe('BoardView', () => {
    beforeEach(() => {
        nav.set('');
        nav.replace.mockClear();
        dnd.props = null;
        vi.mocked(getBoard).mockReset().mockResolvedValue(start());
        vi.mocked(moveBoardCard).mockReset();
        vi.mocked(getColumns).mockReset().mockResolvedValue(columns);
        vi.mocked(getLabels).mockReset().mockResolvedValue([]);
        vi.mocked(getRepos).mockReset().mockResolvedValue(repos);
        vi.mocked(getIssue).mockReset().mockResolvedValue(issue());
        vi.mocked(toast).mockClear();
        vi.mocked(toast.error).mockClear();
    });

    it('a conflicting move reloads the board and says so', async () => {
        vi.mocked(moveBoardCard).mockRejectedValue(coded('boardConflict'));
        render(<BoardView />);
        await screen.findByText('Issue 11');
        expect(getBoard).toHaveBeenCalledTimes(1);

        await dropOnNext();

        expect(moveBoardCard).toHaveBeenCalledWith(11, { columnId: 2, aboveIssueId: null, belowIssueId: 21 });
        await waitFor(() => expect(getBoard).toHaveBeenCalledTimes(2));
        expect(toast).toHaveBeenCalledWith('The board changed. It shows the latest order now.');
        expect(toast.error).not.toHaveBeenCalled();
    });

    it('a failed move puts the card back', async () => {
        let fail: (err: unknown) => void = () => {};
        vi.mocked(moveBoardCard).mockReturnValue(new Promise((_, reject) => (fail = reject)));
        render(<BoardView />);
        await screen.findByText('Issue 11');

        await dropOnNext();
        // The card moves at once.
        expect(laneIds('Next')).toEqual(['11', '21']);

        await act(async () => fail(coded('githubUnavailable')));
        expect(laneIds('Inbox')).toEqual(['11', '12']);
        expect(laneIds('Next')).toEqual(['21']);
        expect(toast.error).toHaveBeenCalledWith('GitHub is not answering. Try again soon.');
        expect(getBoard).toHaveBeenCalledTimes(1);

        // A closed card opens the panel but cannot be dragged.
        await waitFor(() => expect(screen.getByRole('button', { name: /Issue 11/ })).toHaveAttribute('aria-roledescription'));
        expect(screen.getByRole('button', { name: /Issue 41/ })).not.toHaveAttribute('aria-roledescription');
    });

    it('a canceled drag puts the card back and saves nothing', async () => {
        render(<BoardView />);
        await screen.findByText('Issue 11');

        await dragToNext(true);

        expect(laneIds('Inbox')).toEqual(['11', '12']);
        expect(laneIds('Next')).toEqual(['21']);
        expect(moveBoardCard).not.toHaveBeenCalled();
    });

    it('clicking a card opens the issue panel and puts the issue in the url', async () => {
        const user = userEvent.setup();
        nav.set('repos=1');
        render(<BoardView />);
        await user.click(await screen.findByRole('button', { name: /Issue 11/ }));

        expect(nav.query.get('issue')).toBe('11');
        expect(nav.query.get('repos')).toBe('1');
        expect(await screen.findByRole('region', { name: 'Issue garge-app #212' })).toBeInTheDocument();
    });

    it('a click on empty board space closes the panel and focus returns to the card', async () => {
        const user = userEvent.setup();
        nav.set('issue=11');
        render(
            <main>
                <BoardView />
            </main>,
        );
        await screen.findByRole('region', { name: 'Issue garge-app #212' });
        await user.click(screen.getByRole('heading', { name: 'Board' }));

        expect(nav.query.get('issue')).toBeNull();
        expect(screen.queryByRole('region', { name: /^Issue / })).toBeNull();
        expect(screen.getByRole('button', { name: /Issue 11/ })).toHaveFocus();
    });

    it('a click on another card with the panel open switches to that issue', async () => {
        const user = userEvent.setup();
        nav.set('issue=11');
        render(
            <main>
                <BoardView />
            </main>,
        );
        await screen.findByRole('region', { name: 'Issue garge-app #212' });
        nav.replace.mockClear();
        await user.click(screen.getByRole('button', { name: /Issue 21/ }));

        expect(nav.query.get('issue')).toBe('21');
        expect(nav.replace).toHaveBeenCalledTimes(1);
    });

    it('card shows pr progress while linked prs are open', async () => {
        vi.mocked(getBoard).mockResolvedValue(
            board([[card(11, { pullRequests: { merged: 1, total: 3 } }), card(12, { pullRequests: { merged: 1, total: 1 } }), card(13)], [], [], []]),
        );
        render(<BoardView />);
        expect(await screen.findByText('1 of 3 PRs merged')).toBeInTheDocument();
        expect(screen.getByText('1 of 1 PR merged')).toBeInTheDocument();
        expect(screen.getAllByText(/PRs? merged/)).toHaveLength(2);
    });

    it('a card that closes loses its drag attributes', async () => {
        vi.useFakeTimers({ shouldAdvanceTime: true });
        try {
            vi.mocked(getBoard)
                .mockResolvedValueOnce(board([[], [], [], [card(41)]]))
                .mockResolvedValue(board([[], [], [], [card(41, { state: 'Closed' })]]));
            render(<BoardView />);
            const open = await screen.findByRole('button', { name: /Issue 41/ });
            await waitFor(() => expect(open).toHaveAttribute('aria-roledescription'));

            await act(() => vi.advanceTimersByTimeAsync(30_000));
            await screen.findByText('Closed');
            const closed = screen.getByRole('button', { name: /Issue 41/ });
            expect(closed).not.toHaveAttribute('aria-roledescription');
            expect(closed).not.toHaveAttribute('aria-pressed');
        } finally {
            vi.useRealTimers();
        }
    });

    describe('folding a column', () => {
        const FOLD_KEY = 'tumo-issues.board.folded.2';
        const foldButton = (name: string) => screen.getByRole('button', { name });

        beforeEach(() => localStorage.clear());
        afterEach(() => vi.restoreAllMocks());

        it('folds a column to its header and unfolds it again, and remembers the choice', async () => {
            const user = userEvent.setup();
            render(<BoardView />);
            await screen.findByText('Issue 21');

            await user.click(foldButton('Fold Next'));
            const next = screen.getByRole('region', { name: 'Next column' });
            expect(within(next).getByRole('heading', { name: 'Next' })).toBeInTheDocument();
            expect(within(next).getByText('1')).toBeInTheDocument();
            expect(screen.queryByText('Issue 21')).not.toBeInTheDocument();
            expect(foldButton('Unfold Next')).toHaveAttribute('aria-expanded', 'false');
            expect(localStorage.getItem(FOLD_KEY)).toBe('1');

            await user.click(foldButton('Unfold Next'));
            expect(screen.getByText('Issue 21')).toBeInTheDocument();
            expect(foldButton('Fold Next')).toHaveAttribute('aria-expanded', 'true');
            expect(localStorage.getItem(FOLD_KEY)).toBeNull();
        });

        it('a column folded earlier in this browser starts folded', async () => {
            localStorage.setItem(FOLD_KEY, '1');
            render(<BoardView />);
            await screen.findByText('Issue 11');
            expect(foldButton('Unfold Next')).toHaveAttribute('aria-expanded', 'false');
            expect(screen.queryByText('Issue 21')).not.toBeInTheDocument();
        });

        it('folding still works for the visit when storage throws', async () => {
            vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
                throw new Error('blocked');
            });
            vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
                throw new Error('blocked');
            });
            const user = userEvent.setup();
            render(<BoardView />);
            await screen.findByText('Issue 21');

            await user.click(foldButton('Fold Next'));
            expect(screen.queryByText('Issue 21')).not.toBeInTheDocument();
            expect(foldButton('Unfold Next')).toHaveAttribute('aria-expanded', 'false');
        });

        it('a card dropped on a folded column goes to the top of the whole column, also with a filter on', async () => {
            localStorage.setItem(FOLD_KEY, '1');
            nav.set('repos=1');
            vi.mocked(moveBoardCard).mockResolvedValue(undefined as never);
            render(<BoardView />);
            await screen.findByText('Issue 11');

            const source = { id: 11 };
            const target = { id: 'lane-2', shape: { center: { x: 0, y: 0 } } };
            const manager = {
                collisionObserver: { disable: () => {}, enable: () => {}, forceUpdate: () => {} },
                actions: { setDropTarget: () => Promise.resolve() },
                renderer: { rendering: Promise.resolve() },
                registry: { droppables: { get: () => ({ shape: { containsPoint: () => true } }), [Symbol.iterator]: function* () {} } },
            };
            await act(async () => {
                dnd.props!.onDragStart?.({ operation: { source, activatorEvent: null } } as never, manager as never);
                dnd.props!.onDragOver?.(
                    { operation: { source, target, position: { current: { x: 0, y: 0 } } }, preventDefault: () => {} } as never,
                    manager as never,
                );
            });
            // The card stays in view while it hovers the folded column.
            expect(laneIds('Inbox')).toEqual(['11', '12']);
            await act(async () => {
                dnd.props!.onDragEnd?.({ operation: { source, target }, canceled: false } as never, manager as never);
            });

            expect(moveBoardCard).toHaveBeenCalledWith(11, { columnId: 2, aboveIssueId: null, belowIssueId: null, top: true });
            expect(laneIds('Inbox')).toEqual(['12']);
            expect(within(screen.getByRole('region', { name: 'Next column' })).getByText('2')).toBeInTheDocument();
        });

        it('an open lane yields to its cards for the arrow keys, a folded one does not', async () => {
            const user = userEvent.setup();
            render(<BoardView />);
            await screen.findByText('Issue 21');
            expect(dnd.droppables.get('lane-2')?.collisionPriority).toBe(CollisionPriority.Low);

            await user.click(foldButton('Fold Next'));
            expect(dnd.droppables.get('lane-2')?.collisionPriority).toBeUndefined();
            await user.click(foldButton('Unfold Next'));
            expect(dnd.droppables.get('lane-2')?.collisionPriority).toBe(CollisionPriority.Low);
        });

        it('forgets folds of columns that are gone', async () => {
            localStorage.setItem('tumo-issues.board.folded.99', '1');
            localStorage.setItem('tumo-issues.hideBots', '1');
            render(<BoardView />);
            await screen.findByText('Issue 11');
            expect(localStorage.getItem('tumo-issues.board.folded.99')).toBeNull();
            expect(localStorage.getItem('tumo-issues.hideBots')).toBe('1');
        });

        it('the fold buttons wait while a card is dragged', async () => {
            render(<BoardView />);
            await screen.findByText('Issue 11');
            await act(async () => {
                dnd.props!.onDragStart?.({ operation: { source: { id: 11 }, activatorEvent: null } } as never, {} as never);
            });
            expect(foldButton('Fold Next')).toBeDisabled();
            expect(foldButton('Fold Next')).toHaveAttribute('title', 'Drop the card first');
            await act(async () => {
                dnd.props!.onDragEnd?.({ operation: { source: { id: 11 }, target: null }, canceled: true } as never, {} as never);
            });
            expect(foldButton('Fold Next')).toBeEnabled();
        });

        it('an arrow key step into a folded column puts the card on its strip', async () => {
            localStorage.setItem(FOLD_KEY, '1');
            render(<BoardView />);
            await screen.findByText('Issue 11');

            const strip = screen.getByRole('region', { name: 'Next column' });
            // jsdom has no layout, so it cannot scroll.
            strip.scrollIntoView = vi.fn();
            const setDropTarget = vi.fn(() => Promise.resolve());
            const moveTo = vi.fn();
            const manager = {
                registry: { droppables: { get: (id: string) => (id === 'lane-2' ? { id, element: strip } : undefined) } },
                dragOperation: { position: { current: { x: 100, y: 200 } } },
                actions: { setDropTarget, move: moveTo },
            };
            const preventDefault = vi.fn();
            const source = { id: 11 };
            await act(async () => {
                dnd.props!.onDragStart?.({ operation: { source, activatorEvent: null } } as never, manager as never);
                dnd.props!.onDragMove?.(
                    { by: { x: 10, y: 0 }, operation: { source, target: { id: 11 }, activatorEvent: new KeyboardEvent('keydown') }, preventDefault } as never,
                    manager as never,
                );
            });
            expect(preventDefault).toHaveBeenCalled();
            expect(setDropTarget).toHaveBeenCalledWith('lane-2');
            expect(moveTo).toHaveBeenCalled();
        });
    });

    describe('while the server is out of reach', () => {
        const unreachable = () => Object.assign(new Error('Could not load the board.'), { unreachable: true });
        const after = (ms: number) => act(() => vi.advanceTimersByTimeAsync(ms));
        const note = () => screen.queryByText('Reconnecting to the server...');

        beforeEach(() => vi.useFakeTimers({ shouldAdvanceTime: true }));
        afterEach(() => vi.useRealTimers());

        it('keeps the cards and shows the note, then refreshes when the server answers', async () => {
            vi.mocked(getBoard)
                .mockResolvedValueOnce(start())
                .mockRejectedValueOnce(unreachable())
                .mockResolvedValue(board([[card(11), card(12), card(13)], [card(21)], [], []]));
            render(<BoardView />);
            await screen.findByText('Issue 11');
            expect(note()).not.toBeInTheDocument();

            await after(30_000);
            expect(note()).toBeInTheDocument();
            expect(screen.getByText('Issue 11')).toBeInTheDocument();
            expect(screen.queryByText('Could not load the board.')).not.toBeInTheDocument();

            await after(30_000);
            expect(await screen.findByText('Issue 13')).toBeInTheDocument();
            expect(note()).not.toBeInTheDocument();
        });

        it('a first load that fails shows the error', async () => {
            vi.mocked(getBoard).mockRejectedValue(unreachable());
            render(<BoardView />);
            expect(await screen.findByText('Could not load the board.')).toBeInTheDocument();
            expect(note()).not.toBeInTheDocument();
        });

        it('a poll the API refuses still shows its error', async () => {
            vi.mocked(getBoard).mockResolvedValueOnce(start()).mockRejectedValue(new Error('The filter is not valid.'));
            render(<BoardView />);
            await screen.findByText('Issue 11');

            await after(30_000);
            expect(screen.getByText('The filter is not valid.')).toBeInTheDocument();
            expect(note()).not.toBeInTheDocument();
        });
    });
});
