import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { IssueListView } from '@/components/issues/IssueListView';
import { getColumns } from '@/services/board';
import { getBulkRun, listIssues, runBulk } from '@/services/issueList';
import { getLabels } from '@/services/labels';
import { getIssue } from '@/services/issues';
import { getRepos } from '@/services/repos';
import { useRunnerStatus } from '@/services/runnerStatus';
import type { BulkResult, BulkRun, IssueList, IssueRow } from '@/services/types';
import { nav } from '../inbox/navigation';
import { columns, issue, repos } from '../inbox/fixtures';

vi.mock('next/navigation', async () => (await import('../inbox/navigation')).navigationMock());
vi.mock('@/services/issueList', () => ({ listIssues: vi.fn(), runBulk: vi.fn(), getBulkRun: vi.fn() }));
vi.mock('@/services/runnerStatus', () => ({ useRunnerStatus: vi.fn() }));
vi.mock('@/services/board', () => ({ getColumns: vi.fn() }));
vi.mock('@/services/labels', () => ({ getLabels: vi.fn() }));
vi.mock('@/services/repos', () => ({ getRepos: vi.fn(), getRepoLabels: vi.fn().mockResolvedValue([]) }));
vi.mock('@/services/savedReplies', () => ({ getSavedReplies: vi.fn().mockResolvedValue([]) }));
vi.mock('@/services/issues', () => ({
    getIssue: vi.fn(),
    savePlan: vi.fn(),
    postComment: vi.fn(),
    setIssueState: vi.fn(),
    setIssueLabels: vi.fn(),
}));

const row = (id: number, over: Partial<IssueRow> = {}): IssueRow => ({
    id,
    repositoryId: 1,
    repoName: 'garge-app',
    number: 200 + id,
    title: `Issue ${id}`,
    state: 'Open',
    labels: [],
    authorLogin: 'kari-n',
    authorIsBot: false,
    columnId: 1,
    priority: 'Normal',
    untriaged: 0,
    updatedAt: new Date().toISOString(),
    ...over,
});

const list = (items: IssueRow[]): IssueList => ({ items, total: items.length, page: 1, pageSize: 50 });

const item = (issueId: number, outcome: BulkResult['outcome'], code: string | null = null): BulkResult => ({ issueId, outcome, code });

/** A run as the API answers it. `id` is null for a move or triage, which are final at once. */
const bulkRun = (id: number | null, results: BulkResult[], action = 'close'): BulkRun => ({
    id,
    action,
    total: results.length,
    finished: results.filter((r) => r.outcome !== 'Pending').length,
    results,
});

const ids = (from: number, to: number) => Array.from({ length: to - from + 1 }, (_, i) => from + i);

const refreshRunner = vi.fn();

