import { request } from '@/lib/request';
import api from '@/services/api';
import type { RunnerStatus } from '@/services/types';

export const getRunnerStatus = (): Promise<RunnerStatus> =>
    request(() => api.get<RunnerStatus>('/runner'), 'Could not load the background status.');
