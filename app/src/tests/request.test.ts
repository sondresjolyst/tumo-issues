import { AxiosError, AxiosHeaders, type AxiosResponse } from 'axios';
import { actionErrorText, errorCode } from '@/lib/actionErrors';
import { isUnreachable, request } from '@/lib/request';
import { requestNamingRule, ruleInUse } from '@/services/rules';

const answered = (status: number, data: unknown = ''): AxiosError => {
    const response = { status, data, headers: {}, config: { headers: new AxiosHeaders() }, statusText: '' } as AxiosResponse;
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

    it('keeps the code of a conflict for the page to map', async () => {
        const err = await failure(answered(409, { message: 'Conflict.', code: 'planConflict' }));
        expect(isUnreachable(err)).toBe(false);
        expect(errorCode(err)).toBe('planConflict');
        expect(actionErrorText(err, 'Could not save.')).toBe('Could not save the plan. Try again.');
    });

    it('keeps the rule named in a refused delete', async () => {
        const err = await requestNamingRule(() => Promise.reject(answered(409, { message: 'In use.', rule: 'Close merged' })), 'Could not delete.').catch(
            (e: unknown) => e,
        );
        expect(ruleInUse(err)).toBe('Close merged');
        expect(isUnreachable(err)).toBe(false);
    });

    it('treats a refused session as an answer, not an outage', async () => {
        expect(isUnreachable(await failure(answered(401)))).toBe(false);
    });
});
