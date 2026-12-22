'use client';

import { Alert } from '@sjolystinnovation/app-kit/ui';
import { codeText } from '@/lib/actionErrors';
import type { BulkResult } from '@/services/types';

/** The code for a closed issue left out of a move to a column other than Done. It would drop off the board there. */
export const CLOSED_OUTSIDE_DONE = 'closedOutsideDone';

/** One result with the name of its issue, kept from the run so it still shows after the list reloads. */
export interface NamedBulkResult extends BulkResult {
    name: string;
}

/** Done, or already as asked. */
export const isDone = (r: BulkResult) => r.outcome === 'Done' || r.outcome === 'Unchanged';

function reason(r: BulkResult): string {
    if (r.code === CLOSED_OUTSIDE_DONE) return 'Closed issues only move to Done.';
    if (r.outcome === 'NotAttempted') return 'Not tried';
    return codeText(r.code, 'The request failed.');
}

/**
 * What a bulk run did, with each issue it did not finish and why. While the run goes on it lists the misses so far,
 * and the count comes when no issue is pending.
 */
export function BulkResults({ results, onDismiss }: { results: NamedBulkResult[]; onDismiss: () => void }) {
    const done = results.filter(isDone).length;
    const missed = results.filter((r) => !isDone(r) && r.outcome !== 'Pending');
    const all = missed.length === 0;
    const ended = results.every((r) => r.outcome !== 'Pending');
    if (!ended && all) return null;

    return (
        <Alert variant={all ? 'success' : 'warning'}>
            <div className="flex items-start justify-between gap-3">
                <div className="flex min-w-0 flex-col gap-1.5">
                    {ended && (
                        <p className="font-semibold">
                            Done for {done} of {results.length} {results.length === 1 ? 'issue' : 'issues'}.
                        </p>
                    )}
                    {missed.length > 0 && (
                        <ul className="flex flex-col gap-0.5">
                            {missed.map((r) => (
                                <li key={r.issueId} className="wrap-anywhere">
                                    <span className="font-medium">{r.name}</span>: {reason(r)}
                                </li>
                            ))}
                        </ul>
                    )}
                </div>
                <button type="button" onClick={onDismiss} className="shrink-0 rounded-md px-2 py-0.5 text-[13px] hover:bg-white/60">
                    Dismiss
                </button>
            </div>
        </Alert>
    );
}
