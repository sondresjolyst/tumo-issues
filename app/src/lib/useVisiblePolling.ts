import { useEffect } from 'react';

/**
 * Runs `tick` now and every `intervalMs` while the tab is visible, and once more when it comes back into view. Nothing
 * runs while `enabled` is false.
 */
export function useVisiblePolling(tick: () => void, intervalMs: number, enabled = true): void {
    useEffect(() => {
        if (!enabled) return;
        let timer: ReturnType<typeof setInterval> | undefined;
        const start = () => {
            tick();
            timer = setInterval(tick, intervalMs);
        };
        const stop = () => {
            clearInterval(timer);
            timer = undefined;
        };
        const onVisibility = () => {
            stop();
            if (document.visibilityState === 'visible') start();
        };
        if (document.visibilityState === 'visible') start();
        document.addEventListener('visibilitychange', onVisibility);
        return () => {
            stop();
            document.removeEventListener('visibilitychange', onVisibility);
        };
    }, [tick, intervalMs, enabled]);
}
