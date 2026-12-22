import { request } from '@/lib/request';
import api from '@/services/api';

export interface Me {
    login: string;
    avatarUrl: string;
}

/** The signed-in user's GitHub login and avatar. The session only carries the account's email address. */
export const getMe = (): Promise<Me> => request(() => api.get<Me>('/me'), 'Could not load your account.');
