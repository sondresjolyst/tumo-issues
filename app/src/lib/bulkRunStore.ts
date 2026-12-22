// The bulk run the list page shows survives leaving the page in sessionStorage. Storage can throw, then the run
// is not kept and the page forgets it on the way out.
const KEY = 'tumo-issues.bulk-run';

/**
 * A bulk run as the list page shows it: what it does, the filter it ran on, and the issues it was asked for in the
 * order chosen.
 */
export interface StoredBulkRun {
    runId: number;
    filterKey: string;
    action: string;
    label: string | null;
    total: number;
    rows: { id: number; name: string; leftOut: boolean }[];
}

const isRun = (value: unknown): value is StoredBulkRun => {
    if (typeof value !== 'object' || value === null) return false;
    const run = value as Partial<StoredBulkRun>;
    return (
        typeof run.runId === 'number' &&
        typeof run.filterKey === 'string' &&
        typeof run.action === 'string' &&
        typeof run.total === 'number' &&
        Array.isArray(run.rows)
    );
};

export function readBulkRun(): StoredBulkRun | null {
    try {
        const text = sessionStorage.getItem(KEY);
        const value: unknown = text ? JSON.parse(text) : null;
        return isRun(value) ? value : null;
    } catch {
        return null;
    }
}

export function storeBulkRun(run: StoredBulkRun | null): void {
    try {
        if (run) sessionStorage.setItem(KEY, JSON.stringify(run));
        else sessionStorage.removeItem(KEY);
    } catch {
        // Not kept.
    }
}
