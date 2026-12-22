import { useCallback, useEffect, useRef } from 'react';
import { getBulkRun } from '@/services/issueList';
import type { BulkRun } from '@/services/types';
import { useVisiblePolling } from './useVisiblePolling';

const POLL_MS = 1_000;

/** Failed polls in a row before the run is given up. */
export const MAX_FAILED_POLLS = 5;

export interface BulkRunFollowHandlers {
    /** The run's finished count changed. The last call has no issue pending, and no call comes after it. */
    onProgress: (run: BulkRun) => void;
    /** The run is gone (`null`), or its progress failed to load several times in a row. No call comes after it. */
    onLost: (error: Error | null) => void;
}

interface FollowState {
    runId: number;
    finished: number | null;
    failures: number;
    loading: boolean;
    over: boolean;
}

/** Polls a bulk run every second while the tab is visible, until no issue is pending or the run is lost. */
export function useBulkRunFollow(runId: number | null, handlers: BulkRunFollowHandlers): void {
    const latest = useRef(handlers);
    useEffect(() => {
        latest.current = handlers;
    });

    // Kept per run, so a new run starts with no count and no failures.
    const state = useRef<FollowState | null>(null);

    const tick = useCallback(async () => {
        if (runId === null) return;
        if (state.current?.runId !== runId) state.current = { runId, finished: null, failures: 0, loading: false, over: false };
        const s = state.current;
        if (s.loading || s.over) return;
        s.loading = true;
        try {
            const run = await getBulkRun(runId);
            s.failures = 0;
            if (run === null) {
                s.over = true;
                latest.current.onLost(null);
                return;
            }
            if (run.finished === s.finished) return;
            s.finished = run.finished;
            if (run.finished >= run.total) s.over = true;
            latest.current.onProgress(run);
        } catch (err) {
            s.failures++;
            if (s.failures >= MAX_FAILED_POLLS) {
                s.over = true;
                latest.current.onLost(err instanceof Error ? err : new Error('Could not load the progress.'));
            }
        } finally {
            s.loading = false;
        }
    }, [runId]);

    const poll = useCallback(() => void tick(), [tick]);
    useVisiblePolling(poll, POLL_MS, runId !== null);
}
