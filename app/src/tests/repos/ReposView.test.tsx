import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { ReposView } from '@/components/repos/ReposView';
import { getRepos, getStatus } from '@/services/repos';

vi.mock('@/services/repos', () => ({ getRepos: vi.fn(), getStatus: vi.fn() }));

const status = { lastWebhookAt: null, lastCatchUpAt: null };

describe('ReposView', () => {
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