describe('IssueListView', () => {
    beforeEach(() => {
        sessionStorage.clear();
        nav.set('');
        vi.mocked(listIssues).mockReset().mockResolvedValue(list([row(1), row(2), row(3)]));
        vi.mocked(runBulk).mockReset();
        vi.mocked(getBulkRun).mockReset();
        vi.mocked(useRunnerStatus).mockReturnValue({ status: null, refresh: refreshRunner });
        vi.mocked(getColumns).mockReset().mockResolvedValue(columns);
        vi.mocked(getLabels).mockReset().mockResolvedValue([]);
        vi.mocked(getRepos).mockReset().mockResolvedValue(repos);
    });

    afterEach(() => {
        vi.useRealTimers();
        refreshRunner.mockReset();
    });

    /** Fake timers that still move, so the 1 s progress poll can be stepped. */
    const timedUser = () => {
        vi.useFakeTimers({ shouldAdvanceTime: true });
        return userEvent.setup({ advanceTimers: vi.advanceTimersByTime });
    };
    const nextPoll = () =>
        act(async () => {
            await vi.advanceTimersByTimeAsync(1_000);
        });

    it('a click anywhere on a row switches the panel to that issue, and its checkbox only selects', async () => {
        const user = userEvent.setup();
        vi.mocked(getIssue).mockResolvedValue(issue());
        nav.set('issue=1');
        render(
            <main>
                <IssueListView />
            </main>,
        );
        await screen.findByRole('region', { name: /^Issue / });
        const second = screen.getByRole('button', { name: 'Issue 2' }).closest('tr')!;
        await user.click(within(second).getByText('garge-app #202'));
        expect(nav.query.get('issue')).toBe('2');

        // The checkbox cell only selects, also around the box, and a selection in a row opens nothing.
        await user.click(within(screen.getByRole('button', { name: 'Issue 3' }).closest('tr')!).getAllByRole('cell')[0]);
        expect(nav.query.get('issue')).toBe('2');
        const third = within(screen.getByRole('button', { name: 'Issue 3' }).closest('tr')!).getByText('garge-app #203');
        document.getSelection()!.selectAllChildren(third);
        fireEvent.click(third);
        expect(nav.query.get('issue')).toBe('2');
        document.getSelection()!.removeAllRanges();

        await user.click(within(second).getByRole('checkbox'));
        expect(within(second).getByRole('checkbox')).toBeChecked();
        expect(nav.query.get('issue')).toBe('2');
    });

    it('bulk close returns at once and shows live progress', async () => {
        vi.mocked(listIssues).mockResolvedValue(list(ids(1, 44).map((id) => row(id))));
        vi.mocked(runBulk).mockResolvedValue(bulkRun(9, ids(1, 44).map((id) => item(id, 'Pending'))));
        vi.mocked(getBulkRun)
            .mockResolvedValueOnce(bulkRun(9, ids(1, 44).map((id) => item(id, id <= 12 ? 'Done' : 'Pending'))))
            .mockResolvedValue(bulkRun(9, ids(1, 44).map((id) => item(id, 'Done'))));
        const user = timedUser();
        render(<IssueListView />);
        await screen.findByText('Issue 1');

        await user.click(screen.getByRole('checkbox', { name: 'Select all on this page' }));
        await user.click(screen.getByRole('button', { name: 'Close' }));

        expect(runBulk).toHaveBeenCalledWith(ids(1, 44), { kind: 'close' });
        expect(refreshRunner).toHaveBeenCalled();
        expect(await screen.findByTitle('Closing: 12 of 44')).toBeInTheDocument();
        await waitFor(() => expect(listIssues).toHaveBeenCalledTimes(2));
        expect(screen.queryByText(/Done for/)).toBeNull();

        await nextPoll();
        await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent('Done for 44 of 44 issues.'));
        await waitFor(() => expect(listIssues).toHaveBeenCalledTimes(3));
        expect(screen.queryByTitle(/Closing/)).toBeNull();

        await nextPoll();
        expect(getBulkRun).toHaveBeenCalledTimes(2);
    });

    it('results show as each issue finishes', async () => {
        vi.mocked(runBulk).mockResolvedValue(bulkRun(9, [item(1, 'Pending'), item(2, 'Pending'), item(3, 'Pending')]));
        vi.mocked(getBulkRun)
            .mockResolvedValueOnce(bulkRun(9, [item(1, 'Done'), item(2, 'Failed', 'githubForbidden'), item(3, 'Pending')]))
            .mockResolvedValue(bulkRun(9, [item(1, 'Done'), item(2, 'Failed', 'githubForbidden'), item(3, 'Done')]));
        const user = timedUser();
        render(<IssueListView />);
        await screen.findByText('Issue 1');

        await user.click(screen.getByRole('checkbox', { name: 'Select all on this page' }));
        await user.click(screen.getByRole('button', { name: 'Close' }));

        const midRun = await screen.findByRole('alert');
        expect(within(midRun).getByRole('listitem')).toHaveTextContent('garge-app #202: GitHub does not allow this for your account.');
        expect(midRun).not.toHaveTextContent('Done for');
        expect(screen.getByTitle('Closing: 2 of 3')).toBeInTheDocument();

        await nextPoll();
        await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent('Done for 2 of 3 issues.'));
        await waitFor(() => expect(listIssues).toHaveBeenCalledTimes(3));
        expect(screen.getByRole('checkbox', { name: 'Select garge-app #201' })).not.toBeChecked();
        expect(screen.getByRole('checkbox', { name: 'Select garge-app #202' })).toBeChecked();
        expect(screen.getByRole('checkbox', { name: 'Select garge-app #203' })).not.toBeChecked();
    });

    it('sign-in stop leaves the rest not attempted and selected', async () => {
        vi.mocked(runBulk).mockResolvedValue(bulkRun(9, [item(1, 'Pending'), item(2, 'Pending'), item(3, 'Pending')]));
        vi.mocked(getBulkRun).mockResolvedValue(
            bulkRun(9, [item(1, 'Done'), item(2, 'Failed', 'githubSignInNeeded'), item(3, 'NotAttempted', 'githubSignInNeeded')]),
        );
        const user = userEvent.setup();
        render(<IssueListView />);
        await screen.findByText('Issue 1');

        await user.click(screen.getByRole('checkbox', { name: 'Select all on this page' }));
        await user.click(screen.getByRole('button', { name: 'Close' }));

        await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent('Done for 1 of 3 issues.'));
        const listed = within(screen.getByRole('alert')).getAllByRole('listitem');
        expect(listed).toHaveLength(2);
        expect(listed[0]).toHaveTextContent('garge-app #202');
        expect(listed[1]).toHaveTextContent('garge-app #203: Not tried');
        await waitFor(() => expect(listIssues).toHaveBeenCalledTimes(2));
        expect(screen.getByRole('checkbox', { name: 'Select garge-app #201' })).not.toBeChecked();
        expect(screen.getByRole('checkbox', { name: 'Select garge-app #202' })).toBeChecked();
        expect(screen.getByRole('checkbox', { name: 'Select garge-app #203' })).toBeChecked();
        expect(screen.getByRole('button', { name: 'Close' })).toHaveAccessibleDescription('Sign in again to act on GitHub');
    });

    it('a run already finished on arrival is not polled', async () => {
        vi.mocked(runBulk).mockResolvedValue(bulkRun(9, [item(1, 'Unchanged'), item(2, 'Unchanged'), item(3, 'Unchanged')]));
        const user = userEvent.setup();
        render(<IssueListView />);
        await screen.findByText('Issue 1');

        await user.click(screen.getByRole('checkbox', { name: 'Select all on this page' }));
        await user.click(screen.getByRole('button', { name: 'Close' }));

        expect(await screen.findByRole('alert')).toHaveTextContent('Done for 3 of 3 issues.');
        await waitFor(() => expect(listIssues).toHaveBeenCalledTimes(2));
        expect(getBulkRun).not.toHaveBeenCalled();
    });

    it('a run that is gone ends with a message and frees the GitHub actions', async () => {
        vi.mocked(runBulk).mockResolvedValue(bulkRun(9, [item(1, 'Pending'), item(2, 'Pending'), item(3, 'Pending')]));
        vi.mocked(getBulkRun).mockResolvedValue(null);
        const user = userEvent.setup();
        render(<IssueListView />);
        await screen.findByText('Issue 1');

        await user.click(screen.getByRole('checkbox', { name: 'Select all on this page' }));
        await user.click(screen.getByRole('button', { name: 'Close' }));

        expect(await screen.findByText('The bulk action is gone, so its progress no longer shows here.')).toBeInTheDocument();
        expect(screen.queryByTitle(/Closing/)).toBeNull();
        expect(screen.getByRole('button', { name: 'Close' })).toBeEnabled();
        expect(refreshRunner).toHaveBeenCalledTimes(2);
    });

    it('a run left mid-way shows its final results on return', async () => {
        vi.mocked(runBulk).mockResolvedValue(bulkRun(9, [item(1, 'Pending'), item(2, 'Pending'), item(3, 'Pending')]));
        vi.mocked(getBulkRun).mockResolvedValue(bulkRun(9, [item(1, 'Done'), item(2, 'Pending'), item(3, 'Pending')]));
        const user = userEvent.setup();
        const first = render(<IssueListView />);
        await screen.findByText('Issue 1');
        await user.click(screen.getByRole('checkbox', { name: 'Select all on this page' }));
        await user.click(screen.getByRole('button', { name: 'Close' }));
        expect(await screen.findByTitle('Closing: 1 of 3')).toBeInTheDocument();

        // The owner goes to another page, and the run ends meanwhile.
        first.unmount();
        vi.mocked(getBulkRun).mockResolvedValue(bulkRun(9, [item(1, 'Done'), item(2, 'Failed', 'githubForbidden'), item(3, 'Done')]));
        render(<IssueListView />);

        await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent('Done for 2 of 3 issues.'));
        expect(within(screen.getByRole('alert')).getByRole('listitem')).toHaveTextContent(
            'garge-app #202: GitHub does not allow this for your account.',
        );
        expect(screen.queryByTitle(/Closing/)).toBeNull();
        expect(getBulkRun).toHaveBeenLastCalledWith(9);
    });

    it('a run still going on return shows its progress again', async () => {
        vi.mocked(runBulk).mockResolvedValue(bulkRun(9, [item(1, 'Pending'), item(2, 'Pending'), item(3, 'Pending')]));
        vi.mocked(getBulkRun).mockResolvedValue(bulkRun(9, [item(1, 'Done'), item(2, 'Pending'), item(3, 'Pending')]));
        const user = userEvent.setup();
        const first = render(<IssueListView />);
        await screen.findByText('Issue 1');
        await user.click(screen.getByRole('checkbox', { name: 'Select all on this page' }));
        await user.click(screen.getByRole('button', { name: 'Close' }));
        await screen.findByTitle('Closing: 1 of 3');

        first.unmount();
        vi.mocked(getBulkRun).mockResolvedValue(bulkRun(9, [item(1, 'Done'), item(2, 'Done'), item(3, 'Pending')]));
        render(<IssueListView />);

        expect(await screen.findByTitle('Closing: 2 of 3')).toBeInTheDocument();
        expect(screen.getByRole('button', { name: 'Close' })).toBeDisabled();
    });

    it('a kept run shows only on the filter it ran on', async () => {
        vi.mocked(runBulk).mockResolvedValue(bulkRun(9, [item(1, 'Pending'), item(2, 'Pending'), item(3, 'Pending')]));
        vi.mocked(getBulkRun).mockResolvedValue(bulkRun(9, [item(1, 'Done'), item(2, 'Pending'), item(3, 'Pending')]));
        const user = userEvent.setup();
        const first = render(<IssueListView />);
        await screen.findByText('Issue 1');
        await user.click(screen.getByRole('checkbox', { name: 'Select all on this page' }));
        await user.click(screen.getByRole('button', { name: 'Close' }));
        await screen.findByTitle('Closing: 1 of 3');
        first.unmount();

        // The run ends with issue 2 failed while the owner looks at a label that issue 2 also has.
        vi.mocked(getBulkRun).mockResolvedValue(bulkRun(9, [item(1, 'Done'), item(2, 'Failed', 'githubForbidden'), item(3, 'Done')]));
        vi.mocked(listIssues).mockResolvedValue(list([row(2), row(4)]));
        nav.set('labels=bug');
        const second = render(<IssueListView />);
        await screen.findByText('Issue 4');
        await waitFor(() => expect(getBulkRun).toHaveBeenLastCalledWith(9));
        await act(async () => {});

        expect(screen.queryByRole('alert')).toBeNull();
        expect(screen.getByRole('checkbox', { name: 'Select garge-app #202' })).not.toBeChecked();
        second.unmount();

        // Back on the filter it ran on, its results and missed issue show again.
        vi.mocked(listIssues).mockResolvedValue(list([row(1), row(2), row(3)]));
        nav.set('');
        render(<IssueListView />);
        await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent('Done for 2 of 3 issues.'));
        await waitFor(() => expect(screen.getByRole('checkbox', { name: 'Select garge-app #202' })).toBeChecked());
    });

    it('a run that ends on another filter selects its missed issues on the way back', async () => {
        vi.mocked(listIssues).mockImplementation(async (q) => (q.state === 'closed' ? list([row(2), row(4)]) : list([row(1), row(2), row(3)])));
        vi.mocked(runBulk).mockResolvedValue(bulkRun(9, [item(1, 'Pending'), item(2, 'Pending'), item(3, 'Pending')]));
        vi.mocked(getBulkRun).mockResolvedValue(bulkRun(9, [item(1, 'Done'), item(2, 'Pending'), item(3, 'Pending')]));
        const user = timedUser();
        render(<IssueListView />);
        await screen.findByText('Issue 1');
        await user.click(screen.getByRole('checkbox', { name: 'Select all on this page' }));
        await user.click(screen.getByRole('button', { name: 'Close' }));
        await screen.findByTitle('Closing: 1 of 3');

        // The run ends with issue 2 failed while the closed issues show.
        await user.selectOptions(screen.getByRole('combobox', { name: 'State' }), 'closed');
        await screen.findByText('Issue 4');
        vi.mocked(getBulkRun).mockResolvedValue(bulkRun(9, [item(1, 'Done'), item(2, 'Failed', 'githubForbidden'), item(3, 'Done')]));
        await nextPoll();
        await waitFor(() => expect(screen.queryByTitle(/Closing/)).toBeNull());
        expect(screen.queryByRole('alert')).toBeNull();
        expect(screen.getByRole('checkbox', { name: 'Select garge-app #202' })).not.toBeChecked();

        await user.selectOptions(screen.getByRole('combobox', { name: 'State' }), 'open');
        await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent('Done for 2 of 3 issues.'));
        await waitFor(() => expect(screen.getByRole('checkbox', { name: 'Select garge-app #202' })).toBeChecked());
        expect(screen.getByRole('checkbox', { name: 'Select garge-app #201' })).not.toBeChecked();
    });

    it('a dismissed run does not show again on return', async () => {
        vi.mocked(runBulk).mockResolvedValue(bulkRun(9, [item(1, 'Done'), item(2, 'Done'), item(3, 'Done')]));
        const user = userEvent.setup();
        const first = render(<IssueListView />);
        await screen.findByText('Issue 1');
        await user.click(screen.getByRole('checkbox', { name: 'Select all on this page' }));
        await user.click(screen.getByRole('button', { name: 'Close' }));
        await user.click(within(await screen.findByRole('alert')).getByRole('button', { name: 'Dismiss' }));

        first.unmount();
        render(<IssueListView />);
        await screen.findByText('Issue 1');

        expect(screen.queryByRole('alert')).toBeNull();
        expect(getBulkRun).not.toHaveBeenCalled();
    });

    it('a kept run that is gone is forgotten', async () => {
        vi.mocked(runBulk).mockResolvedValue(bulkRun(9, [item(1, 'Pending'), item(2, 'Pending'), item(3, 'Pending')]));
        vi.mocked(getBulkRun).mockResolvedValue(bulkRun(9, [item(1, 'Done'), item(2, 'Pending'), item(3, 'Pending')]));
        const user = userEvent.setup();
        const first = render(<IssueListView />);
        await screen.findByText('Issue 1');
        await user.click(screen.getByRole('checkbox', { name: 'Select all on this page' }));
        await user.click(screen.getByRole('button', { name: 'Close' }));
        await screen.findByTitle('Closing: 1 of 3');
        first.unmount();

        // The run was pruned before the owner came back.
        vi.mocked(getBulkRun).mockResolvedValue(null);
        const second = render(<IssueListView />);
        expect(await screen.findByText('The bulk action is gone, so its progress no longer shows here.')).toBeInTheDocument();
        second.unmount();
        vi.mocked(getBulkRun).mockClear();
        render(<IssueListView />);
        await screen.findByText('Issue 1');

        expect(getBulkRun).not.toHaveBeenCalled();
    });

    it('moves only the open issues unless the target is the Done column', async () => {
        vi.mocked(listIssues).mockResolvedValue(list([row(1), row(2, { state: 'Closed', columnId: 4 })]));
        vi.mocked(runBulk).mockResolvedValue(bulkRun(null, [item(1, 'Done')], 'move'));
        const user = userEvent.setup();
        render(<IssueListView />);
        await screen.findByText('Issue 1');

        await user.click(screen.getByRole('checkbox', { name: 'Select all on this page' }));
        await user.click(screen.getByRole('button', { name: 'Move to' }));
        await user.click(screen.getByRole('button', { name: 'Next' }));

        expect(runBulk).toHaveBeenCalledWith([1], { kind: 'move', columnId: 2 });
        const result = await screen.findByRole('alert');
        expect(result).toHaveTextContent('Done for 1 of 2 issues.');
        expect(within(result).getByRole('listitem')).toHaveTextContent('garge-app #202');
        expect(within(result).getByRole('listitem')).toHaveTextContent('Closed issues only move to Done.');
    });

    it('a run that empties the last page goes back to the new last page', async () => {
        let closed = false;
        const first = Array.from({ length: 50 }, (_, i) => row(i + 1));
        vi.mocked(listIssues).mockImplementation(async ({ page }) =>
            page === 1
                ? { items: first, total: closed ? 50 : 51, page: 1, pageSize: 50 }
                : { items: closed ? [] : [row(51)], total: closed ? 50 : 51, page, pageSize: 50 },
        );
        vi.mocked(runBulk).mockImplementation(async () => {
            closed = true;
            return bulkRun(7, [item(51, 'Done')]);
        });
        const user = userEvent.setup();
        render(<IssueListView />);
        await screen.findByText('Issue 1');
        await user.click(screen.getByRole('button', { name: 'Next' }));
        await screen.findByText('Issue 51');

        await user.click(screen.getByRole('checkbox', { name: 'Select all on this page' }));
        await user.click(screen.getByRole('button', { name: 'Close' }));

        await screen.findByText('Issue 1');
        expect(vi.mocked(listIssues).mock.lastCall?.[0].page).toBe(1);
        expect(screen.queryByText('No issues match.')).toBeNull();
        expect(screen.queryByRole('navigation', { name: 'Pages' })).toBeNull();
    });

    it('the heading names the repo, label or search', async () => {
        render(<IssueListView />);
        expect(await screen.findByRole('heading', { level: 1 })).toHaveTextContent('Issues');

        act(() => nav.set('repos=2'));
        await waitFor(() => expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent('garge-api'));

        act(() => nav.set('labels=needs%2520info'));
        expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent('Label: needs info');

        act(() => nav.set('q=offline'));
        expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent('Search: offline');

        act(() => nav.set('repos=2&labels=bug'));
        expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent('Issues');
    });
});
