import { request } from '@sjolystinnovation/app-kit/api';
import { errorCode, GITHUB_SIGN_IN_NEEDED, GITHUB_UNAVAILABLE } from '@/lib/actionErrors';
import { issueFiltersToQuery, type IssueFilters } from '@/lib/issueFilters';
import api from '@/services/api';
import type { BulkResult, IssueList, IssueListState } from '@/services/types';

/** The most issues the API takes in one bulk call. */
export const BULK_BATCH = 100;

export type BulkAction =
    | { kind: 'addLabel' | 'removeLabel'; label: string }
    | { kind: 'close' }
    | { kind: 'move'; columnId: number }
    | { kind: 'triage' };

export type IssueListQuery = IssueFilters & { state: IssueListState; page: number };

// Without a token, or with GitHub down, every later issue would fail the same way.
const STOP_CODES = new Set([GITHUB_SIGN_IN_NEEDED, GITHUB_UNAVAILABLE]);

export const listIssues = (query: IssueListQuery): Promise<IssueList> => {
    const params = issueFiltersToQuery(query);
    params.set('state', query.state);
    params.set('page', String(query.page));
    return request(() => api.get<IssueList>('/issues', { params }), 'Could not load the issues.');
};

const bulkBody = (issueIds: number[], action: BulkAction) => ({
    issueIds,
    action: action.kind,
    label: action.kind === 'addLabel' || action.kind === 'removeLabel' ? action.label : null,
    columnId: action.kind === 'move' ? action.columnId : null,
});

/**
 * Runs the action in batches, in order, and answers one result per issue in the order given. Once a batch says
 * GitHub needs a new sign-in or is not answering, or a whole batch fails, the rest is not sent.
 */
export async function runBulk(issueIds: number[], action: BulkAction): Promise<BulkResult[]> {
    const results: BulkResult[] = [];
    let stoppedBy: string | null | undefined;
    for (let i = 0; i < issueIds.length; i += BULK_BATCH) {
        const batch = issueIds.slice(i, i + BULK_BATCH);
        if (stoppedBy !== undefined) {
            const code = stoppedBy;
            results.push(...batch.map((issueId): BulkResult => ({ issueId, outcome: 'NotAttempted', code })));
            continue;
        }
        try {
            const answer = await request(() => api.post<BulkResult[]>('/issues/bulk', bulkBody(batch, action)), 'Could not finish the action.');
            results.push(...answer);
            const stop = answer.find((r) => r.code !== null && STOP_CODES.has(r.code));
            if (stop) stoppedBy = stop.code;
        } catch (err) {
            const code = errorCode(err) ?? null;
            results.push(...batch.map((issueId): BulkResult => ({ issueId, outcome: 'Failed', code })));
            stoppedBy = code;
        }
    }
    return results;
}
