import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Sidebar } from '@/components/Sidebar';

let pathname = '/';
const push = vi.fn();
vi.mock('next/navigation', () => ({ usePathname: () => pathname, useRouter: () => ({ push }) }));

const base = { untriagedCount: 7, login: 'sondresjolyst', onSignOut: () => {} };

describe('Sidebar', () => {
    beforeEach(() => {
        pathname = '/';
    });

    it('disables future pages with a reason', () => {
        render(<Sidebar {...base} />);
        const item = screen.getByText('Rules').closest('[aria-disabled]');
        expect(item).not.toBeNull();
        expect(item).toHaveAttribute('aria-disabled', 'true');
        expect(item).not.toHaveAttribute('href');
        expect(item).toHaveAttribute('tabindex', '0');
        expect(item).toHaveAccessibleDescription('Coming soon');
        expect(screen.getByRole('link', { name: /Inbox/ })).toHaveAttribute('href', '/');
        expect(screen.getByRole('link', { name: 'Board' })).toHaveAttribute('href', '/board');
        expect(screen.getByRole('link', { name: 'Repos' })).toHaveAttribute('href', '/repos');
        expect(screen.getByRole('link', { name: 'Labels' })).toHaveAttribute('href', '/labels');
        expect(screen.getByRole('link', { name: 'Settings' })).toHaveAttribute('href', '/settings');
    });

    it('search goes to the issue list with the text', async () => {
        push.mockClear();
        const user = userEvent.setup();
        render(<Sidebar {...base} />);
        const search = screen.getByRole('search', { name: 'Search issues' });
        await user.type(within(search).getByRole('searchbox'), 'needs info & more{Enter}');
        expect(push).toHaveBeenCalledWith('/issues?q=needs+info+%26+more');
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
