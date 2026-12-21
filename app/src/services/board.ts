import { request } from '@sjolystinnovation/app-kit/api';
import api from '@/services/api';
import type { BoardColumn } from '@/services/types';

export const getColumns = (): Promise<BoardColumn[]> =>
    request(() => api.get<BoardColumn[]>('/board/columns'), 'Could not load the columns.');
