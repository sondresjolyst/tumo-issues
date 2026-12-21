'use client';

import { useCallback, useEffect, useRef, useState } from 'react';
import { getUntriagedCount } from '@/services/api';

const POLL_MS = 60_000;

/** The inbox badge count. Polls once a minute while the tab is visible. */
export function useUntriagedCount(enabled: boolean): { count: number; refresh: () => void } {
    const [count, setCount] = useState(0);

    const loadRef = useRef<() => void>(() => {});
    const refresh = useCallback(() => loadRef.current(), []);

    useEffect(() => {
        if (!enabled) return;
        let timer: ReturnType<typeof setInterval> | undefined;
        let active = true;

        const load = () => {
            getUntriagedCount()
                .then((n) => active && setCount(n))
                .catch(() => {});
        };
        const start = () => {
            load();
            timer = setInterval(load, POLL_MS);
        };
        const stop = () => {
            clearInterval(timer);
            timer = undefined;
        };
        const onVisibility = () => {
            stop();
            if (document.visibilityState === 'visible') start();
        };

        loadRef.current = load;
        if (document.visibilityState === 'visible') start();
        document.addEventListener('visibilitychange', onVisibility);
        return () => {
            active = false;
            loadRef.current = () => {};
            stop();
            document.removeEventListener('visibilitychange', onVisibility);
        };
    }, [enabled]);

    return { count, refresh };
}
