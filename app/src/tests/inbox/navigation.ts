import { useSyncExternalStore } from 'react';
import { vi } from 'vitest';

// A stand-in for next/navigation whose URL changes rerender the page, as router.replace does.
let search = new URLSearchParams();
const listeners = new Set<() => void>();

export const nav = {
    set(query: string) {
        search = new URLSearchParams(query);
        listeners.forEach((l) => l());
    },
    get query() {
        return search;
    },
    replace: vi.fn((href: string) => nav.set(href.split('?')[1] ?? '')),
};

const subscribe = (listener: () => void) => {
    listeners.add(listener);
    return () => listeners.delete(listener);
};

export function navigationMock() {
    return {
        useSearchParams: () => useSyncExternalStore(subscribe, () => search),
        useRouter: () => ({ replace: nav.replace, push: nav.replace }),
        usePathname: () => '/',
    };
}
