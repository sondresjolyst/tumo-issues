import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { InboxView } from '@/components/inbox/InboxView';
import { UntriagedProvider } from '@/services/untriaged';
import { getInbox, triage } from '@/services/inbox';
import { getIssue, postComment, savePlan } from '@/services/issues';
import { getRepos } from '@/services/repos';
import { getColumns } from '@/services/board';
import { nav } from './navigation';
import type { Plan } from '@/services/types';
import { coded, columns, issue, item, page, repos } from './fixtures';

vi.mock('next/navigation', async () => (await import('./navigation')).navigationMock());
vi.mock('@/services/inbox', () => ({ getInbox: vi.fn(), triage: vi.fn() }));
vi.mock('@/services/repos', () => ({ getRepos: vi.fn(), getRepoLabels: vi.fn() }));
vi.mock('@/services/savedReplies', () => ({ getSavedReplies: vi.fn().mockResolvedValue([]) }));
vi.mock('@/services/board', () => ({ getColumns: vi.fn() }));
vi.mock('@/services/issues', () => ({
    getIssue: vi.fn(),
    savePlan: vi.fn(),
    postComment: vi.fn(),
    getPanelWrites: vi.fn().mockResolvedValue([]),
    setIssueState: vi.fn(),
    setIssueLabels: vi.fn(),
    changeIssueLabels: vi.fn(),
}));

const HIDE_BOTS_KEY = 'tumo-issues.hideBots';
const SHOW_TRIAGED_KEY = 'tumo-issues.showTriaged';
const refreshBadge = vi.fn();

const renderInbox = () =>
    render(
        <UntriagedProvider refresh={refreshBadge}>
            <InboxView />
        </UntriagedProvider>,
    );

const rows = [
    item(),
    item({ id: 2, issueId: 12, repoName: 'garge-api', number: 133, title: 'Battery level jumps', kind: 'CommentCreated', excerpt: 'Any news?' }),
];

