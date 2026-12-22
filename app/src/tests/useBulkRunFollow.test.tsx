import { act, renderHook } from '@testing-library/react';
import { MAX_FAILED_POLLS, useBulkRunFollow } from '@/lib/useBulkRunFollow';
import { getBulkRun } from '@/services/issueList';
import type { BulkRun } from '@/services/types';

vi.mock('@/services/issueList', () => ({ getBulkRun: vi.fn() }));

const run = (id: number, finished: number, total = 10): BulkRun => ({ id, action: 'close', total, finished, results: [] });
const tick = (ms = 1_000) => act(() => vi.advanceTimersByTimeAsync(ms));

describe('useBulkRunFollow', () => {
    const onProgress = vi.fn();
    const onLost = vi.fn();

    beforeEach(() => {
        vi.useFakeTimers();
        vi.mocked(getBulkRun).mockReset();
        onProgress.mockReset();
        onLost.mockReset();
    });
    afterEach(() => vi.useRealTimers());

    it('a run that is gone ends the follow', async () => {
        vi.mocked(getBulkRun).mockResolvedValue(null);
        renderHook(() => useBulkRunFollow(9, { onProgress, onLost }));
        await tick(0);
        expect(onLost).toHaveBeenCalledWith(null);

        await tick(3_000);
        expect(getBulkRun).toHaveBeenCalledTimes(1);
        expect(onProgress).not.toHaveBeenCalled();
    });

    it('gives the run up after failed polls in a row', async () => {
        vi.mocked(getBulkRun).mockRejectedValue(new Error('Could not load the progress.'));
        renderHook(() => useBulkRunFollow(9, { onProgress, onLost }));
        await tick(0);
        await tick((MAX_FAILED_POLLS - 2) * 1_000);
        expect(onLost).not.toHaveBeenCalled();

        await tick();
        expect(onLost).toHaveBeenCalledTimes(1);
        expect(onLost.mock.calls[0][0]).toBeInstanceOf(Error);
        await tick(3_000);
        expect(getBulkRun).toHaveBeenCalledTimes(MAX_FAILED_POLLS);
    });

    it('a new run reports its first count even when the last run ended on the same count', async () => {
        vi.mocked(getBulkRun).mockResolvedValue(run(1, 10));
        const { rerender } = renderHook(({ id }) => useBulkRunFollow(id, { onProgress, onLost }), { initialProps: { id: 1 as number | null } });
        await tick(0);
        expect(onProgress).toHaveBeenLastCalledWith(run(1, 10));

        vi.mocked(getBulkRun).mockResolvedValue(run(2, 10, 20));
        rerender({ id: 2 });
        await tick(0);
        expect(onProgress).toHaveBeenLastCalledWith(run(2, 10, 20));
        expect(onProgress).toHaveBeenCalledTimes(2);
    });
});
