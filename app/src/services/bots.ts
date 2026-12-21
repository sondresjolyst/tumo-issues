import { request } from '@sjolystinnovation/app-kit/api';
import api from '@/services/api';
import type { Bot } from '@/services/types';

export const getBots = (): Promise<Bot[]> => request(() => api.get<Bot[]>('/bots'), 'Could not load the bots.');

export const setBotHidden = (id: number, hidden: boolean): Promise<void> =>
    request(() => api.put(`/bots/${id}`, { hidden }), hidden ? 'Could not hide the bot.' : 'Could not show the bot again.').then(() => undefined);
