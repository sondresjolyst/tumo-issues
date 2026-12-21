'use client';

import { useSyncExternalStore } from 'react';

const KEY = 'tumo-issues.hideBots';
const listeners = new Set<() => void>();

// Storage can throw, as in a private window or with site data blocked. The toggle then works for the visit only.
function read(): boolean {
    try {
        return localStorage.getItem(KEY) === '1';
    } catch {
        return false;
    }
}

function subscribe(listener: () => void) {
    listeners.add(listener);
    return () => {
        listeners.delete(listener);
    };
}

/** The remembered "Hide bots" choice. */
export function useStoredHideBots(): boolean {
    return useSyncExternalStore(subscribe, read, () => false);
}

export function storeHideBots(hide: boolean): void {
    try {
        if (hide) localStorage.setItem(KEY, '1');
        else localStorage.removeItem(KEY);
    } catch {
        // Not remembered, the URL still carries the choice.
    }
    listeners.forEach((l) => l());
}
