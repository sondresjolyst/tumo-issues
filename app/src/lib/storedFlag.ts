'use client';

import { useSyncExternalStore } from 'react';

/**
 * An on or off choice remembered in this browser. Storage can throw, as in a private window or with site data
 * blocked. The choice then works for the visit only, and the URL still carries it.
 */
export function storedFlag(key: string) {
    const listeners = new Set<() => void>();

    const read = (): boolean => {
        try {
            return localStorage.getItem(key) === '1';
        } catch {
            return false;
        }
    };

    const subscribe = (listener: () => void) => {
        listeners.add(listener);
        return () => {
            listeners.delete(listener);
        };
    };

    const useStored = (): boolean => useSyncExternalStore(subscribe, read, () => false);

    const store = (on: boolean): void => {
        try {
            if (on) localStorage.setItem(key, '1');
            else localStorage.removeItem(key);
        } catch {
            // Not remembered.
        }
        listeners.forEach((l) => l());
    };

    return { useStored, store };
}
