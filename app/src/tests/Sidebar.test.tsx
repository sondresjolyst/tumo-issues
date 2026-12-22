import { fireEvent, render, screen, within } from '@testing-library/react';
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

    it('links the main pages', () => {
        render(<Sidebar {...base} />);
        expect(screen.getByRole('link', { name: /Inbox/ })).toHaveAttribute('href', '/');
        expect(screen.getByRole('link', { name: 'Board' })).toHaveAttribute('href', '/board');
        expect(screen.getByRole('link', { name: 'Repos' })).toHaveAttribute('href', '/repos');
        expect(screen.getByRole('link', { name: 'Labels' })).toHaveAttribute('href', '/labels');
        expect(screen.getByRole('link', { name: 'Settings' })).toHaveAttribute('href', '/settings');
    });

    it('sidebar links rules and shows the waiting count', () => {
        const { rerender } = render(<Sidebar {...base} />);
        const link = screen.getByRole('link', { name: 'Rules' });
        expect(link).toHaveAttribute('href', '/rules');
        expect(screen.queryByText(/rule actions waiting/)).toBeNull();
        rerender(<Sidebar {...base} waitingRuleActions={3} />);
        expect(screen.getByRole('link', { name: /Rules/ })).toHaveAttribute('href', '/rules');
        expect(screen.getByText('3 rule actions waiting')).toBeInTheDocument();
    });

    it('sidebar shows bulk progress', () => {
        const runs = [
            { id: 1, action: 'addLabel', label: 'customer', total: 44, finished: 12 },
            { id: 2, action: 'removeLabel', label: 'bug', total: 9, finished: 3 },
            { id: 3, action: 'close', label: null, total: 44, finished: 12 },
        ];
        render(<Sidebar {...base} bulkRuns={runs} />);
        expect(screen.getByText('Adding label customer: 12 of 44')).toBeInTheDocument();
        expect(screen.getByText('Removing label bug: 3 of 9')).toBeInTheDocument();
        expect(screen.getByText('Closing: 12 of 44')).toBeInTheDocument();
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

    it('shows the GitHub avatar in place of the initials', () => {
        const { container } = render(<Sidebar {...base} avatarUrl="https://avatars.githubusercontent.com/u/1001?s=64" />);
        const avatar = container.querySelector('img');
        expect(avatar).toHaveAttribute('src', 'https://avatars.githubusercontent.com/u/1001?s=64');
        expect(avatar).toHaveAttribute('width', '32');
        expect(avatar).toHaveAttribute('height', '32');
        expect(screen.queryByText('SO')).toBeNull();
    });

    it('falls back to the initials when the avatar fails to load', () => {
        const { container } = render(<Sidebar {...base} avatarUrl="https://avatars.githubusercontent.com/u/1001?s=64" />);
        fireEvent.error(container.querySelector('img')!);
        expect(container.querySelector('img')).toBeNull();
        expect(screen.getByText('SO')).toBeInTheDocument();
    });

    it('shows the initials when there is no avatar', () => {
        const { container } = render(<Sidebar {...base} />);
        expect(container.querySelector('img')).toBeNull();
        expect(screen.getByText('SO')).toBeInTheDocument();
    });
});
