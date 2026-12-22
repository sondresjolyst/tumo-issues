import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { ColumnSettings } from '@/components/settings/ColumnSettings';
import { createColumn, deleteColumn, getColumns, renameColumn, reorderColumns } from '@/services/board';
import { getRules } from '@/services/rules';
import { coded, columns } from '../inbox/fixtures';
import { builtIn, customerRule } from '../rules/fixtures';
import { stubDialog } from './dialog';

vi.mock('@/services/board', () => ({
    getColumns: vi.fn(),
    createColumn: vi.fn(),
    renameColumn: vi.fn(),
    reorderColumns: vi.fn(),
    deleteColumn: vi.fn(),
}));
vi.mock('@/services/rules', async (original) => ({ ...(await original<typeof import('@/services/rules')>()), getRules: vi.fn() }));

const row = (name: string) => screen.getByRole('listitem', { name });

describe('ColumnSettings', () => {
    beforeAll(stubDialog);

    beforeEach(() => {
        vi.mocked(getColumns).mockReset().mockResolvedValue(columns);
        vi.mocked(createColumn).mockReset();
        vi.mocked(renameColumn).mockReset();
        vi.mocked(reorderColumns).mockReset();
        vi.mocked(deleteColumn).mockReset();
        vi.mocked(getRules).mockReset().mockResolvedValue([builtIn]);
    });

    it('column used by a rule cannot be deleted and says why', async () => {
        const user = userEvent.setup();
        vi.mocked(getRules).mockResolvedValue([builtIn, { ...customerRule, actions: [{ kind: 'MoveToColumn', label: null, columnId: 2, savedReplyId: null }] }]);
        render(<ColumnSettings />);
        const nextDelete = within(await screen.findByRole('listitem', { name: 'Next' })).getByRole('button', { name: 'Delete' });
        expect(nextDelete).toBeDisabled();
        expect(nextDelete).toHaveAccessibleDescription('Used by the rule Label customer issues');

        // A rule saved after the page loaded: the refusal names it.
        vi.mocked(deleteColumn).mockRejectedValue(Object.assign(coded('columnInRule'), { rule: 'Triage bots' }));
        await user.click(within(row('Doing')).getByRole('button', { name: 'Delete' }));
        await user.click(within(screen.getByRole('dialog', { name: 'Delete the Doing column' })).getByRole('button', { name: 'Delete column' }));
        const doingDelete = within(row('Doing')).getByRole('button', { name: 'Delete' });
        expect(doingDelete).toBeDisabled();
        expect(doingDelete).toHaveAccessibleDescription('Used by the rule Triage bots');
    });

    it('inbox and done cannot be deleted and say why', async () => {
        render(<ColumnSettings />);
        const inboxDelete = within(await screen.findByRole('listitem', { name: 'Inbox' })).getByRole('button', { name: 'Delete' });
        expect(inboxDelete).toBeDisabled();
        expect(inboxDelete).toHaveAccessibleDescription('New issues land here');
        const doneDelete = within(row('Done')).getByRole('button', { name: 'Delete' });
        expect(doneDelete).toBeDisabled();
        expect(doneDelete).toHaveAccessibleDescription('Closed issues land here');
        expect(within(row('Next')).getByRole('button', { name: 'Delete' })).toBeEnabled();
    });

    it('deleting a column asks where its cards go', async () => {
        const user = userEvent.setup();
        vi.mocked(deleteColumn).mockResolvedValue(undefined);
        render(<ColumnSettings />);
        await user.click(within(await screen.findByRole('listitem', { name: 'Doing' })).getByRole('button', { name: 'Delete' }));

        const dialog = screen.getByRole('dialog', { name: 'Delete the Doing column' });
        const target = within(dialog).getByRole('combobox', { name: 'Move its cards to' });
        expect(within(target).queryByRole('option', { name: 'Doing' })).toBeNull();
        await user.selectOptions(target, 'Next');
        await user.click(within(dialog).getByRole('button', { name: 'Delete column' }));

        expect(deleteColumn).toHaveBeenCalledWith(3, 2);
        expect(getColumns).toHaveBeenCalledTimes(2);
    });

    it('a board conflict on delete keeps the dialog open with a retry message', async () => {
        const user = userEvent.setup();
        vi.mocked(deleteColumn).mockRejectedValue(coded('boardConflict'));
        render(<ColumnSettings />);
        await user.click(within(await screen.findByRole('listitem', { name: 'Doing' })).getByRole('button', { name: 'Delete' }));
        const dialog = screen.getByRole('dialog', { name: 'Delete the Doing column' });
        await user.click(within(dialog).getByRole('button', { name: 'Delete column' }));

        expect(await within(dialog).findByText('A card changed while the column was being deleted. Delete it again.')).toBeVisible();
        expect(within(dialog).getByRole('button', { name: 'Delete column' })).toBeEnabled();
    });

    it('a taken column name shows the reason under the field', async () => {
        const user = userEvent.setup();
        vi.mocked(renameColumn).mockRejectedValue(coded('columnNameTaken'));
        render(<ColumnSettings />);
        const field = await screen.findByRole('textbox', { name: 'Name of Doing' });
        await user.clear(field);
        await user.type(field, 'next{Enter}');

        expect(renameColumn).toHaveBeenCalledWith(3, 'next');
        expect(await screen.findByText('Another column has that name.')).toBeVisible();
        expect(field).toHaveAccessibleDescription('Another column has that name.');
        expect(field).toHaveValue('next');
    });

    it('add column is disabled with the reason at twelve columns', async () => {
        const twelve = Array.from({ length: 12 }, (_, i) => ({ ...columns[1], id: i + 1, name: `C${i + 1}`, position: i }));
        vi.mocked(getColumns).mockResolvedValue(twelve);
        render(<ColumnSettings />);
        const add = await screen.findByRole('button', { name: 'Add column' });
        expect(add).toBeDisabled();
        expect(add).toHaveAccessibleDescription('Twelve columns is the most');
    });

    it('move down sends the new order', async () => {
        const user = userEvent.setup();
        const swapped = [columns[0], columns[2], columns[1], columns[3]];
        vi.mocked(reorderColumns).mockResolvedValue(swapped);
        render(<ColumnSettings />);
        await user.click(within(await screen.findByRole('listitem', { name: 'Next' })).getByRole('button', { name: 'Move down' }));

        expect(reorderColumns).toHaveBeenCalledWith([1, 3, 2, 4]);
        const names = screen.getAllByRole('listitem').map((li) => li.getAttribute('aria-label'));
        expect(names).toEqual(['Inbox', 'Doing', 'Next', 'Done']);
    });
});
