'use client';

import { signOut, useSession } from 'next-auth/react';
import { ProtectedGate, SessionExpiryGuard } from '@sjolystinnovation/app-kit/session/react';
import { UntriagedProvider } from '@/services/untriaged';
import { Sidebar } from '@/components/Sidebar';
import { useGitHubLogin } from '@/services/useGitHubLogin';
import { RunnerStatusProvider, useRunnerStatus } from '@/services/runnerStatus';
import { useUntriagedCount } from '@/services/useUntriagedCount';

function Shell({ children }: { children: React.ReactNode }) {
    const { data: session } = useSession();
    return (
        <RunnerStatusProvider enabled={!session?.error}>
            <ShellLayout enabled={!session?.error}>{children}</ShellLayout>
        </RunnerStatusProvider>
    );
}

function ShellLayout({ enabled, children }: { enabled: boolean; children: React.ReactNode }) {
    const { count, refresh } = useUntriagedCount(enabled);
    const { login, avatarUrl } = useGitHubLogin(enabled);
    const { status } = useRunnerStatus();

    return (
        <div className="flex min-h-dvh flex-col bg-gray-50 text-gray-900 min-[780px]:flex-row">
            <Sidebar
                untriagedCount={count}
                login={login}
                avatarUrl={avatarUrl || undefined}
                waitingRuleActions={status?.waitingForSignIn ?? 0}
                bulkRuns={status?.activeBulkRuns ?? []}
                monitorUrl={process.env.NEXT_PUBLIC_MONITOR_URL}
                onSignOut={() => void signOut({ callbackUrl: '/login' })}
            />
            <UntriagedProvider refresh={refresh}>
                <main className="min-w-0 flex-1 p-8">{children}</main>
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
