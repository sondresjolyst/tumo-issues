'use client';

import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { usePathname, useRouter, useSearchParams } from 'next/navigation';
import { Alert } from '@sjolystinnovation/app-kit/ui';
import { HeadingAside } from '@/components/HeadingAside';
import { parseRepoSort, repoSortQuery, type RepoSort } from '@/lib/repoSort';
import { useStaleOnError } from '@/lib/useStaleOnError';
import { useVisiblePolling } from '@/lib/useVisiblePolling';
import { getRepos, getStatus } from '@/services/repos';
import type { RepoList, SyncStatusDto } from '@/services/types';
import { RepoTable } from './RepoTable';
import { SyncStatus } from './SyncStatus';

const POLL_MS = 60_000;
const TICK_MS = 60_000;

function Total({ label, value, tone = '' }: { label: string; value: number; tone?: string }) {
    return (
        <div className="rounded-xl border border-gray-200 bg-white p-4">
            <div className="text-[13px] text-gray-600">{label}</div>
            <div className={`mt-1 text-[28px] font-bold ${tone}`}>{value}</div>
        </div>
    );
}

/** The repos with their counts. The table sort lives in the URL, so a reload keeps it. */
export function ReposView() {
    const params = useSearchParams();
    const router = useRouter();
    const pathname = usePathname();
    const paramsKey = params.toString();
    const sort = useMemo(() => parseRepoSort(new URLSearchParams(paramsKey)), [paramsKey]);
    const setSort = (next: RepoSort) => {
        const query = new URLSearchParams(paramsKey);
        query.delete('sort');
        query.delete('dir');
        for (const [k, v] of new URLSearchParams(repoSortQuery(next))) query.set(k, v);
        const qs = query.toString();
        router.replace(qs ? `${pathname}?${qs}` : pathname, { scroll: false });
    };
    const [data, setData] = useState<{
        list: RepoList;
        status: SyncStatusDto;
    } | null>(null);
    const { loadError: error, reconnecting, succeeded, failed } = useStaleOnError();
    const [now, setNow] = useState(() => Date.now());

    // Only the newest request may show its answer.
    const sequence = useRef(0);
    const load = useCallback(async () => {
        const mine = ++sequence.current;
        try {
            const [list, status] = await Promise.all([getRepos(), getStatus()]);
            if (mine !== sequence.current) return;
            setData({ list, status });
            succeeded();
            setNow(Date.now());
        } catch (err) {
            if (mine !== sequence.current) return;
            failed(err, err instanceof Error ? err.message : 'Could not load the repos.');
        }
    }, [succeeded, failed]);

    // Loads now and every 60 s while the tab is visible.
    const poll = useCallback(() => void load(), [load]);
    useVisiblePolling(poll, POLL_MS);

    // Relative times move on every minute without a fetch.
    useEffect(() => {
        const timer = setInterval(() => setNow(Date.now()), TICK_MS);
        return () => clearInterval(timer);
    }, []);

    const empty = data !== null && data.list.rows.length === 0;

    return (
        <div className="flex flex-col gap-5">
            <div className="flex flex-wrap items-baseline justify-between gap-3">
                <h1 className="text-[28px] font-bold">Repos</h1>
                <HeadingAside reconnecting={reconnecting}>{data && !empty && <SyncStatus status={data.status} now={now} />}</HeadingAside>
            </div>

            {error && (
                <Alert variant="error">
                    <div className="flex flex-wrap items-center gap-3">
                        <span>{error}</span>
                        <button
                            type="button"
                            onClick={() => void load()}
                            className="rounded-lg border border-red-700 px-3 py-1 text-sm font-medium text-red-800 hover:bg-red-50"
                        >
                            Try again
                        </button>
                    </div>
                </Alert>
            )}
            {!data && !error && <p className="text-sm text-gray-600">Loading...</p>}
            {empty && (
                <p className="rounded-xl border border-gray-200 bg-white px-4 py-6 text-sm text-gray-600">
                    The GitHub App is not installed on any repository.
                </p>
            )}
            {data && !empty && (
                <>
                    <div className="grid grid-cols-2 gap-4 md:grid-cols-4">
                        <Total label="Open issues" value={data.list.totals.open} />
                        <Total label="Untriaged" value={data.list.totals.untriaged} tone="text-blue-700" />
                        <Total label="Waiting on your reply" value={data.list.totals.waitingOnReply} tone="text-amber-700" />
                        <Total label="Repos" value={data.list.totals.repos} />
                    </div>
                    <RepoTable rows={data.list.rows} now={now} sort={sort} onSort={setSort} />
                </>
            )}
        </div>
    );
}