describe('InboxView', () => {
    beforeEach(() => {
        vi.mocked(getInbox).mockReset().mockResolvedValue(page(rows));
        vi.mocked(triage).mockReset().mockResolvedValue();
        vi.mocked(getRepos).mockReset().mockResolvedValue(repos);
        vi.mocked(getIssue).mockReset().mockResolvedValue(issue());
        vi.mocked(getColumns).mockReset().mockResolvedValue(columns);
        vi.mocked(savePlan).mockReset();
        refreshBadge.mockReset();
        nav.replace.mockClear();
        nav.set('');
        localStorage.clear();
        sessionStorage.clear();
    });

    it('mark triaged is disabled with a reason until something is selected', async () => {
        const user = userEvent.setup();
        renderInbox();
        const button = await screen.findByRole('button', { name: 'Mark triaged' });
        expect(button).toBeDisabled();
        expect(button).toHaveAccessibleDescription('Select items to act on them');

        // The toolbar renders before the rows, so the row checkbox has to be awaited on its own.
        await user.click(await screen.findByRole('checkbox', { name: 'Select garge-api #133' }));
        expect(button).toBeEnabled();

        vi.mocked(getInbox).mockClear();
        await user.click(button);
        expect(triage).toHaveBeenCalledWith([2]);
        // Paging shifts after triage, so the list starts over from the first page.
        await waitFor(() => expect(getInbox).toHaveBeenCalledWith(expect.objectContaining({ page: 1 })));
        expect(refreshBadge).toHaveBeenCalled();
        await waitFor(() => expect(button).toBeDisabled());
    });

    it('hide bots is remembered', async () => {
        const user = userEvent.setup();
        const first = renderInbox();
        await user.click(await screen.findByRole('switch', { name: 'Hide bots' }));
        await waitFor(() => expect(getInbox).toHaveBeenLastCalledWith(expect.objectContaining({ hideBots: true })));
        expect(localStorage.getItem(HIDE_BOTS_KEY)).toBe('1');
        first.unmount();

        nav.set('');
        vi.mocked(getInbox).mockClear();
        renderInbox();
        expect(await screen.findByRole('switch', { name: 'Hide bots' })).toHaveAttribute('aria-checked', 'true');
        await waitFor(() => expect(getInbox).toHaveBeenCalled());
        expect(getInbox).not.toHaveBeenCalledWith(expect.objectContaining({ hideBots: false }));
    });

    it('shows only untriaged items until show triaged is on, and remembers it', async () => {
        const user = userEvent.setup();
        const first = renderInbox();
        const toggle = await screen.findByRole('switch', { name: 'Show triaged' });
        expect(toggle).toHaveAttribute('aria-checked', 'false');
        await waitFor(() => expect(getInbox).toHaveBeenCalledWith(expect.objectContaining({ includeTriaged: false })));

        await user.click(toggle);
        await waitFor(() => expect(getInbox).toHaveBeenLastCalledWith(expect.objectContaining({ includeTriaged: true, page: 1 })));
        expect(nav.query.get('triaged')).toBe('1');
        expect(localStorage.getItem(SHOW_TRIAGED_KEY)).toBe('1');
        first.unmount();

        nav.set('');
        vi.mocked(getInbox).mockClear();
        renderInbox();
        expect(await screen.findByRole('switch', { name: 'Show triaged' })).toHaveAttribute('aria-checked', 'true');
        await waitFor(() => expect(getInbox).toHaveBeenCalled());
        expect(getInbox).not.toHaveBeenCalledWith(expect.objectContaining({ includeTriaged: false }));
    });

    it('says there is nothing to triage when only triaged items are left', async () => {
        const user = userEvent.setup();
        vi.mocked(getInbox).mockResolvedValue(page([]));
        renderInbox();
        expect(await screen.findByText('Nothing to triage.')).toBeInTheDocument();

        await user.click(screen.getByRole('switch', { name: 'Show triaged' }));
        expect(await screen.findByText('No issues or comments match.')).toBeInTheDocument();
    });

    it('marking the last item of the last page triaged moves back a page', async () => {
        const user = userEvent.setup();
        const last = item({ id: 51, issueId: 61, number: 300, title: 'Last one' });
        vi.mocked(getInbox).mockImplementation(async (q) => (q.page === 1 ? page(rows, { total: 51 }) : page([last], { page: 2, total: 51 })));
        renderInbox();
        await user.click(await screen.findByRole('button', { name: 'Next' }));
        await user.click(await screen.findByRole('checkbox', { name: 'Select garge-app #300' }));

        vi.mocked(getInbox).mockImplementation(async (q) => (q.page === 1 ? page(rows, { total: 50 }) : page([], { page: 2, total: 50 })));
        await user.click(screen.getByRole('button', { name: 'Mark triaged' }));
        expect(triage).toHaveBeenCalledWith([51]);
        await waitFor(() => expect(getInbox).toHaveBeenLastCalledWith(expect.objectContaining({ page: 1 })));
        expect(await screen.findByText('Sensor shows offline after firmware update')).toBeInTheDocument();
        expect(screen.queryByText(/Nothing to triage/)).toBeNull();
    });

    it('still loads when storage is blocked', async () => {
        const blocked = vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
            throw new DOMException('blocked', 'SecurityError');
        });
        const blockedSet = vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
            throw new DOMException('blocked', 'SecurityError');
        });
        try {
            const user = userEvent.setup();
            renderInbox();
            expect(await screen.findByText('Sensor shows offline after firmware update')).toBeInTheDocument();
            await user.click(screen.getByRole('switch', { name: 'Hide bots' }));
            await waitFor(() => expect(getInbox).toHaveBeenLastCalledWith(expect.objectContaining({ hideBots: true })));
        } finally {
            blocked.mockRestore();
            blockedSet.mockRestore();
        }
    });

    it('filters are kept in the url', async () => {
        const user = userEvent.setup();
        nav.set('repos=1,2&show=issues&issue=11');
        renderInbox();
        await waitFor(() =>
            expect(getInbox).toHaveBeenCalledWith({ repoIds: [1, 2], hideBots: false, show: 'issues', page: 1, includeTriaged: false }),
        );
        // The open panel survives a reload.
        expect(await screen.findByRole('region', { name: 'Issue garge-app #212' })).toBeInTheDocument();
        expect(getIssue).toHaveBeenCalledWith(11);

        await user.selectOptions(screen.getByRole('combobox', { name: 'Show' }), 'comments');
        expect(nav.query.get('show')).toBe('comments');
        expect(nav.query.get('repos')).toBe('1,2');
        expect(nav.query.get('issue')).toBe('11');
        await waitFor(() => expect(getInbox).toHaveBeenLastCalledWith(expect.objectContaining({ show: 'comments' })));

        await user.click(screen.getByRole('switch', { name: 'Hide bots' }));
        expect(nav.query.get('hideBots')).toBe('1');
    });

    it('escape closes the panel and focus returns to the row', async () => {
        const user = userEvent.setup();
        renderInbox();
        const row = await screen.findByRole('button', { name: /Sensor shows offline/ });
        await user.click(row);
        expect(nav.query.get('issue')).toBe('11');
        const panel = await screen.findByRole('region', { name: 'Issue garge-app #212' });
        await user.click(within(panel).getByRole('heading', { name: /Sensor shows offline/ }));

        await user.keyboard('{Escape}');
        expect(screen.queryByRole('region', { name: /Issue/ })).toBeNull();
        expect(nav.query.get('issue')).toBeNull();
        expect(row).toHaveFocus();
    });

    it('escape keeps the panel open while the reply box holds text', async () => {
        const user = userEvent.setup();
        nav.set('issue=11');
        renderInbox();
        await user.type(await screen.findByRole('textbox', { name: 'Reply on GitHub' }), 'Draft');
        await user.keyboard('{Escape}');
        expect(screen.getByRole('region', { name: 'Issue garge-app #212' })).toBeInTheDocument();

        // A typed note saves first, then the panel closes.
        vi.mocked(savePlan).mockResolvedValue({ columnId: 1, previousColumnId: null, priority: 'Normal', note: 'Note', rank: 'a' });
        await user.type(screen.getByRole('textbox', { name: 'Private note' }), 'Note');
        await user.keyboard('{Escape}');
        await waitFor(() => expect(screen.queryByRole('region', { name: /Issue/ })).toBeNull());
    });

    it('a click on the list area outside the panel closes it and focus returns to the row', async () => {
        const user = userEvent.setup();
        render(
            <main>
                <UntriagedProvider refresh={refreshBadge}>
                    <InboxView />
                </UntriagedProvider>
            </main>,
        );
        const row = await screen.findByRole('button', { name: /Sensor shows offline/ });
        await user.click(row);
        await screen.findByRole('region', { name: 'Issue garge-app #212' });

        // A filter is a control and keeps the panel open.
        await user.click(screen.getByRole('switch', { name: 'Hide bots' }));
        expect(nav.query.get('issue')).toBe('11');

        await user.click(screen.getByRole('heading', { name: 'Inbox' }));
        expect(nav.query.get('issue')).toBeNull();
        expect(row).toHaveFocus();
    });

    describe('a note that fails to save keeps the panel open with its text', () => {
        const typeNote = async (user: ReturnType<typeof userEvent.setup>) => {
            vi.mocked(savePlan).mockRejectedValue(new Error('The server did not answer.'));
            nav.set('issue=11');
            render(
                <main>
                    <UntriagedProvider refresh={refreshBadge}>
                        <InboxView />
                    </UntriagedProvider>
                </main>,
            );
            const note = await screen.findByRole('textbox', { name: 'Private note' });
            await waitFor(() => expect(note).toBeEnabled());
            await user.type(note, 'Check the MQTT reconnect');
            return note;
        };
        const stillOpen = async (note: HTMLElement) => {
            expect(await screen.findByText('Could not save the note.')).toBeInTheDocument();
            expect(nav.query.get('issue')).toBe('11');
            expect(screen.getByRole('region', { name: 'Issue garge-app #212' })).toBeInTheDocument();
            expect(note).toHaveValue('Check the MQTT reconnect');
        };

        it('on a click outside', async () => {
            const user = userEvent.setup();
            const note = await typeNote(user);
            await user.click(screen.getByRole('heading', { name: 'Inbox' }));
            await stillOpen(note);
        });

        it('on Escape', async () => {
            const user = userEvent.setup();
            const note = await typeNote(user);
            await user.keyboard('{Escape}');
            await stillOpen(note);
        });

        it('on the close button', async () => {
            const user = userEvent.setup();
            const note = await typeNote(user);
            await user.click(screen.getByRole('button', { name: 'Close panel' }));
            await stillOpen(note);
        });

        it('on a click on another row', async () => {
            const user = userEvent.setup();
            const note = await typeNote(user);
            await user.click(screen.getByRole('button', { name: /Battery level jumps/ }));
            await stillOpen(note);
        });

        it('with Close without saving, and the note comes back on the next open', async () => {
            const user = userEvent.setup();
            await typeNote(user);
            await user.click(screen.getByRole('button', { name: 'Close panel' }));
            await screen.findByText('Could not save the note.');
            await user.click(screen.getByRole('button', { name: 'Close without saving' }));
            expect(nav.query.get('issue')).toBeNull();
            expect(screen.queryByRole('region', { name: /^Issue / })).toBeNull();

            await user.click(screen.getByRole('button', { name: /Sensor shows offline/ }));
            expect(await screen.findByRole('textbox', { name: 'Private note' })).toHaveValue('Check the MQTT reconnect');
        });

        it('the error and Close without saving stay in place while the note saves again', async () => {
            const user = userEvent.setup();
            const note = await typeNote(user);
            await user.click(screen.getByRole('button', { name: 'Close panel' }));
            await screen.findByText('Could not save the note.');
            vi.mocked(savePlan).mockReturnValue(new Promise(() => {}));
            note.focus();
            await user.tab();
            expect(savePlan).toHaveBeenCalledTimes(3);
            expect(screen.getByText('Could not save the note.')).toBeInTheDocument();
            expect(screen.getByRole('button', { name: 'Close without saving' })).toBeInTheDocument();
        });

        it('a save that ends after the owner changed a filter leaves the new filter alone', async () => {
            const user = userEvent.setup();
            await typeNote(user);
            let done: (p: Plan) => void = () => {};
            vi.mocked(savePlan).mockReturnValue(new Promise((resolve) => (done = resolve)));
            await user.click(screen.getByRole('button', { name: 'Close panel' }));
            await user.click(screen.getByRole('switch', { name: 'Hide bots' }));
            expect(nav.query.get('hideBots')).toBe('1');

            await act(async () => done({ columnId: 1, previousColumnId: null, priority: 'Normal', note: 'Check the MQTT reconnect', rank: 'a' }));
            expect(nav.query.get('hideBots')).toBe('1');
            expect(nav.query.get('issue')).toBe('11');
        });

        it('and closes once the save works', async () => {
            const user = userEvent.setup();
            await typeNote(user);
            vi.mocked(savePlan).mockResolvedValue({ columnId: 1, previousColumnId: null, priority: 'Normal', note: 'Check the MQTT reconnect', rank: 'a' });
            await user.click(screen.getByRole('button', { name: 'Close panel' }));
            await waitFor(() => expect(nav.query.get('issue')).toBeNull());
        });
    });

    it('escape moves focus to the heading when the issue has no row on this page', async () => {
        const user = userEvent.setup();
        vi.mocked(getIssue).mockResolvedValue(issue({ id: 99, number: 7 }));
        nav.set('issue=99');
        renderInbox();
        await screen.findByRole('region', { name: 'Issue garge-app #7' });
        await user.keyboard('{Escape}');
        expect(screen.getByRole('heading', { name: 'Inbox' })).toHaveFocus();
    });

    it('the sign-in link brings the owner back to the open issue', async () => {
        const user = userEvent.setup();
        vi.mocked(postComment).mockRejectedValue(coded('githubSignInNeeded'));
        nav.set('show=issues&issue=11');
        renderInbox();
        await user.type(await screen.findByRole('textbox', { name: 'Reply on GitHub' }), 'Hello');
        await user.click(screen.getByRole('button', { name: 'Comment' }));
        expect(await screen.findByRole('link', { name: 'Sign in' })).toHaveAttribute(
            'href',
            `/login?returnTo=${encodeURIComponent('/?show=issues&issue=11')}`,
        );
    });

    it('a new page starts with nothing selected', async () => {
        const user = userEvent.setup();
        vi.mocked(getInbox).mockResolvedValue(page(rows, { total: 120 }));
        renderInbox();
        await user.click(await screen.findByRole('checkbox', { name: 'Select garge-app #212' }));
        await user.click(screen.getByRole('button', { name: 'Next' }));
        await waitFor(() => expect(getInbox).toHaveBeenLastCalledWith(expect.objectContaining({ page: 2 })));
        expect(screen.getByRole('checkbox', { name: 'Select garge-app #212' })).not.toBeChecked();
        expect(screen.getByRole('button', { name: 'Mark triaged' })).toBeDisabled();
    });

    it('a triage that fails partway still reloads and then shows the error', async () => {
        const user = userEvent.setup();
        vi.mocked(triage).mockRejectedValue(new Error('Could not mark them triaged.'));
        renderInbox();
        await user.click(await screen.findByRole('checkbox', { name: 'Select garge-app #212' }));
        vi.mocked(getInbox).mockClear();
        await user.click(screen.getByRole('button', { name: 'Mark triaged' }));
        expect(await screen.findByRole('alert')).toHaveTextContent('Could not mark them triaged.');
        expect(getInbox).toHaveBeenCalledWith(expect.objectContaining({ page: 1 }));
        expect(refreshBadge).toHaveBeenCalled();
    });

    it('a poll keeps the selection', async () => {
        vi.useFakeTimers({ shouldAdvanceTime: true });
        try {
            const user = userEvent.setup({ advanceTimers: vi.advanceTimersByTime });
            renderInbox();
            const box = await screen.findByRole('checkbox', { name: 'Select garge-app #212' });
            await user.click(box);
            vi.mocked(getInbox).mockClear();
            await act(async () => {
                await vi.advanceTimersByTimeAsync(30_000);
            });
            expect(getInbox).toHaveBeenCalledTimes(1);
            expect(screen.getByRole('checkbox', { name: 'Select garge-app #212' })).toBeChecked();
        } finally {
            vi.useRealTimers();
        }
    });
});
