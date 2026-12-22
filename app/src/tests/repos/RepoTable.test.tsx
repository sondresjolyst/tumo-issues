import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { RepoTable } from '@/components/repos/RepoTable';
import { SyncStatus } from '@/components/repos/SyncStatus';
import { DEFAULT_REPO_SORT } from '@/lib/repoSort';
import type { RepoRow } from '@/services/types';

const NOW = Date.parse('2026-12-21T12:00:00Z');
const ago = (ms: number) => new Date(NOW - ms).toISOString();
const HOUR = 3_600_000;
const DAY = 24 * HOUR;

const row = (over: Partial<RepoRow> = {}): RepoRow => ({
    id: 4,
    name: 'garge-app',
    private: false,
    open: 6,
    untriaged: 1,
    noReply: 2,
    oldestOpenNumber: 148,
    oldestOpenDays: 41,
    lastActivityAt: ago(14 * 60_000),
    ...over,
});

describe('SyncStatus', () => {
    it('status warns when webhooks have been quiet for a day', () => {
        render(
            <SyncStatus
                status={{
                    lastWebhookAt: ago(3 * DAY + HOUR),
                    lastCatchUpAt: ago(12 * 60_000),
                }}
                now={NOW}
            />,
        );
        expect(screen.getByText(/No webhook for 3 days/)).toBeInTheDocument();
        expect(screen.getByText(/last catch-up sync 12 min ago/)).toBeInTheDocument();
        expect(screen.queryByText(/Webhooks live/)).not.toBeInTheDocument();
    });

    it('says webhooks are live under a day old', () => {
        render(<SyncStatus status={{ lastWebhookAt: ago(23 * HOUR), lastCatchUpAt: null }} now={NOW} />);
        expect(screen.getByText(/Webhooks live/)).toBeInTheDocument();
        expect(screen.getByText(/No catch-up sync yet/)).toBeInTheDocument();
    });

    it('rounds a day boundary up to one day and handles no webhook ever', () => {
        const { rerender } = render(<SyncStatus status={{ lastWebhookAt: ago(24 * HOUR), lastCatchUpAt: null }} now={NOW} />);
        expect(screen.getByText(/No webhook for 1 day\b/)).toBeInTheDocument();
        rerender(<SyncStatus status={{ lastWebhookAt: null, lastCatchUpAt: null }} now={NOW} />);
        expect(screen.getByText(/No webhook yet/)).toBeInTheDocument();
    });
});

describe('RepoTable', () => {
    it('repo name links to the issue list for that repo', () => {
        render(<RepoTable rows={[row()]} now={NOW} sort={DEFAULT_REPO_SORT} onSort={() => {}} />);
        expect(screen.getByRole('link', { name: 'garge-app' })).toHaveAttribute('href', '/issues?repos=4');
    });

    it('shows the oldest open issue and the last activity', () => {
        render(
            <RepoTable
                rows={[
                    row(),
                    row({
                        id: 5,
                        name: 'empty',
                        open: 0,
                        oldestOpenNumber: null,
                        oldestOpenDays: null,
                        lastActivityAt: null,
                    }),
                ]}
                now={NOW}
                sort={DEFAULT_REPO_SORT}
                onSort={() => {}}
            />,
        );
        const first = screen.getByRole('row', { name: /garge-app/ });
        expect(within(first).getByText('#148 · 41 days')).toBeInTheDocument();
        expect(within(first).getByText('14 min ago')).toBeInTheDocument();
        const empty = screen.getByRole('row', { name: /empty/ });
        expect(within(empty).getAllByText('None')).toHaveLength(2);
    });

    it('marks only the sorted column with aria-sort', () => {
        const { rerender } = render(<RepoTable rows={[row()]} now={NOW} sort={{ key: 'name', dir: 'asc' }} onSort={() => {}} />);
        expect(screen.getByRole('columnheader', { name: 'Repo' })).toHaveAttribute('aria-sort', 'ascending');
        expect(screen.getByRole('columnheader', { name: 'Open' })).not.toHaveAttribute('aria-sort');
        rerender(<RepoTable rows={[row()]} now={NOW} sort={{ key: 'open', dir: 'desc' }} onSort={() => {}} />);
        expect(screen.getByRole('columnheader', { name: 'Open' })).toHaveAttribute('aria-sort', 'descending');
        expect(screen.getByRole('columnheader', { name: 'Repo' })).not.toHaveAttribute('aria-sort');
    });

    it('a header click sorts by that column and a second click turns the direction', async () => {
        const onSort = vi.fn();
        const { rerender } = render(<RepoTable rows={[row()]} now={NOW} sort={DEFAULT_REPO_SORT} onSort={onSort} />);
        await userEvent.click(screen.getByRole('button', { name: 'Open' }));
        expect(onSort).toHaveBeenLastCalledWith({ key: 'open', dir: 'desc' });
        await userEvent.click(screen.getByRole('button', { name: 'Repo' }));
        expect(onSort).toHaveBeenLastCalledWith({ key: 'name', dir: 'asc' });
        rerender(<RepoTable rows={[row()]} now={NOW} sort={{ key: 'name', dir: 'asc' }} onSort={onSort} />);
        await userEvent.click(screen.getByRole('button', { name: 'Repo' }));
        expect(onSort).toHaveBeenLastCalledWith({ key: 'name', dir: 'desc' });
        rerender(<RepoTable rows={[row()]} now={NOW} sort={{ key: 'open', dir: 'desc' }} onSort={onSort} />);
        await userEvent.click(screen.getByRole('button', { name: 'Open' }));
        expect(onSort).toHaveBeenLastCalledWith({ key: 'open', dir: 'asc' });
    });

    it('shows the rows in the given sort', () => {
        render(
            <RepoTable
                rows={[row(), row({ id: 5, name: 'altinnendata', open: 9 })]}
                now={NOW}
                sort={{ key: 'open', dir: 'desc' }}
                onSort={() => {}}
            />,
        );
        expect(screen.getAllByRole('link').map((l) => l.textContent)).toEqual(['altinnendata', 'garge-app']);
    });
});
