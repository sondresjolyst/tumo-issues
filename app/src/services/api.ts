import { requireEnv } from '@sjolystinnovation/app-kit';
import { createApiClient } from '@sjolystinnovation/app-kit/api';
import { request } from '@/lib/request';

const api = createApiClient(requireEnv('NEXT_PUBLIC_API_URL', process.env.NEXT_PUBLIC_API_URL));

export default api;

export interface InboxCount {
    untriagedCount: number;
}

export const getUntriagedCount = async (): Promise<number> => {
    const page = await request(() => api.get<InboxCount>('/inbox'), 'Could not load the inbox.');
    return page.untriagedCount;
};
