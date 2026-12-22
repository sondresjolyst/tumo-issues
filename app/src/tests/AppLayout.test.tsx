import { render, screen } from '@testing-library/react';
import AppLayout from '@/app/(app)/layout';

vi.mock('next/navigation', () => ({ usePathname: () => '/', useRouter: () => ({ push: vi.fn() }) }));
vi.mock('next-auth/react', () => ({
    useSession: () => ({ data: { user: { name: 'owner@example.com' } }, status: 'authenticated' }),
    signOut: vi.fn(),
}));
vi.mock('@sjolystinnovation/app-kit/session/react', () => ({
    ProtectedGate: ({ children }: { children: React.ReactNode }) => <>{children}</>,
    SessionExpiryGuard: () => null,
}));
vi.mock('@/services/api', () => ({ getUntriagedCount: vi.fn().mockResolvedValue(0) }));
vi.mock('@/services/me', () => ({ getMe: vi.fn().mockResolvedValue({ login: 'owner', avatarUrl: 'https://avatars.githubusercontent.com/u/1001?s=64' }) }));

describe('AppLayout', () => {
    it('shows the GitHub login in the sidebar, not the email the session carries', async () => {
        render(
            <AppLayout>
                <p>Page</p>
            </AppLayout>,
        );
        const sidebar = screen.getByRole('navigation', { name: 'Main' });
        expect(await screen.findByText('owner')).toBeInTheDocument();
        expect(sidebar).not.toHaveTextContent('owner@example.com');
    });

    it('shows the GitHub avatar from the account in the sidebar', async () => {
        render(
            <AppLayout>
                <p>Page</p>
            </AppLayout>,
        );
        const sidebar = screen.getByRole('navigation', { name: 'Main' });
        await screen.findByText('owner');
        expect(sidebar.querySelector('img')).toHaveAttribute('src', 'https://avatars.githubusercontent.com/u/1001?s=64');
    });
});
