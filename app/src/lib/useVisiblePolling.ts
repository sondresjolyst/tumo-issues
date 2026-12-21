import { useEffect } from 'react';

/** Runs `tick` now and every `intervalMs` while the tab is visible, and once more when it comes back into view. */
export function useVisiblePolling(tick: () => void, intervalMs: number): void {
    useEffect(() => {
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
    }, [tick, intervalMs]);
}
