import axios from 'axios';
import { request } from '@/lib/request';
import api from '@/services/api';
import type { IssueAction, IssueComment, IssueDetail, IssueState, PanelWrite, PendingAction, Plan, PlanRequest } from '@/services/types';

const gone = { 404: 'This issue is gone.' };

export const getIssue = (id: number): Promise<IssueDetail> =>
    request(() => api.get<IssueDetail>(`/issues/${id}`), 'Could not load the issue.', gone);

export const savePlan = (id: number, plan: PlanRequest): Promise<Plan> =>
    request(() => api.put<Plan>(`/issues/${id}/plan`, plan), 'Could not save the plan.', gone);

type Answer = IssueDetail | IssueComment | PendingAction | { status: 'alreadyPosted' | 'done'; issue?: IssueDetail };

/** Reads every answer an older or newer API gives to a comment, state or label change. */
export function actionOf(status: number, data: Answer): IssueAction {
    if (status === 202) return data as PendingAction;
    if (status === 201) return { status: 'posted', comment: data as IssueComment };
    if ('status' in data) {
        const answer = data as { status: string; issue?: IssueDetail };
        if (answer.status === 'alreadyPosted' && answer.issue) return { status: 'alreadyPosted', issue: answer.issue };
        return answer.issue ? { status: 'done', issue: answer.issue } : { status: 'sent' };
    }
    return { status: 'done', issue: data as IssueDetail };
}

const action = (call: () => Promise<{ status: number; data: Answer }>) => async (): Promise<{ data: IssueAction }> => {
    const response = await call();
    return { data: actionOf(response.status, response.data) };
};

/** The panel's changes for the issue on the way to GitHub. An API without the list answers 404, so it shows none. */
export const getPanelWrites = (id: number): Promise<PanelWrite[]> =>
    request(
        () =>
            api.get<PanelWrite[]>(`/issues/${id}/writes`).catch((err: unknown) => {
                if (axios.isAxiosError(err) && err.response?.status === 404) return { data: [] };
                throw err;
            }),
        'Could not load the changes on the way to GitHub.',
    );

export const postComment = (id: number, body: string): Promise<IssueAction> =>
    request(action(() => api.post(`/issues/${id}/comments`, { body })), 'Could not post the comment.', gone);

export const setIssueState = (id: number, state: IssueState): Promise<IssueAction> =>
    request(action(() => api.post(`/issues/${id}/state`, { state })), 'Could not change the issue.', gone);

/** Adds and removes only the named labels. Labels the owner left alone stay as they are on GitHub. */
export const changeIssueLabels = (id: number, add: string[], remove: string[]): Promise<IssueAction> =>
    request(action(() => api.post(`/issues/${id}/labels/changes`, { add, remove })), 'Could not save the labels.', gone);

export const setIssueLabels = (id: number, labels: string[]): Promise<IssueAction> =>
    request(action(() => api.put(`/issues/${id}/labels`, { labels })), 'Could not save the labels.', gone);
