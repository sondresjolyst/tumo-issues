import { useCallback, useRef } from 'react';

/** Saves what the owner typed in the panel. True once nothing is left unsaved, false when a save failed. */
export type PanelLeave = () => boolean | Promise<boolean>;

/**
 * Guards every way out of the issue panel. The panel puts its save in `leaveRef`, and `afterLeave` runs a close or a
 * switch only once that save works. A failed save leaves the panel open on its issue with the text and the error.
 */
export function usePanelLeave() {
    const leaveRef = useRef<PanelLeave | null>(null);
    const afterLeave = useCallback((then: () => void) => {
        const left = leaveRef.current?.() ?? true;
        if (left === true) then();
        else if (left !== false) void left.then((ok) => ok && then());
    }, []);
    return { leaveRef, afterLeave };
}
