import { request } from '@sjolystinnovation/app-kit/api';
import api from '@/services/api';
import type { InboxPage, InboxShow } from '@/services/types';

export interface InboxQuery {
    repoIds: number[];
    hideBots: boolean;
    show: InboxShow;
    page: number;
    includeTriaged: boolean;
}

/** The most IDs the API takes in one triage call. */
export const TRIAGE_BATCH = 200;

export const getInbox = (query: InboxQuery): Promise<InboxPage> =>
    request(
        () =>
            api.get<InboxPage>('/inbox', {
                params: {
                    repoIds: query.repoIds.length > 0 ? query.repoIds.join(',') : undefined,
                    hideBots: query.hideBots || undefined,
                    show: query.show,
                    page: query.page,
                    includeTriaged: query.includeTriaged || undefined,
                },
            }),
        'Could not load the inbox.',
    );

export const triage = async (ids: number[]): Promise<void> => {
    for (let i = 0; i < ids.length; i += TRIAGE_BATCH) {
        const batch = ids.slice(i, i + TRIAGE_BATCH);
        await request(() => api.post('/inbox/triage', { ids: batch }), 'Could not mark them triaged.');
    }
};
