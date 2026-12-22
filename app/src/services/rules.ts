import { request } from '@sjolystinnovation/app-kit/api';
import type { StatusMessages } from '@sjolystinnovation/app-kit/api';
import api from '@/services/api';
import type { Rule, RuleRequest, RuleRun } from '@/services/types';

const GONE = { 404: 'This rule is gone.' };

export const getRules = (): Promise<Rule[]> => request(() => api.get<Rule[]>('/rules'), 'Could not load the rules.');

export const createRule = (req: RuleRequest): Promise<Rule> =>
    request(() => api.post<Rule>('/rules', req), 'Could not save the rule.');

export const updateRule = (id: number, req: RuleRequest): Promise<Rule> =>
    request(() => api.put<Rule>(`/rules/${id}`, req), 'Could not save the rule.', GONE);

export const setRuleEnabled = (id: number, enabled: boolean): Promise<void> =>
    request(() => api.put(`/rules/${id}/enabled`, { enabled }), 'Could not switch the rule.', GONE).then(() => undefined);

export const deleteRule = (id: number): Promise<void> =>
    request(() => api.delete(`/rules/${id}`), 'Could not delete the rule.', GONE).then(() => undefined);

export const getRuleRuns = (id: number): Promise<RuleRun[]> =>
    request(() => api.get<RuleRun[]>(`/rules/${id}/runs`), 'Could not load the runs.', GONE);

/** The rule named in a refused delete, kept on the error as `rule` by `requestNamingRule`. */
export function ruleInUse(err: unknown): string | undefined {
    const rule = err && typeof err === 'object' ? (err as { rule?: unknown }).rule : undefined;
    return typeof rule === 'string' && rule !== '' ? rule : undefined;
}

/** Like `request`, and a refusal that names the rule using the item keeps that name on the thrown error. */
export async function requestNamingRule<T>(call: () => Promise<{ data: T }>, fallback: string, statusMessages?: StatusMessages): Promise<T> {
    let rule: string | undefined;
    try {
        return await request(
            () =>
                call().catch((err: unknown) => {
                    const body = (err as { response?: { data?: unknown } } | null)?.response?.data;
                    rule = ruleInUse(body);
                    throw err;
                }),
            fallback,
            statusMessages,
        );
    } catch (err) {
        throw rule && err instanceof Error ? Object.assign(err, { rule }) : err;
    }
}
