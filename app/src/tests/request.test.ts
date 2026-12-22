import { AxiosError, AxiosHeaders, type AxiosResponse } from 'axios';
import { isUnreachable, request } from '@/lib/request';

const answered = (status: number): AxiosError => {
    const response = { status, data: '', headers: {}, config: { headers: new AxiosHeaders() }, statusText: '' } as AxiosResponse;
    return new AxiosError(`Request failed with status code ${status}`, 'ERR_BAD_RESPONSE', undefined, {}, response);
};

const failure = async (err: unknown): Promise<unknown> => request(() => Promise.reject(err), 'Could not load the board.').catch((e: unknown) => e);

describe('request', () => {
    it('marks a call that got no answer as unreachable', async () => {
        expect(isUnreachable(await failure(new AxiosError('Network Error', 'ERR_NETWORK')))).toBe(true);
        expect(isUnreachable(await failure(new AxiosError('timeout', 'ECONNABORTED')))).toBe(true);
    });

    it('marks the answers a proxy gives for a restarting API as unreachable', async () => {
        for (const status of [502, 503, 504]) expect(isUnreachable(await failure(answered(status)))).toBe(true);
    });

    it('keeps an answer from the API itself as an ordinary failure', async () => {
        for (const status of [400, 404, 409, 500]) expect(isUnreachable(await failure(answered(status)))).toBe(false);
    });
});
