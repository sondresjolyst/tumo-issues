import type { BulkRunSummary } from '@/services/types';

const verbs: Record<string, string> = {
    addLabel: 'Adding label',
    removeLabel: 'Removing label',
    close: 'Closing',
};

/** The progress line of a bulk run, such as "Closing: 12 of 44". Shared by the sidebar and the issue list. */
export function formatBulkProgress(run: Pick<BulkRunSummary, 'action' | 'label' | 'total' | 'finished'>): string {
    const verb = verbs[run.action] ?? 'Updating';
    const what = run.label ? `${verb} ${run.label}` : verb;
    return `${what}: ${run.finished} of ${run.total}`;
}
