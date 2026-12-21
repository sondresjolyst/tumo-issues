import { request } from '@sjolystinnovation/app-kit/api';
import type { IssueFilters } from '@/lib/issueFilters';
import api from '@/services/api';
import type { Board, BoardColumn, Plan } from '@/services/types';

export interface CardMoveRequest {
    columnId: number;
    aboveIssueId: number | null;
    belowIssueId: number | null;
}

export const getColumns = (): Promise<BoardColumn[]> =>
    request(() => api.get<BoardColumn[]>('/board/columns'), 'Could not load the columns.');

export const getBoard = (filters: IssueFilters): Promise<Board> =>
    request(
        () =>
            api.get<Board>('/board', {
                params: {
                    repoIds: filters.repoIds.length > 0 ? filters.repoIds.join(',') : undefined,
                    labels: filters.labels.length > 0 ? filters.labels.join(',') : undefined,
                    q: filters.q.trim() || undefined,
                    hideBots: filters.hideBots || undefined,
                },
            }),
        'Could not load the board.',
    );

export const moveBoardCard = (issueId: number, req: CardMoveRequest): Promise<Plan> =>
    request(() => api.put<Plan>(`/board/cards/${issueId}`, req), 'Could not move the card.', { 404: 'This issue or column is gone.' });

export const createColumn = (name: string): Promise<BoardColumn> =>
    request(() => api.post<BoardColumn>('/board/columns', { name }), 'Could not add the column.');

export const renameColumn = (id: number, name: string): Promise<BoardColumn> =>
    request(() => api.put<BoardColumn>(`/board/columns/${id}`, { name }), 'Could not rename the column.');

export const reorderColumns = (ids: number[]): Promise<BoardColumn[]> =>
    request(() => api.put<BoardColumn[]>('/board/columns/order', { ids }), 'Could not reorder the columns.');

/** Deletes a column and moves its cards to another one. */
export const deleteColumn = (id: number, moveTo: number): Promise<void> =>
    request(() => api.delete(`/board/columns/${id}`, { params: { moveTo } }), 'Could not delete the column.').then(() => undefined);
