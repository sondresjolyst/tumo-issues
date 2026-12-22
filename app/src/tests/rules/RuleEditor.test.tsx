import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { RuleEditor } from '@/components/rules/RuleEditor';
import { createRule, updateRule } from '@/services/rules';
import { coded } from '../inbox/fixtures';
import { customerRule, options } from './fixtures';

vi.mock('@/services/rules', () => ({
    createRule: vi.fn(),
    updateRule: vi.fn(),
    deleteRule: vi.fn(),
}));

const noop = () => {};

describe('RuleEditor', () => {
    beforeEach(() => {
        vi.mocked(createRule).mockReset();
        vi.mocked(updateRule).mockReset();
    });

    it('new rule saves the trigger, conditions and actions', async () => {
        // No pause between keys, the form takes many fields.
        const user = userEvent.setup({ delay: null });
        vi.mocked(createRule).mockResolvedValue({ ...customerRule, id: 9 });
        const onSaved = vi.fn();
        render(<RuleEditor rule={null} options={options} onSaved={onSaved} onDeleted={noop} onCancel={noop} />);

        await user.type(screen.getByRole('textbox', { name: 'Name' }), 'Bot crashes');
        await user.selectOptions(screen.getByRole('combobox', { name: 'Trigger' }), 'A label is added');
        await user.type(within(screen.getByRole('group', { name: 'When' })).getByRole('combobox', { name: 'Label' }), 'bug');

        await user.click(screen.getByRole('button', { name: 'Add condition' }));
        await user.click(within(screen.getByRole('group', { name: 'Add condition' })).getByRole('button', { name: 'Author' }));
        await user.selectOptions(within(screen.getByRole('listitem', { name: 'Author' })).getByRole('combobox', { name: 'Author kind' }), 'A bot');
        await user.click(screen.getByRole('button', { name: 'Add condition' }));
        await user.click(within(screen.getByRole('group', { name: 'Add condition' })).getByRole('button', { name: 'Text' }));
        await user.type(within(screen.getByRole('listitem', { name: 'Text' })).getByRole('textbox', { name: 'Text' }), 'crash');

        const first = screen.getByRole('listitem', { name: 'Action 1' });
        await user.selectOptions(within(first).getByRole('combobox', { name: 'Action' }), 'Move to column');
        await user.selectOptions(within(first).getByRole('combobox', { name: 'Column' }), 'Next');
        await user.click(screen.getByRole('button', { name: 'Add action' }));
        const second = screen.getByRole('listitem', { name: 'Action 2' });
        await user.type(within(second).getByRole('combobox', { name: 'Label' }), 'customer');

        await user.click(screen.getByRole('button', { name: 'Save' }));

        expect(createRule).toHaveBeenCalledWith({
            name: 'Bot crashes',
            enabled: true,
            trigger: 'LabelAdded',
            triggerLabel: 'bug',
            conditions: { repositoryIds: [], author: 'Bot', labels: [], text: 'crash' },
            actions: [
                { kind: 'MoveToColumn', label: null, columnId: 2, savedReplyId: null },
                { kind: 'AddLabel', label: 'customer', columnId: null, savedReplyId: null },
            ],
        });
        expect(onSaved).toHaveBeenCalledWith(expect.objectContaining({ id: 9 }));
    });

    it('add action is disabled with a reason at five actions', () => {
        const five = { ...customerRule, actions: Array.from({ length: 5 }, () => customerRule.actions[0]) };
        render(<RuleEditor rule={five} options={options} onSaved={noop} onDeleted={noop} onCancel={noop} />);
        const add = screen.getByRole('button', { name: 'Add action' });
        expect(add).toBeDisabled();
        expect(add).toHaveAccessibleDescription('Five actions is the most');
    });

    it('a taken rule name shows the reason under the field', async () => {
        const user = userEvent.setup();
        vi.mocked(updateRule).mockRejectedValue(coded('ruleNameTaken'));
        render(<RuleEditor rule={customerRule} options={options} onSaved={noop} onDeleted={noop} onCancel={noop} />);
        const name = screen.getByRole('textbox', { name: 'Name' });
        await user.clear(name);
        await user.type(name, 'Triage bots');
        await user.click(screen.getByRole('button', { name: 'Save' }));

        expect(updateRule).toHaveBeenCalledWith(2, expect.objectContaining({ name: 'Triage bots' }));
        expect(await screen.findByText('Another rule has that name.')).toBeVisible();
        expect(name).toHaveAccessibleDescription('Another rule has that name.');
    });
});
