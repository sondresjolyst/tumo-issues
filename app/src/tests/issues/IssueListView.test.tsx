import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { IssueListView } from '@/components/issues/IssueListView';
import { getColumns } from '@/services/board';
import { listIssues, runBulk } from '@/services/issueList';
import { getLabels } from '@/services/labels';
import { getRepos } from '@/services/repos';
import type { IssueList, IssueRow } from '@/services/types';
import { nav } from '../inbox/navigation';
import { columns, repos } from '../inbox/fixtures';

vi.mock('next/navigation', async () => (await import('../inbox/navigation')).navigationMock());
vi.mock('@/services/issueList', () => ({ listIssues: vi.fn(), runBulk: vi.fn() }));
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

describe('IssueListView', () => {
    beforeEach(() => {
        nav.set('');
        vi.mocked(listIssues).mockReset().mockResolvedValue(list([row(1), row(2), row(3)]));
        vi.mocked(runBulk).mockReset();
        vi.mocked(getColumns).mockReset().mockResolvedValue(columns);
        vi.mocked(getLabels).mockReset().mockResolvedValue([]);
        vi.mocked(getRepos).mockReset().mockResolvedValue(repos);
    });

    it('partial failure lists each failed issue and keeps it selected', async () => {
        vi.mocked(runBulk).mockResolvedValue([
            { issueId: 1, outcome: 'Done', code: null },
            { issueId: 2, outcome: 'Failed', code: 'githubForbidden' },
            { issueId: 3, outcome: 'NotAttempted', code: 'githubUnavailable' },
        ]);
        const user = userEvent.setup();
        render(<IssueListView />);
        await screen.findByText('Issue 1');

        await user.click(screen.getByRole('checkbox', { name: 'Select all on this page' }));
        await user.click(screen.getByRole('button', { name: 'Close' }));

        expect(runBulk).toHaveBeenCalledWith([1, 2, 3], { kind: 'close' });
        const result = await screen.findByRole('alert');
        expect(result).toHaveTextContent('Done for 1 of 3 issues.');
        const listed = within(result).getAllByRole('listitem');
        expect(listed).toHaveLength(2);
        expect(listed[0]).toHaveTextContent('garge-app #202');
        expect(listed[0]).toHaveTextContent('GitHub does not allow this for your account.');
        expect(listed[1]).toHaveTextContent('garge-app #203');
        expect(listed[1]).toHaveTextContent('Not tried');

        await waitFor(() => expect(listIssues).toHaveBeenCalledTimes(2));
        expect(screen.getByRole('checkbox', { name: 'Select garge-app #201' })).not.toBeChecked();
        expect(screen.getByRole('checkbox', { name: 'Select garge-app #202' })).toBeChecked();
        expect(screen.getByRole('checkbox', { name: 'Select garge-app #203' })).toBeChecked();
    });

    it('moves only the open issues unless the target is the Done column', async () => {
        vi.mocked(listIssues).mockResolvedValue(list([row(1), row(2, { state: 'Closed', columnId: 4 })]));
        vi.mocked(runBulk).mockResolvedValue([{ issueId: 1, outcome: 'Done', code: null }]);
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
            return [{ issueId: 51, outcome: 'Done', code: null }];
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
