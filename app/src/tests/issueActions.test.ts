import api from '@/services/api';
import { AxiosError, AxiosHeaders, type AxiosResponse } from 'axios';
import { actionOf, changeIssueLabels, getPanelWrites, postComment, setIssueLabels, setIssueState } from '@/services/issues';
import { issue } from './inbox/fixtures';

vi.mock('@/services/api', () => ({ default: { get: vi.fn(), post: vi.fn(), put: vi.fn() } }));

describe('issue actions', () => {
    beforeEach(() => {
        vi.mocked(api.post).mockReset();
        vi.mocked(api.put).mockReset();
    });

    it('reads every answer an older or newer API gives', () => {
        const detail = issue();
        const comment = { id: 1, authorLogin: 'owner', authorIsBot: false, body: 'Hi', createdAt: '2027-01-02T10:00:00Z' };

        expect(actionOf(201, comment)).toEqual({ status: 'posted', comment });
        expect(actionOf(200, detail)).toEqual({ status: 'done', issue: detail });
        expect(actionOf(200, { status: 'alreadyPosted', issue: detail })).toEqual({ status: 'alreadyPosted', issue: detail });
        expect(actionOf(200, { status: 'done' })).toEqual({ status: 'sent' });
        expect(actionOf(202, { status: 'queued' })).toEqual({ status: 'queued' });
        expect(actionOf(202, { status: 'waitingForSignIn' })).toEqual({ status: 'waitingForSignIn' });
    });

    it('sends each change to its route', async () => {
        vi.mocked(api.post).mockResolvedValue({ status: 202, data: { status: 'queued' } });
        vi.mocked(api.put).mockResolvedValue({ status: 202, data: { status: 'queued' } });

        await postComment(11, 'On it.');
        await setIssueState(11, 'Closed');
        await setIssueLabels(11, ['bug']);

        expect(api.post).toHaveBeenCalledWith('/issues/11/comments', { body: 'On it.' });
        expect(api.post).toHaveBeenCalledWith('/issues/11/state', { state: 'Closed' });
        expect(api.put).toHaveBeenCalledWith('/issues/11/labels', { labels: ['bug'] });

        await changeIssueLabels(11, ['question'], ['bug']);
        expect(api.post).toHaveBeenCalledWith('/issues/11/labels/changes', { add: ['question'], remove: ['bug'] });
    });

    it('an API without the list of changes shows none', async () => {
        const response = { status: 404, data: '', headers: {}, config: { headers: new AxiosHeaders() }, statusText: '' } as AxiosResponse;
        vi.mocked(api.get).mockRejectedValue(new AxiosError('Not Found', 'ERR_BAD_REQUEST', undefined, {}, response));

        expect(await getPanelWrites(11)).toEqual([]);
    });
});
