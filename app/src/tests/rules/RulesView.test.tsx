import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { RulesView } from '@/components/rules/RulesView';
import { getColumns } from '@/services/board';
import { getLabels } from '@/services/labels';
import { getRepos } from '@/services/repos';
import { getRuleRuns, getRules, setRuleEnabled } from '@/services/rules';
import { useRunnerStatus } from '@/services/runnerStatus';
import { getSavedReplies } from '@/services/savedReplies';
import type { RuleRun } from '@/services/types';
import { columns } from '../inbox/fixtures';
import { stubDialog } from '../settings/dialog';
import { builtIn, customerRule } from './fixtures';

vi.mock('@/services/rules', () => ({
    getRules: vi.fn(),
    getRuleRuns: vi.fn(),
    setRuleEnabled: vi.fn(),
    createRule: vi.fn(),
    updateRule: vi.fn(),
    deleteRule: vi.fn(),
}));
vi.mock('@/services/board', () => ({ getColumns: vi.fn() }));
vi.mock('@/services/labels', () => ({ getLabels: vi.fn() }));
vi.mock('@/services/repos', () => ({ getRepos: vi.fn() }));
vi.mock('@/services/savedReplies', () => ({ getSavedReplies: vi.fn() }));
vi.mock('@/services/runnerStatus', () => ({ useRunnerStatus: vi.fn() }));

const runnerStatus = (waitingForSignIn: number) => ({ status: { waitingForSignIn, activeBulkRuns: [] }, refresh: vi.fn() });
const BUILT_IN_REASON = 'Built-in rules cannot be changed';

