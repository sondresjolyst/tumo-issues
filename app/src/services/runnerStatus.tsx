'use client';

import { createContext, useCallback, useContext, useMemo, useRef, useState } from 'react';
import { useVisiblePolling } from '@/lib/useVisiblePolling';
import { getRunnerStatus } from '@/services/runner';
import type { RunnerStatus } from '@/services/types';

const IDLE_MS = 15_000;
const ACTIVE_MS = 2_000;

interface RunnerStatusValue {
    status: RunnerStatus | null;
    refresh: () => void;
}

const RunnerStatusContext = createContext<RunnerStatusValue>({ status: null, refresh: () => {} });

/** Polls the runner every 15 s while the tab is visible, and every 2 s while a bulk run is active. */
export function RunnerStatusProvider({ enabled = true, children }: { enabled?: boolean; children: React.ReactNode }) {
    const [status, setStatus] = useState<RunnerStatus | null>(null);
    const latest = useRef(0);

    const refresh = useCallback(() => {
        if (!enabled) return;
        const call = ++latest.current;
        getRunnerStatus()
            .then((s) => call === latest.current && setStatus(s))
            .catch(() => {});
    }, [enabled]);

    const active = (status?.activeBulkRuns.length ?? 0) > 0;
    useVisiblePolling(refresh, active ? ACTIVE_MS : IDLE_MS);

    const value = useMemo(() => ({ status, refresh }), [status, refresh]);
    return <RunnerStatusContext.Provider value={value}>{children}</RunnerStatusContext.Provider>;
}

export function useRunnerStatus(): RunnerStatusValue {
    return useContext(RunnerStatusContext);
}
