'use client';

const key = (columnId: number) => `tumo-issues.board.folded.${columnId}`;

/**
 * Whether this browser keeps a board column folded. Storage can throw, as in a private window or with site data
 * blocked. The column then starts unfolded.
 */
export function readFolded(columnId: number): boolean {
    try {
        return localStorage.getItem(key(columnId)) === '1';
    } catch {
        return false;
    }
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
