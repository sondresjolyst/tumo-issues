import api from '@/services/api';
import { runBulk } from '@/services/issueList';
import type { BulkResult } from '@/services/types';

vi.mock('@/services/api', () => ({ default: { get: vi.fn(), post: vi.fn() } }));

describe('runBulk', () => {
    beforeEach(() => vi.mocked(api.post).mockReset());

    it('more than 100 selected are sent in batches and stop after sign-in is needed', async () => {
        const ids = Array.from({ length: 150 }, (_, i) => i + 1);
        const first: BulkResult[] = ids.slice(0, 100).map((id) =>
            id === 1
                ? { issueId: id, outcome: 'Failed', code: 'githubSignInNeeded' }
                : { issueId: id, outcome: 'NotAttempted', code: 'githubSignInNeeded' },
        );
        vi.mocked(api.post).mockResolvedValueOnce({ data: first });

        const results = await runBulk(ids, { kind: 'close' });

        expect(api.post).toHaveBeenCalledTimes(1);
        expect(vi.mocked(api.post).mock.calls[0][1]).toMatchObject({ issueIds: ids.slice(0, 100), action: 'close' });
        expect(results.map((r) => r.issueId)).toEqual(ids);
        const unsent = results.slice(100);
        expect(unsent).toHaveLength(50);
        expect(unsent.every((r) => r.outcome === 'NotAttempted' && r.code === 'githubSignInNeeded')).toBe(true);
    });
});