describe('RulesView', () => {
    beforeAll(stubDialog);

    beforeEach(() => {
        vi.mocked(getRules).mockReset().mockResolvedValue([builtIn, customerRule]);
        vi.mocked(getRuleRuns).mockReset().mockResolvedValue([]);
        vi.mocked(setRuleEnabled).mockReset().mockResolvedValue(undefined);
        vi.mocked(getColumns).mockResolvedValue(columns);
        vi.mocked(getLabels).mockResolvedValue([]);
        vi.mocked(getRepos).mockResolvedValue({ totals: { open: 0, untriaged: 0, waitingOnReply: 0, repos: 0 }, rows: [] });
        vi.mocked(getSavedReplies).mockResolvedValue([]);
        vi.mocked(useRunnerStatus).mockReturnValue(runnerStatus(0));
    });

    it('built-in rule can only be switched on and off', async () => {
        const user = userEvent.setup();
        render(<RulesView />);
        await user.click(await screen.findByRole('button', { name: /Close when all linked PRs merge/ }));
        expect(screen.getByText('Built in · ran 2 times this week')).toBeVisible();

        const editor = screen.getByRole('region', { name: 'Edit rule' });
        for (const field of [within(editor).getByRole('textbox', { name: 'Name' }), within(editor).getByRole('combobox', { name: 'Trigger' })]) {
            expect(field).toBeDisabled();
            expect(field).toHaveAccessibleDescription(BUILT_IN_REASON);
        }
        for (const name of ['Delete rule', 'Save', 'Add condition']) {
            const button = within(editor).getByRole('button', { name });
            expect(button).toBeDisabled();
            expect(button).toHaveAccessibleDescription(BUILT_IN_REASON);
        }

        const toggle = screen.getByRole('switch', { name: 'Close when all linked PRs merge' });
        expect(toggle).toBeEnabled();
        await user.click(toggle);
        expect(setRuleEnabled).toHaveBeenCalledWith(1, false);
        expect(toggle).toHaveAttribute('aria-checked', 'false');
    });

    it('a second click during a pending switch sends nothing', async () => {
        const user = userEvent.setup();
        vi.mocked(setRuleEnabled).mockReturnValue(new Promise(() => {}));
        render(<RulesView />);
        const toggle = await screen.findByRole('switch', { name: 'Label customer issues' });
        await user.click(toggle);
        await user.click(toggle);
        expect(setRuleEnabled).toHaveBeenCalledTimes(1);
        expect(setRuleEnabled).toHaveBeenCalledWith(2, false);
        expect(toggle).toHaveAttribute('aria-checked', 'false');
        expect(toggle).toBeDisabled();
    });

    it('unsaved changes ask before another rule opens', async () => {
        const user = userEvent.setup();
        render(<RulesView />);
        await user.click(await screen.findByRole('button', { name: /Label customer issues/ }));
        const name = within(screen.getByRole('region', { name: 'Edit rule' })).getByRole('textbox', { name: 'Name' });
        await user.type(name, ' now');
        await user.click(screen.getByRole('button', { name: /Close when all linked PRs merge/ }));

        const dialog = screen.getByRole('dialog', { name: 'Discard changes?' });
        expect(name).toHaveValue('Label customer issues now');
        await user.click(within(dialog).getByRole('button', { name: 'Discard changes' }));
        expect(within(screen.getByRole('region', { name: 'Edit rule' })).getByRole('textbox', { name: 'Name' })).toHaveValue(
            'Close when all linked PRs merge',
        );
    });

    it('waiting actions show a notice with sign-in', async () => {
        vi.mocked(useRunnerStatus).mockReturnValue(runnerStatus(3));
        const { rerender } = render(<RulesView />);
        expect(await screen.findByText('3 rule actions wait for GitHub. Sign in again to run them.')).toBeVisible();
        expect(screen.getByRole('link', { name: 'Sign in with GitHub' })).toHaveAttribute('href', '/login?returnTo=%2Frules');

        vi.mocked(useRunnerStatus).mockReturnValue(runnerStatus(1));
        rerender(<RulesView />);
        expect(screen.getByText('1 rule action waits for GitHub. Sign in again to run it.')).toBeVisible();
    });

    it('runs list each step with its outcome', async () => {
        const runs: RuleRun[] = [
            {
                id: 1,
                repoName: 'garge-app',
                number: 212,
                issueId: 10,
                firedAt: new Date(Date.now() - 14 * 60_000).toISOString(),
                steps: [
                    { kind: 'AddLabel', value: 'customer', status: 'Done', code: null, valueIsComment: false },
                    { kind: 'MoveToColumn', value: 'Inbox', status: 'Done', code: null, valueIsComment: false },
                ],
            },
            {
                id: 2,
                repoName: 'garge-app',
                number: 213,
                issueId: 11,
                firedAt: new Date(Date.now() - 3 * 3_600_000).toISOString(),
                steps: [
                    { kind: 'AddLabel', value: 'customer', status: 'Waiting', code: null, valueIsComment: false },
                    { kind: 'PostSavedReply', value: 'Thanks', status: 'Failed', code: 'githubRejected', valueIsComment: false },
                ],
            },
            {
                id: 3,
                repoName: 'garge-app',
                number: 214,
                issueId: 12,
                firedAt: new Date(Date.now() - 5 * 3_600_000).toISOString(),
                steps: [{ kind: 'PostSavedReply', value: 'Closed by #12', status: 'Done', code: null, valueIsComment: true }],
            },
        ];
        vi.mocked(getRuleRuns).mockResolvedValue(runs);
        const user = userEvent.setup();
        render(<RulesView />);
        await user.click(await screen.findByRole('button', { name: /Label customer issues/ }));

        const list = await screen.findByRole('list', { name: 'Recent runs' });
        expect(getRuleRuns).toHaveBeenLastCalledWith(2);
        const [done, mixed, comment] = within(list).getAllByRole('listitem');
        expect(done).toHaveTextContent('garge-app #212 · added customer, moved to Inbox');
        expect(done).toHaveTextContent('14 min ago');
        expect(mixed).toHaveTextContent('garge-app #213 · add customer waits for sign-in, reply with Thanks failed: GitHub rejected the change.');
        expect(comment).toHaveTextContent('garge-app #214 · commented "Closed by #12"');
    });

    it('a rule without runs says so', async () => {
        render(<RulesView />);
        expect(await screen.findByText('No runs yet.')).toBeVisible();
    });
});
