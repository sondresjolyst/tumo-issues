import { act, renderHook } from '@testing-library/react';
import { useStaleOnError } from '@/lib/useStaleOnError';

const outage = () => Object.assign(new Error('Could not load.'), { unreachable: true });
const refused = () => new Error('The filter is not valid.');

const setup = (query: unknown = { page: 1 }) => renderHook(({ q }) => useStaleOnError(q), { initialProps: { q: query } });

describe('useStaleOnError', () => {
    it('keeps the data and notes reconnecting when the server is out of reach after a load, then clears on success', () => {
        const { result } = setup();
        act(() => result.current.succeeded());
        act(() => result.current.failed(outage(), 'Could not load.'));
        expect(result.current).toMatchObject({ reconnecting: true, loadError: null });

        act(() => result.current.succeeded());
        expect(result.current).toMatchObject({ reconnecting: false, loadError: null });
    });

    it('a first load that fails shows the error', () => {
        const { result } = setup();
        act(() => result.current.failed(outage(), 'Could not load.'));
        expect(result.current).toMatchObject({ reconnecting: false, loadError: 'Could not load.' });
    });

    it('a failure the API gives after a load shows the error', () => {
        const { result } = setup();
        act(() => result.current.succeeded());
        act(() => result.current.failed(refused(), 'The filter is not valid.'));
        expect(result.current).toMatchObject({ reconnecting: false, loadError: 'The filter is not valid.' });
    });

    it('a changed query that fails shows the error like a first load', () => {
        const { result, rerender } = setup({ page: 1 });
        act(() => result.current.succeeded());
        rerender({ q: { page: 2 } });
        act(() => result.current.failed(outage(), 'Could not load.'));
        expect(result.current).toMatchObject({ reconnecting: false, loadError: 'Could not load.' });

        act(() => result.current.succeeded());
        act(() => result.current.failed(outage(), 'Could not load.'));
        expect(result.current).toMatchObject({ reconnecting: true, loadError: null });
    });
});
