'use client';

const PREFIX = 'tumo-issues.board.folded.';
const key = (columnId: number) => `${PREFIX}${columnId}`;

/**
 * The columns this browser keeps folded, out of the given ones. Storage can throw, as in a private window or with
 * site data blocked. The columns then start unfolded.
 */
export function readFolded(columnIds: number[]): Record<number, boolean> {
    const folded: Record<number, boolean> = {};
    for (const id of columnIds) {
        try {
            folded[id] = localStorage.getItem(key(id)) === '1';
        } catch {
            folded[id] = false;
        }
    }
    return folded;
}

/** Remembers the fold choice in this browser, when storage allows it. */
export function storeFolded(columnId: number, folded: boolean): void {
    try {
        if (folded) localStorage.setItem(key(columnId), '1');
        else localStorage.removeItem(key(columnId));
    } catch {
        // Not remembered. The choice holds for this visit.
    }
}

/** Forgets the choices for columns that are no longer on the board. */
export function forgetOtherFolds(columnIds: number[]): void {
    try {
        const keep = new Set(columnIds.map(key));
        const stale: string[] = [];
        for (let i = 0; i < localStorage.length; i++) {
            const k = localStorage.key(i);
            if (k?.startsWith(PREFIX) && !keep.has(k)) stale.push(k);
        }
        stale.forEach((k) => localStorage.removeItem(k));
    } catch {
        // Left for a later visit.
    }
}
