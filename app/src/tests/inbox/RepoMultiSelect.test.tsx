import { useState } from 'react';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { RepoMultiSelect } from '@/components/inbox/RepoMultiSelect';

const repos = [
    { id: 1, name: 'garge-app' },
    { id: 2, name: 'garge-api' },
    { id: 3, name: 'altinnendata-app' },
    { id: 4, name: 'nstuning-app' },
];

describe('RepoMultiSelect', () => {
    it('repo multi-select shows two names and a count', () => {
        const { rerender } = render(<RepoMultiSelect repos={repos} selected={[]} onChange={() => {}} />);
        expect(screen.getByRole('button', { name: /Repos/ })).toHaveTextContent('All repos');

        rerender(<RepoMultiSelect repos={repos} selected={[1]} onChange={() => {}} />);
        expect(screen.getByRole('button', { name: /Repos/ })).toHaveTextContent(/^garge-app$/);

        rerender(<RepoMultiSelect repos={repos} selected={[4, 3, 2, 1]} onChange={() => {}} />);
        // Names in list order, then the rest as a count.
        expect(screen.getByRole('button', { name: /Repos/ })).toHaveTextContent(/^garge-app, garge-api \+2$/);
    });

    it('never reads as all repos while a filter is on', () => {
        const { rerender } = render(<RepoMultiSelect repos={[]} loading selected={[1, 2]} onChange={() => {}} />);
        expect(screen.getByRole('button', { name: /Repos/ })).toHaveTextContent(/^Loading$/);
        // IDs from the URL that match no listed repo still count.
        rerender(<RepoMultiSelect repos={repos} selected={[98, 99]} onChange={() => {}} />);
        expect(screen.getByRole('button', { name: /Repos/ })).toHaveTextContent(/^2 repos$/);
        rerender(<RepoMultiSelect repos={repos} selected={[1, 99]} onChange={() => {}} />);
        expect(screen.getByRole('button', { name: /Repos/ })).toHaveTextContent(/^garge-app \+1$/);
    });

    it('closes when focus leaves it', async () => {
        const user = userEvent.setup();
        render(
            <>
                <RepoMultiSelect repos={repos} selected={[]} onChange={() => {}} />
                <button type="button">Elsewhere</button>
            </>,
        );
        await user.click(screen.getByRole('button', { name: /Repos/ }));
        // Clicking a repo's name inside keeps it open.
        await user.click(screen.getByText('garge-api'));
        expect(screen.getByRole('searchbox', { name: 'Find repo' })).toBeInTheDocument();
        screen.getByRole('button', { name: 'Elsewhere' }).focus();
        await waitFor(() => expect(screen.queryByRole('searchbox', { name: 'Find repo' })).toBeNull());
    });

    it('finds, selects all and clears', async () => {
        const user = userEvent.setup();
        const onChange = vi.fn();
        render(<RepoMultiSelect repos={repos} selected={[2]} onChange={onChange} />);
        await user.click(screen.getByRole('button', { name: /Repos/ }));

        await user.type(screen.getByRole('searchbox', { name: 'Find repo' }), 'garge');
        expect(screen.queryByRole('checkbox', { name: 'nstuning-app' })).toBeNull();
        await user.click(screen.getByRole('checkbox', { name: 'garge-app' }));
        expect(onChange).toHaveBeenLastCalledWith([2, 1]);

        await user.click(screen.getByRole('button', { name: 'Select all' }));
        expect(onChange).toHaveBeenLastCalledWith([2, 1]);
        await user.click(screen.getByRole('button', { name: 'Clear' }));
        expect(onChange).toHaveBeenLastCalledWith([]);

        await user.keyboard('{Escape}');
        expect(screen.queryByRole('searchbox', { name: 'Find repo' })).toBeNull();
        expect(screen.getByRole('button', { name: /Repos/ })).toHaveFocus();
    });
    it('keeps a clicked repo checked while the parent is still applying the change', async () => {
        const user = userEvent.setup();
        // The URL behind the filter updates later than the click, as a router transition does.
        function Slow() {
            const [ids, setIds] = useState<number[]>([]);
            return <RepoMultiSelect repos={repos} selected={ids} onChange={(next) => setTimeout(() => setIds(next), 200)} />;
        }
        render(<Slow />);
        await user.click(screen.getByRole('button', { name: /Repos/ }));
        await user.click(screen.getByRole('checkbox', { name: 'garge-api' }));
        expect(screen.getByRole('checkbox', { name: 'garge-api' })).toBeChecked();
        await waitFor(() => expect(screen.getByRole('button', { name: /Repos/ })).toHaveTextContent(/^garge-api$/));
        expect(screen.getByRole('checkbox', { name: 'garge-api' })).toBeChecked();
    });
});
