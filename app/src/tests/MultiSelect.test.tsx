import { useState } from 'react';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MultiSelect, type MultiSelectProps } from '@/components/MultiSelect';

const repos = [
    { value: 1, label: 'garge-app' },
    { value: 2, label: 'garge-api' },
    { value: 3, label: 'altinnendata-app' },
    { value: 4, label: 'nstuning-app' },
];

type Props = Omit<MultiSelectProps<number>, 'label' | 'noneText' | 'options'> & { repos: MultiSelectProps<number>['options'] };

/** The Repos picker the inbox uses. */
function RepoPicker({ repos: options, ...rest }: Props) {
    return <MultiSelect label="Repos" noneText="All repos" options={options} {...rest} />;
}

describe('MultiSelect', () => {
    it('multi-select shows two names and a count', () => {
        const { rerender } = render(<RepoPicker repos={repos} selected={[]} onChange={() => {}} />);
        expect(screen.getByRole('button', { name: /Repos/ })).toHaveTextContent('All repos');

        rerender(<RepoPicker repos={repos} selected={[1]} onChange={() => {}} />);
        expect(screen.getByRole('button', { name: /Repos/ })).toHaveTextContent(/^garge-app$/);

        rerender(<RepoPicker repos={repos} selected={[4, 3, 2, 1]} onChange={() => {}} />);
        // Names in list order, then the rest as a count.
        expect(screen.getByRole('button', { name: /Repos/ })).toHaveTextContent(/^garge-app, garge-api \+2$/);
    });

    it('never reads as all repos while a filter is on', () => {
        const { rerender } = render(<RepoPicker repos={[]} loading selected={[1, 2]} onChange={() => {}} />);
        expect(screen.getByRole('button', { name: /Repos/ })).toHaveTextContent(/^Loading$/);
        // IDs from the URL that match no listed repo still count.
        rerender(<RepoPicker repos={repos} selected={[98, 99]} onChange={() => {}} />);
        expect(screen.getByRole('button', { name: /Repos/ })).toHaveTextContent(/^2 repos$/);
        rerender(<RepoPicker repos={repos} selected={[1, 99]} onChange={() => {}} />);
        expect(screen.getByRole('button', { name: /Repos/ })).toHaveTextContent(/^garge-app \+1$/);
    });

    it('closes when focus leaves it', async () => {
        const user = userEvent.setup();
        render(
            <>
                <RepoPicker repos={repos} selected={[]} onChange={() => {}} />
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
        render(<RepoPicker repos={repos} selected={[2]} onChange={onChange} />);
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
            return <RepoPicker repos={repos} selected={ids} onChange={(next) => setTimeout(() => setIds(next), 200)} />;
        }
        render(<Slow />);
        await user.click(screen.getByRole('button', { name: /Repos/ }));
        await user.click(screen.getByRole('checkbox', { name: 'garge-api' }));
        expect(screen.getByRole('checkbox', { name: 'garge-api' })).toBeChecked();
        await waitFor(() => expect(screen.getByRole('button', { name: /Repos/ })).toHaveTextContent(/^garge-api$/));
        expect(screen.getByRole('checkbox', { name: 'garge-api' })).toBeChecked();
    });
});
