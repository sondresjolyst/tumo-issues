import { useEffect } from 'react';

/** Calls `close` on Escape while `active`. A reply being written keeps the panel open, so Escape never throws a draft away. */
export function useEscapeClose(active: boolean, close: () => void): void {
    useEffect(() => {
        if (!active) return;
        const onKey = (e: KeyboardEvent) => {
            if (e.key !== 'Escape' || e.defaultPrevented) return;
            const target = e.target;
            if (target instanceof HTMLTextAreaElement && target.hasAttribute('data-reply-box') && target.value.trim() !== '') return;
            close();
        };
        document.addEventListener('keydown', onKey);
        return () => document.removeEventListener('keydown', onKey);
    }, [active, close]);
}
