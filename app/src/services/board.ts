import { request } from '@/lib/request';
import { issueFiltersToQuery, type IssueFilters } from '@/lib/issueFilters';
import api from '@/services/api';
import { requestNamingRule } from '@/services/rules';
import type { Board, BoardColumn, Plan } from '@/services/types';

export interface CardMoveRequest {
    columnId: number;
    aboveIssueId: number | null;
    belowIssueId: number | null;
    /** Above every card in the column, also the ones a filter hides. The neighbours are then left out. */
    top?: boolean;
}

export const getColumns = (): Promise<BoardColumn[]> =>
    request(() => api.get<BoardColumn[]>('/board/columns'), 'Could not load the columns.');

export const getBoard = (filters: IssueFilters): Promise<Board> =>
    request(() => api.get<Board>('/board', { params: issueFiltersToQuery(filters) }), 'Could not load the board.');

export const moveBoardCard = (issueId: number, req: CardMoveRequest): Promise<Plan> =>
    request(() => api.put<Plan>(`/board/cards/${issueId}`, req), 'Could not move the card.', { 404: 'This issue or column is gone.' });

export const createColumn = (name: string): Promise<BoardColumn> =>
    request(() => api.post<BoardColumn>('/board/columns', { name }), 'Could not add the column.');

export const renameColumn = (id: number, name: string): Promise<BoardColumn> =>
    request(() => api.put<BoardColumn>(`/board/columns/${id}`, { name }), 'Could not rename the column.');

export const reorderColumns = (ids: number[]): Promise<BoardColumn[]> =>
    request(() => api.put<BoardColumn[]>('/board/columns/order', { ids }), 'Could not reorder the columns.');

/** Deletes a column and moves its cards to another one. A refusal for a rule that uses it names the rule. */
export const deleteColumn = (id: number, moveTo: number): Promise<void> =>
    requestNamingRule(() => api.delete(`/board/columns/${id}`, { params: { moveTo } }), 'Could not delete the column.').then(() => undefined);
