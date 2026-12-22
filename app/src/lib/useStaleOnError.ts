import { useCallback, useRef, useState } from 'react';
import { isUnreachable } from './request';

export interface StaleOnError {
    /** The error of a load that had nothing to keep, or that the API refused. */
    loadError: string | null;
    /** The page shows its last data while the server is out of reach. */
    reconnecting: boolean;
    /** Call after a load that showed its answer. */
    succeeded: () => void;
    /** Call after a failed load, with the text to show when the page has nothing to keep. */
    failed: (err: unknown, message: string) => void;
}

/**
 * The state of a page's polled load. Once a load has worked, a failure to reach the server keeps the data on screen and
 * only sets `reconnecting`. A first load that fails, and any other failure, shows its error.
 */
export function useStaleOnError(): StaleOnError {
    const loaded = useRef(false);
    const [loadError, setLoadError] = useState<string | null>(null);
    const [reconnecting, setReconnecting] = useState(false);

    const succeeded = useCallback(() => {
        loaded.current = true;
        setLoadError(null);
        setReconnecting(false);
    }, []);

    const failed = useCallback((err: unknown, message: string) => {
        if (loaded.current && isUnreachable(err)) {
            setReconnecting(true);
            return;
        }
        setReconnecting(false);
        setLoadError(message);
    }, []);

    return { loadError, reconnecting, succeeded, failed };
}
