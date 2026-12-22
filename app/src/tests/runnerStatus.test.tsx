import { act, render } from '@testing-library/react';
import { RunnerStatusProvider } from '@/services/runnerStatus';
import { getRunnerStatus } from '@/services/runner';

vi.mock('@/services/runner', () => ({ getRunnerStatus: vi.fn() }));

const idle = { waitingForSignIn: 0, activeBulkRuns: [] };
const busy = { waitingForSignIn: 0, activeBulkRuns: [{ id: 1, action: 'close', label: null, total: 44, finished: 12 }] };

describe('RunnerStatusProvider', () => {
    beforeEach(() => {
        vi.useFakeTimers();
        vi.mocked(getRunnerStatus).mockReset();
    });
    afterEach(() => vi.useRealTimers());

    it('polls every 15 s while idle', async () => {
        vi.mocked(getRunnerStatus).mockResolvedValue(idle);
        render(<RunnerStatusProvider>{null}</RunnerStatusProvider>);
        await act(() => vi.advanceTimersByTimeAsync(0));
        expect(getRunnerStatus).toHaveBeenCalledTimes(1);
        await act(() => vi.advanceTimersByTimeAsync(14_000));
        expect(getRunnerStatus).toHaveBeenCalledTimes(1);
        await act(() => vi.advanceTimersByTimeAsync(1_000));
        expect(getRunnerStatus).toHaveBeenCalledTimes(2);
    });

    it('polls every 2 s while a bulk run is active', async () => {
        vi.mocked(getRunnerStatus).mockResolvedValue(busy);
        render(<RunnerStatusProvider>{null}</RunnerStatusProvider>);
        await act(() => vi.advanceTimersByTimeAsync(0));
        const afterFirst = vi.mocked(getRunnerStatus).mock.calls.length;
        await act(() => vi.advanceTimersByTimeAsync(2_000));
        expect(vi.mocked(getRunnerStatus).mock.calls.length).toBeGreaterThan(afterFirst);
        const before = vi.mocked(getRunnerStatus).mock.calls.length;
        await act(() => vi.advanceTimersByTimeAsync(6_000));
        expect(vi.mocked(getRunnerStatus).mock.calls.length - before).toBe(3);
    });
});
