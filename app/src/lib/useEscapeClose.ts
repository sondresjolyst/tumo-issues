import { useEffect } from 'react';

/** True for a reply box with text in it. A panel stays open around it, so a stray key or click never hides a draft. */
export function holdsReplyDraft(el: EventTarget | null): boolean {
    return el instanceof HTMLTextAreaElement && el.hasAttribute('data-reply-box') && el.value.trim() !== '';
}

/** Calls `close` on Escape while `active`. A reply being written keeps the panel open, so Escape never throws a draft away. */
export function useEscapeClose(active: boolean, close: () => void): void {
    useEffect(() => {
        if (!active) return;
        const onKey = (e: KeyboardEvent) => {
            if (e.key !== 'Escape' || e.defaultPrevented) return;
            if (holdsReplyDraft(e.target)) return;
            close();
        };
        document.addEventListener('keydown', onKey);
        return () => document.removeEventListener('keydown', onKey);
    }, [active, close]);
}
