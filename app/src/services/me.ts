import { request } from '@sjolystinnovation/app-kit/api';
import api from '@/services/api';

export interface Me {
    login: string;
}

/** The signed-in user's GitHub login. The session only carries the account's email address. */
export const getMe = (): Promise<Me> => request(() => api.get<Me>('/me'), 'Could not load your account.');
