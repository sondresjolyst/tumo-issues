import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { ReposView } from '@/components/repos/ReposView';
import { getRepos, getStatus } from '@/services/repos';
import type { RepoRow } from '@/services/types';
import { nav } from '../inbox/navigation';

vi.mock('next/navigation', async () => (await import('../inbox/navigation')).navigationMock());
vi.mock('@/services/repos', () => ({ getRepos: vi.fn(), getStatus: vi.fn() }));

const status = { lastWebhookAt: null, lastCatchUpAt: null };

const repo = (id: number, name: string, open: number): RepoRow => ({
    id,
    name,
    private: false,
    open,
    untriaged: 0,
    noReply: 0,
    oldestOpenNumber: null,
    oldestOpenDays: null,
    lastActivityAt: null,
});

describe('ReposView', () => {
    beforeEach(() => nav.set(''));

    it('keeps the sort in the URL and reads it back on load', async () => {
        vi.mocked(getRepos).mockResolvedValue({
            totals: { open: 10, untriaged: 0, waitingOnReply: 0, repos: 2 },
            rows: [repo(1, 'altinnendata', 2), repo(2, 'garge-app', 8)],
        });
        vi.mocked(getStatus).mockResolvedValue(status);
        nav.set('sort=open&dir=desc');
        render(<ReposView />);
        expect(await screen.findByRole('columnheader', { name: 'Open' })).toHaveAttribute('aria-sort', 'descending');
        expect(screen.getAllByRole('link').map((l) => l.textContent)).toEqual(['garge-app', 'altinnendata']);

        await userEvent.click(screen.getByRole('button', { name: 'Open' }));
        expect(nav.replace).toHaveBeenLastCalledWith('/?sort=open&dir=asc', {
            scroll: false,
        });
        expect(screen.getAllByRole('link').map((l) => l.textContent)).toEqual(['altinnendata', 'garge-app']);

        await userEvent.click(screen.getByRole('button', { name: 'Repo' }));
        expect(nav.replace).toHaveBeenLastCalledWith('/?sort=name&dir=asc', { scroll: false });
    });

    it('lists repos that need attention first when the URL has no sort', async () => {
        vi.mocked(getRepos).mockResolvedValue({
            totals: { open: 3, untriaged: 1, waitingOnReply: 0, repos: 2 },
            rows: [repo(1, 'altinnendata', 2), { ...repo(2, 'garge-app', 1), untriaged: 1 }],
        });
        vi.mocked(getStatus).mockResolvedValue(status);
        render(<ReposView />);
        expect(await screen.findByRole('link', { name: 'garge-app' })).toBeInTheDocument();
        expect(screen.getAllByRole('link').map((l) => l.textContent)).toEqual(['garge-app', 'altinnendata']);
        for (const header of screen.getAllByRole('columnheader')) expect(header).not.toHaveAttribute('aria-sort');
    });

    it('shows one line when no repo is installed', async () => {
        vi.mocked(getRepos).mockResolvedValue({
            totals: { open: 0, untriaged: 0, waitingOnReply: 0, repos: 0 },
            rows: [],
        });
        vi.mocked(getStatus).mockResolvedValue(status);
        render(<ReposView />);
        expect(await screen.findByText('The GitHub App is not installed on any repository.')).toBeInTheDocument();
        expect(screen.queryByRole('table')).not.toBeInTheDocument();
        expect(screen.queryByText('Open issues')).not.toBeInTheDocument();
    });

    it('shows the error and loads again on retry', async () => {
        vi.mocked(getRepos).mockRejectedValueOnce(new Error('Could not load the repos.'));
        vi.mocked(getStatus).mockResolvedValue(status);
        render(<ReposView />);
        expect(await screen.findByText('Could not load the repos.')).toBeInTheDocument();
        vi.mocked(getRepos).mockResolvedValue({
            totals: { open: 2, untriaged: 1, waitingOnReply: 0, repos: 1 },
            rows: [],
        });
        await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
        expect(await screen.findByText('The GitHub App is not installed on any repository.')).toBeInTheDocument();
    });
});
