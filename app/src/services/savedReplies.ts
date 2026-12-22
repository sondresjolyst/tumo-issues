import { request } from '@sjolystinnovation/app-kit/api';
import api from '@/services/api';
import { requestNamingRule } from '@/services/rules';
import type { SavedReply, SavedReplyRequest } from '@/services/types';

export const getSavedReplies = (): Promise<SavedReply[]> =>
    request(() => api.get<SavedReply[]>('/saved-replies'), 'Could not load the saved replies.');

export const createSavedReply = (req: SavedReplyRequest): Promise<SavedReply> =>
    request(() => api.post<SavedReply>('/saved-replies', req), 'Could not save the reply.');

export const updateSavedReply = (id: number, req: SavedReplyRequest): Promise<SavedReply> =>
    request(() => api.put<SavedReply>(`/saved-replies/${id}`, req), 'Could not save the reply.', { 404: 'This saved reply is gone.' });

/** Deletes a saved reply. A refusal for a rule that uses it names the rule. */
export const deleteSavedReply = (id: number): Promise<void> =>
    requestNamingRule(() => api.delete(`/saved-replies/${id}`), 'Could not delete the reply.', { 404: 'This saved reply is gone.' }).then(
        () => undefined,
    );
