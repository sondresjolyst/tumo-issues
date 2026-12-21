import { request } from '@sjolystinnovation/app-kit/api';
import api from '@/services/api';
import type { IssueComment, IssueDetail, IssueState, Plan, PlanRequest } from '@/services/types';

const gone = { 404: 'This issue is gone.' };

export const getIssue = (id: number): Promise<IssueDetail> =>
    request(() => api.get<IssueDetail>(`/issues/${id}`), 'Could not load the issue.', gone);

export const savePlan = (id: number, plan: PlanRequest): Promise<Plan> =>
    request(() => api.put<Plan>(`/issues/${id}/plan`, plan), 'Could not save the plan.', gone);

export const postComment = (id: number, body: string): Promise<IssueComment> =>
    request(() => api.post<IssueComment>(`/issues/${id}/comments`, { body }), 'Could not post the comment.', gone);

export const setIssueState = (id: number, state: IssueState): Promise<IssueDetail> =>
    request(() => api.post<IssueDetail>(`/issues/${id}/state`, { state }), 'Could not change the issue.', gone);

export const setIssueLabels = (id: number, labels: string[]): Promise<IssueDetail> =>
    request(() => api.put<IssueDetail>(`/issues/${id}/labels`, { labels }), 'Could not save the labels.', gone);
