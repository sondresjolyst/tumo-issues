import { request } from '@/lib/request';
import api from '@/services/api';
import type { LabelGroup } from '@/services/types';

export const getLabels = (): Promise<LabelGroup[]> => request(() => api.get<LabelGroup[]>('/labels'), 'Could not load the labels.');
