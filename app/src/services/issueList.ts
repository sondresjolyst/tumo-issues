import { request } from '@sjolystinnovation/app-kit/api';
import { errorCode } from '@/lib/actionErrors';
import { issueFiltersToQuery, type IssueFilters } from '@/lib/issueFilters';
import api from '@/services/api';
import type { BulkRun, IssueList, IssueListState } from '@/services/types';

export type BulkAction =
    | { kind: 'addLabel' | 'removeLabel'; label: string }
    | { kind: 'close' }
    | { kind: 'move'; columnId: number }
    | { kind: 'triage' };

export type IssueListQuery = IssueFilters & { state: IssueListState; page: number };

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
 * Sends the action for every issue in one request. A GitHub action answers at once with a run to follow by its id, a
 * move or triage answers final. A refused request fails every issue with its code.
 */
export async function runBulk(issueIds: number[], action: BulkAction): Promise<BulkRun> {
    try {
        return await request(() => api.post<BulkRun>('/issues/bulk', bulkBody(issueIds, action)), 'Could not finish the action.');
    } catch (err) {
        const code = errorCode(err) ?? null;
        return {
            id: null,
            action: action.kind,
            total: issueIds.length,
            finished: issueIds.length,
            results: issueIds.map((issueId) => ({ issueId, outcome: 'Failed', code })),
        };
    }
}

/** The progress and results so far of a bulk run, or null when the run is gone. */
export const getBulkRun = (id: number): Promise<BulkRun | null> =>
    request(
        () =>
            api
                .get<BulkRun | null>(`/bulk-runs/${id}`, { validateStatus: (status) => (status >= 200 && status < 300) || status === 404 })
                .then((response) => ({ data: response.status === 404 ? null : response.data })),
        'Could not load the progress.',
    );
