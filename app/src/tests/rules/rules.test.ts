import { requestNamingRule, ruleInUse } from '@/services/rules';

describe('requestNamingRule', () => {
    it('keeps the rule name from a refused delete', async () => {
        const refusal = { isAxiosError: true, response: { status: 409, data: { code: 'columnInRule', rule: 'X' } } };
        const err = await requestNamingRule(() => Promise.reject(refusal), 'Could not delete the column.').catch((e: unknown) => e);
        expect(err).toBeInstanceOf(Error);
        expect(ruleInUse(err)).toBe('X');
    });
});
