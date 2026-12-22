import api from '@/services/api';
import { runBulk } from '@/services/issueList';
import type { BulkRun } from '@/services/types';

vi.mock('@/services/api', () => ({ default: { get: vi.fn(), post: vi.fn() } }));

describe('runBulk', () => {
    beforeEach(() => vi.mocked(api.post).mockReset());

    it('runBulk sends one request for 150 issues', async () => {
        const ids = Array.from({ length: 150 }, (_, i) => i + 1);
        const answer: BulkRun = {
            id: 7,
            action: 'close',
            total: 150,
            finished: 0,
            results: ids.map((issueId) => ({ issueId, outcome: 'Pending', code: null })),
        };
        vi.mocked(api.post).mockResolvedValueOnce({ data: answer });

        const run = await runBulk(ids, { kind: 'close' });

        expect(api.post).toHaveBeenCalledTimes(1);
        expect(vi.mocked(api.post).mock.calls[0][1]).toMatchObject({ issueIds: ids, action: 'close' });
        expect(run).toEqual(answer);
    });

    it('a refused request fails every issue with its code', async () => {
        vi.mocked(api.post).mockRejectedValueOnce(
            Object.assign(new Error('conflict'), { isAxiosError: true, response: { status: 409, data: { code: 'planConflict' } } }),
        );

        const run = await runBulk([1, 2], { kind: 'move', columnId: 2 });

        expect(run).toMatchObject({ id: null, total: 2, finished: 2 });
        expect(run.results).toEqual([
            { issueId: 1, outcome: 'Failed', code: 'planConflict' },
            { issueId: 2, outcome: 'Failed', code: 'planConflict' },
        ]);
    });
});
