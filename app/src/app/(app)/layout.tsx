'use client';

import { signOut, useSession } from 'next-auth/react';
import { ProtectedGate, SessionExpiryGuard } from '@sjolystinnovation/app-kit/session/react';
import { UntriagedProvider } from '@/services/untriaged';
import { Sidebar } from '@/components/Sidebar';
import { useGitHubLogin } from '@/services/useGitHubLogin';
import { useUntriagedCount } from '@/services/useUntriagedCount';

function Shell({ children }: { children: React.ReactNode }) {
    const { data: session } = useSession();
    const { count, refresh } = useUntriagedCount(!session?.error);
    const login = useGitHubLogin(!session?.error);

    return (
        <div className="flex min-h-screen flex-wrap content-start bg-gray-50 text-gray-900">
            <Sidebar
                untriagedCount={count}
                login={login}
                monitorUrl={process.env.NEXT_PUBLIC_MONITOR_URL}
                onSignOut={() => void signOut({ callbackUrl: '/login' })}
            />
            <UntriagedProvider refresh={refresh}>
                <main className="min-w-0 flex-[999_1_560px] p-8">{children}</main>
            </UntriagedProvider>
        </div>
    );
}

export default function AppLayout({ children }: { children: React.ReactNode }) {
    return (
        <>
            <SessionExpiryGuard loginHref="/login" />
            <ProtectedGate loginHref="/login" fallback={<p className="p-8 text-sm text-gray-600">Loading...</p>}>
                <Shell>{children}</Shell>
            </ProtectedGate>
        </>
    );
}
