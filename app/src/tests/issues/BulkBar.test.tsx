import { render, screen } from '@testing-library/react';
import { BulkBar, type BulkBarProps } from '@/components/issues/BulkBar';
import { columns } from '../inbox/fixtures';

const base: BulkBarProps = {
    selected: 0,
    running: false,
    progress: null,
    addLabels: ['bug'],
    addLabelsLoading: false,
    removeLabels: ['bug'],
    columns,
    githubSignInNeeded: false,
    signInHref: '/login?returnTo=%2Fissues',
    onRun: () => {},
};

const ACTIONS = ['Add label', 'Remove label', 'Close', 'Move to', 'Mark triaged'];
const GITHUB_ACTIONS = ['Add label', 'Remove label', 'Close'];

describe('BulkBar', () => {
    it('bulk actions are disabled with a reason until issues are selected', () => {
        const { rerender } = render(<BulkBar {...base} />);
        for (const name of ACTIONS) {
            const button = screen.getByRole('button', { name });
            expect(button).toBeDisabled();
            expect(button).toHaveAccessibleDescription('Select issues to act on them');
        }

        rerender(<BulkBar {...base} selected={2} />);
        for (const name of ACTIONS) expect(screen.getByRole('button', { name })).toBeEnabled();
    });

    it('keeps the GitHub actions disabled once GitHub needs a new sign-in', () => {
        render(<BulkBar {...base} selected={2} githubSignInNeeded />);
        for (const name of GITHUB_ACTIONS) {
            const button = screen.getByRole('button', { name });
            expect(button).toBeDisabled();
            expect(button).toHaveAccessibleDescription('Sign in again to act on GitHub');
        }
        expect(screen.getByRole('button', { name: 'Move to' })).toBeEnabled();
        expect(screen.getByRole('button', { name: 'Mark triaged' })).toBeEnabled();
        expect(screen.getByRole('link', { name: 'Sign in' })).toHaveAttribute('href', base.signInHref);
    });

    it('keeps the GitHub actions disabled while a bulk action runs', () => {
        render(<BulkBar {...base} selected={2} progress="Closing: 12 of 44" />);
        expect(screen.getByText(/Closing: 12 of 44/)).toBeInTheDocument();
        for (const name of GITHUB_ACTIONS) {
            const button = screen.getByRole('button', { name });
            expect(button).toBeDisabled();
            expect(button).toHaveAccessibleDescription('A bulk action is running');
        }
        expect(screen.getByRole('button', { name: 'Move to' })).toBeEnabled();
        expect(screen.getByRole('button', { name: 'Mark triaged' })).toBeEnabled();
    });
});
