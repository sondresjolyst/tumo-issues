import { render, screen } from '@testing-library/react';
import { Sidebar } from '@/components/Sidebar';

let pathname = '/';
vi.mock('next/navigation', () => ({ usePathname: () => pathname }));

const base = { untriagedCount: 7, login: 'sondresjolyst', onSignOut: () => {} };

describe('Sidebar', () => {
    beforeEach(() => {
        pathname = '/';
    });

    it('disables future pages with a reason', () => {
        render(<Sidebar {...base} />);
        for (const name of ['Labels', 'Rules', 'Settings']) {
            const item = screen.getByText(name).closest('[aria-disabled]');
            expect(item).not.toBeNull();
            expect(item).toHaveAttribute('aria-disabled', 'true');
            expect(item).not.toHaveAttribute('href');
            expect(item).toHaveAttribute('tabindex', '0');
            expect(item).toHaveAccessibleDescription('Coming soon');
        }
        expect(screen.getByRole('link', { name: /Inbox/ })).toHaveAttribute('href', '/');
        expect(screen.getByRole('link', { name: 'Board' })).toHaveAttribute('href', '/board');
        expect(screen.getByRole('link', { name: 'Repos' })).toHaveAttribute('href', '/repos');
    });

    it('shows the monitor link only when configured', () => {
        const { rerender } = render(<Sidebar {...base} />);
        expect(screen.queryByText('Tumogroup monitor')).toBeNull();
        rerender(<Sidebar {...base} monitorUrl="https://monitor.example.com" />);
        expect(screen.getByRole('link', { name: /Tumogroup monitor/ })).toHaveAttribute('href', 'https://monitor.example.com');
    });

    it('marks the current page', () => {
        pathname = '/repos';
        render(<Sidebar {...base} />);
        expect(screen.getByRole('link', { name: 'Repos' })).toHaveAttribute('aria-current', 'page');
        expect(screen.getByRole('link', { name: /Inbox/ })).not.toHaveAttribute('aria-current');
    });

    it('shows the untriaged count and hides it at zero', () => {
        const { rerender } = render(<Sidebar {...base} />);
        expect(screen.getByRole('link', { name: /Inbox/ })).toHaveTextContent('7');
        rerender(<Sidebar {...base} untriagedCount={0} />);
        expect(screen.getByRole('link', { name: /Inbox/ })).not.toHaveTextContent('0');
    });
});
