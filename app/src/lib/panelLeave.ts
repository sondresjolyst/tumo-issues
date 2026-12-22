import { useCallback, useEffect, useRef } from 'react';

/** Saves what the owner typed in the panel. True once nothing is left unsaved, false when a save failed. */
export type PanelLeave = () => boolean | Promise<boolean>;

/**
 * Guards every way out of the issue panel. The panel puts its save in `leaveRef`, and `afterLeave` runs a close or a
 * switch only once that save works. A failed save leaves the panel open on its issue with the text and the error.
 * `urlKey` is the page's query string. When it changes or the page goes away during a save, the close or switch is
 * dropped, so it never undoes a filter or a page the owner moved to in the meantime.
 */
export function usePanelLeave(urlKey: string) {
    const leaveRef = useRef<PanelLeave | null>(null);
    const current = useRef<string | null>(urlKey);
    useEffect(() => {
        current.current = urlKey;
        return () => {
            current.current = null;
        };
    }, [urlKey]);
    const afterLeave = useCallback((then: () => void) => {
        const left = leaveRef.current?.() ?? true;
        if (left === true) {
            then();
            return;
        }
        if (left === false) return;
        const at = current.current;
        void left.then((ok) => {
            if (ok && at !== null && current.current === at) then();
        });
    }, []);
    return { leaveRef, afterLeave };
}
