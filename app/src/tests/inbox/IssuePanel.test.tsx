import { useRef, useState } from 'react';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { IssuePanel, WRITES_POLL_MS, WRITES_SLOW_POLL_MS } from '@/components/inbox/IssuePanel';
import { useOutsideClose } from '@/lib/useOutsideClose';
import { changeIssueLabels, getIssue, getPanelWrites, postComment, savePlan, setIssueState } from '@/services/issues';
import { getRepoLabels } from '@/services/repos';
import { getColumns } from '@/services/board';
import { getSavedReplies } from '@/services/savedReplies';
import type { IssueAction, IssueComment, PanelWrite, Plan } from '@/services/types';
import { coded, columns, issue } from './fixtures';

vi.mock('@/services/issues', () => ({
    getIssue: vi.fn(),
    getPanelWrites: vi.fn(),
    savePlan: vi.fn(),
    postComment: vi.fn(),
    setIssueState: vi.fn(),
    changeIssueLabels: vi.fn(),
}));
vi.mock('@/services/repos', () => ({ getRepos: vi.fn(), getRepoLabels: vi.fn() }));
vi.mock('@/services/board', () => ({ getColumns: vi.fn() }));
vi.mock('@/services/savedReplies', () => ({ getSavedReplies: vi.fn() }));

function Harness() {
    const [signInNeeded, setSignInNeeded] = useState(false);
    return (
        <IssuePanel
            issueId={11}
            signInHref="/login?returnTo=%2F%3Fissue%3D11"
            githubSignInNeeded={signInNeeded}
            onGitHubSignInNeeded={() => setSignInNeeded(true)}
            onClose={() => {}}
        />
    );
}

const plan: Plan = { columnId: 1, previousColumnId: null, priority: 'Normal', note: null, rank: 'a' };

const ownComment = (id: number, body: string): IssueComment => ({
    id,
    authorLogin: 'sondresjolyst',
    authorIsBot: false,
    body,
    createdAt: new Date().toISOString(),
});
const write = (change: Partial<PanelWrite>): PanelWrite => ({
    id: 70,
    kind: 'Comment',
    value: 'On it.',
    status: 'queued',
    code: null,
    createdAt: new Date().toISOString(),
    ...change,
});
const withComment = (comment: IssueComment): IssueAction => ({ status: 'done', issue: issue({ comments: [comment] }) });

describe('IssuePanel', () => {
    beforeEach(() => {
        sessionStorage.clear();
        vi.mocked(getIssue).mockReset().mockResolvedValue(issue());
        vi.mocked(getPanelWrites).mockReset().mockResolvedValue([]);
        vi.mocked(getColumns).mockReset().mockResolvedValue(columns);
        vi.mocked(getSavedReplies).mockReset().mockResolvedValue([
            { id: 1, title: 'Thanks', body: 'Thanks for the report.', updatedAt: '2026-12-01T00:00:00Z' },
            { id: 2, title: 'Need logs', body: 'Can you send the logs?', updatedAt: '2026-12-01T00:00:00Z' },
        ]);
        vi.mocked(savePlan).mockReset();
        vi.mocked(postComment).mockReset();
        vi.mocked(setIssueState).mockReset();
        vi.mocked(changeIssueLabels).mockReset();
        vi.mocked(getRepoLabels).mockReset().mockResolvedValue([
            { name: 'bug', color: 'd73a4a' },
            { name: 'customer', color: '5319e7' },
        ]);
    });

    it('shows the issue with defaults when it has no plan', async () => {
        render(<Harness />);
        const panel = await screen.findByRole('region', { name: 'Issue garge-app #212' });
        expect(within(panel).getByRole('link', { name: 'Open on GitHub' })).toHaveAttribute(
            'href',
            'https://github.com/sondresjolyst/garge-app/issues/212',
        );
        expect(within(panel).getByRole('combobox', { name: 'Column' })).toHaveDisplayValue('Inbox');
        expect(within(panel).getByRole('combobox', { name: 'Priority' })).toHaveValue('Normal');
        // The body is Markdown.
        expect(within(panel).getByText('3.2.0').tagName).toBe('STRONG');
        expect(within(panel).getByRole('combobox', { name: 'Saved reply' })).toBeInTheDocument();
    });

    it('panel lists the board columns from the api', async () => {
        const user = userEvent.setup();
        vi.mocked(getColumns).mockResolvedValue([
            { id: 2, name: 'Next', role: 'None', position: 0, cardCount: 0 },
            { id: 1, name: 'Triage', role: 'Inbox', position: 1, cardCount: 3 },
            { id: 4, name: 'Shipped', role: 'Done', position: 2, cardCount: 1 },
        ]);
        vi.mocked(savePlan).mockResolvedValue({ ...plan, columnId: 4 });
        render(<Harness />);
        const select = await screen.findByRole('combobox', { name: 'Column' });
        await waitFor(() => expect(select).toBeEnabled());

        expect(within(select).getAllByRole('option').map((o) => o.textContent)).toEqual(['Next', 'Triage', 'Shipped']);
        // With no plan yet the issue sits in the column with the Inbox role, whatever it is called.
        expect(select).toHaveDisplayValue('Triage');
        await user.selectOptions(select, 'Shipped');
        expect(savePlan).toHaveBeenCalledWith(11, { columnId: 4, priority: 'Normal', note: null });
    });

    it('plan stays disabled with a reason when the columns cannot load', async () => {
        vi.mocked(getColumns).mockRejectedValue(new Error('Could not load the columns.'));
        render(<Harness />);
        const select = await screen.findByRole('combobox', { name: 'Column' });

        await waitFor(() => expect(select).toHaveAccessibleDescription('Could not load the columns.'));
        expect(select).toBeDisabled();
        expect(screen.getByRole('combobox', { name: 'Priority' })).toBeDisabled();
    });

    it('panel shows the sign-in prompt when github needs a new sign-in', async () => {
        const user = userEvent.setup();
        vi.mocked(postComment).mockRejectedValue(coded('githubSignInNeeded'));
        render(<Harness />);
        await user.type(await screen.findByRole('textbox', { name: 'Reply on GitHub' }), 'Thanks, looking into it.');
        await user.click(screen.getByRole('button', { name: 'Comment' }));

        const alert = await screen.findByRole('alert');
        expect(alert).toHaveTextContent('Sign in again to act on GitHub');
        expect(within(alert).getByRole('link', { name: 'Sign in' })).toHaveAttribute('href', '/login?returnTo=%2F%3Fissue%3D11');
        for (const name of ['Comment', 'Close issue', 'Edit labels']) {
            const button = screen.getByRole('button', { name });
            expect(button).toBeDisabled();
            expect(button).toHaveAccessibleDescription(/Sign in again to act on GitHub/);
        }
        // The reply stays so it is not lost.
        expect(screen.getByRole('textbox', { name: 'Reply on GitHub' })).toHaveValue('Thanks, looking into it.');
    });

    it('private note saves on blur', async () => {
        const user = userEvent.setup();
        vi.mocked(savePlan).mockResolvedValue({ ...plan, note: 'Check the MQTT reconnect' });
        render(<Harness />);
        const note = await screen.findByRole('textbox', { name: 'Private note' });
        await waitFor(() => expect(note).toBeEnabled());
        expect(note).toHaveAccessibleDescription('Only you see this. It never goes to GitHub.');

        // Leaving it unchanged saves nothing.
        await user.click(note);
        await user.tab();
        expect(savePlan).not.toHaveBeenCalled();

        await user.type(note, 'Check the MQTT reconnect');
        expect(savePlan).not.toHaveBeenCalled();
        await user.tab();
        expect(savePlan).toHaveBeenCalledWith(11, { columnId: 1, priority: 'Normal', note: 'Check the MQTT reconnect' });
    });

    it('a note saved on blur and a column changed right after both stick', async () => {
        const user = userEvent.setup();
        const answers: ((p: Plan) => void)[] = [];
        vi.mocked(savePlan).mockImplementation(
            () =>
                new Promise((resolve) => {
                    answers.push(resolve);
                }),
        );
        render(<Harness />);
        // The plan controls stay disabled until the columns load, which can come after the panel.
        const note = await screen.findByRole('textbox', { name: 'Private note' });
        await waitFor(() => expect(note).toBeEnabled());
        await user.type(note, 'Ask for logs');
        // Choosing the column blurs the note, so its save starts first.
        await user.selectOptions(screen.getByRole('combobox', { name: 'Column' }), 'Next');
        expect(savePlan).toHaveBeenCalledTimes(1);
        expect(savePlan).toHaveBeenLastCalledWith(11, { columnId: 1, priority: 'Normal', note: 'Ask for logs' });

        answers[0]({ ...plan, note: 'Ask for logs' });
        await waitFor(() => expect(savePlan).toHaveBeenCalledTimes(2));
        expect(savePlan).toHaveBeenLastCalledWith(11, { columnId: 2, priority: 'Normal', note: 'Ask for logs' });
        // The older answer never puts the old column back.
        expect(screen.getByRole('combobox', { name: 'Column' })).toHaveDisplayValue('Next');

        answers[1]({ ...plan, columnId: 2, note: 'Ask for logs' });
        await waitFor(() => expect(screen.getByRole('combobox', { name: 'Column' })).toHaveDisplayValue('Next'));
        expect(savePlan).toHaveBeenCalledTimes(2);
    });

    it('an unsent reply is kept for the sign-in round trip and cleared once posted', async () => {
        const user = userEvent.setup();
        const first = render(<Harness />);
        await user.type(await screen.findByRole('textbox', { name: 'Reply on GitHub' }), 'Half written');
        first.unmount();

        render(<Harness />);
        const reply = await screen.findByRole('textbox', { name: 'Reply on GitHub' });
        expect(reply).toHaveValue('Half written');

        vi.mocked(postComment).mockResolvedValue(withComment(ownComment(901, 'Half written')));
        await user.click(screen.getByRole('button', { name: 'Comment' }));
        await waitFor(() => expect(reply).toHaveValue(''));
        expect(sessionStorage.length).toBe(0);
    });

    it('saved reply fills an empty reply box', async () => {
        const user = userEvent.setup();
        render(<Harness />);
        const picker = await screen.findByRole('combobox', { name: 'Saved reply' });
        await waitFor(() => expect(picker).toBeEnabled());
        await user.selectOptions(picker, 'Thanks');

        const reply = screen.getByRole('textbox', { name: 'Reply on GitHub' });
        expect(reply).toHaveValue('Thanks for the report.');
        expect(reply).toHaveFocus();
        expect(picker).toHaveValue('');
        expect(sessionStorage.length).toBe(1);
    });

    it('saved reply appends after existing text', async () => {
        const user = userEvent.setup();
        render(<Harness />);
        const reply = await screen.findByRole('textbox', { name: 'Reply on GitHub' });
        await user.type(reply, 'Hi there');
        const picker = screen.getByRole('combobox', { name: 'Saved reply' });
        await waitFor(() => expect(picker).toBeEnabled());
        await user.selectOptions(picker, 'Need logs');

        expect(reply).toHaveValue('Hi there\n\nCan you send the logs?');
        expect(JSON.stringify(Object.values(sessionStorage))).toContain('Can you send the logs?');
    });

    it('saved reply picker says where to add replies when there are none', async () => {
        vi.mocked(getSavedReplies).mockResolvedValue([]);
        render(<Harness />);
        const picker = await screen.findByRole('combobox', { name: 'Saved reply' });
        await waitFor(() => expect(picker).toHaveAccessibleDescription('Add saved replies in Settings'));
        expect(picker).toBeDisabled();
        expect(screen.getByRole('link', { name: 'Settings' })).toHaveAttribute('href', '/settings');
    });

    it('saved reply stays usable while github needs a new sign-in', async () => {
        const user = userEvent.setup();
        vi.mocked(postComment).mockRejectedValue(coded('githubSignInNeeded'));
        render(<Harness />);
        await user.type(await screen.findByRole('textbox', { name: 'Reply on GitHub' }), 'x');
        await user.click(screen.getByRole('button', { name: 'Comment' }));
        await screen.findByText('Sign in again to act on GitHub');
        expect(screen.getByRole('combobox', { name: 'Saved reply' })).toBeEnabled();
    });

    it('a failed save falls back to the plan the server holds', async () => {
        const user = userEvent.setup();
        let answerFirst: (p: Plan) => void = () => {};
        vi.mocked(savePlan)
            .mockReturnValueOnce(
                new Promise((resolve) => {
                    answerFirst = resolve;
                }),
            )
            .mockRejectedValueOnce(coded('githubUnavailable'));
        render(<Harness />);
        const priority = await screen.findByRole('combobox', { name: 'Priority' });
        await waitFor(() => expect(priority).toBeEnabled());
        await user.selectOptions(priority, 'High');
        await user.selectOptions(screen.getByRole('combobox', { name: 'Column' }), 'Next');

        answerFirst({ ...plan, priority: 'High' });
        await waitFor(() => expect(savePlan).toHaveBeenCalledTimes(2));
        expect(await screen.findByRole('alert')).toBeInTheDocument();
        expect(screen.getByRole('combobox', { name: 'Priority' })).toHaveValue('High');
        expect(screen.getByRole('combobox', { name: 'Column' })).toHaveDisplayValue('Inbox');
    });

    it('a plan conflict reloads the issue and saves once more', async () => {
        const user = userEvent.setup();
        vi.mocked(savePlan).mockRejectedValueOnce(coded('planConflict')).mockResolvedValueOnce({ ...plan, priority: 'High' });
        render(<Harness />);
        const priority = await screen.findByRole('combobox', { name: 'Priority' });
        await waitFor(() => expect(priority).toBeEnabled());
        await user.selectOptions(priority, 'High');

        await waitFor(() => expect(savePlan).toHaveBeenCalledTimes(2));
        expect(getIssue).toHaveBeenCalledTimes(2);
        expect(savePlan).toHaveBeenLastCalledWith(11, { columnId: 1, priority: 'High', note: null });
        await waitFor(() => expect(screen.getByRole('combobox', { name: 'Priority' })).toHaveValue('High'));
        expect(screen.queryByRole('alert')).toBeNull();
    });

    it('comment posts and appears in the thread', async () => {
        const user = userEvent.setup();
        let answer: (a: IssueAction) => void = () => {};
        vi.mocked(postComment).mockReturnValue(
            new Promise((resolve) => {
                answer = resolve;
            }),
        );
        render(<Harness />);
        const reply = await screen.findByRole('textbox', { name: 'Reply on GitHub' });
        await user.type(reply, 'Fixed in **3.2.1**.');
        await user.click(screen.getByRole('button', { name: 'Comment' }));

        expect(postComment).toHaveBeenCalledWith(11, 'Fixed in **3.2.1**.');
        // Nothing shows in the thread until GitHub has answered.
        expect(screen.getByRole('button', { name: 'Posting...' })).toBeDisabled();
        expect(screen.queryByText('3.2.1')).toBeNull();

        answer(withComment(ownComment(900, 'Fixed in **3.2.1**.')));
        const thread = await screen.findByRole('list', { name: 'Comments' });
        expect(within(thread).getByText('3.2.1').tagName).toBe('STRONG');
        expect(within(thread).getByText('sondresjolyst')).toBeInTheDocument();
        expect(reply).toHaveValue('');
    });

    it('close shows the answer from github, not a guess', async () => {
        const user = userEvent.setup();
        let answer: (a: IssueAction) => void = () => {};
        vi.mocked(setIssueState).mockReturnValue(
            new Promise((resolve) => {
                answer = resolve;
            }),
        );
        render(<Harness />);
        await user.click(await screen.findByRole('button', { name: 'Close issue' }));
        expect(setIssueState).toHaveBeenCalledWith(11, 'Closed');
        expect(screen.getByRole('button', { name: 'Closing...' })).toBeDisabled();
        expect(screen.getByText('Open', { selector: 'span' })).toBeInTheDocument();

        answer({ status: 'done', issue: issue({ state: 'Closed', plan: { ...plan, columnId: 4, previousColumnId: 1 } }) });
        expect(await screen.findByRole('button', { name: 'Reopen issue' })).toBeEnabled();
        expect(screen.getByText('Closed', { selector: 'span' })).toBeInTheDocument();
        expect(screen.getByRole('combobox', { name: 'Column' })).toHaveDisplayValue('Done');
    });

    it('a comment the older API answers with appears in the thread', async () => {
        const user = userEvent.setup();
        vi.mocked(postComment).mockResolvedValue({ status: 'posted', comment: ownComment(902, 'Sent the old way.') });
        render(<Harness />);
        const reply = await screen.findByRole('textbox', { name: 'Reply on GitHub' });
        await user.type(reply, 'Sent the old way.');
        await user.click(screen.getByRole('button', { name: 'Comment' }));

        expect(await screen.findByRole('list', { name: 'Comments' })).toHaveTextContent('Sent the old way.');
        expect(reply).toHaveValue('');
    });

    it('a comment that waits keeps its draft until it reaches GitHub', async () => {
        vi.useFakeTimers({ shouldAdvanceTime: true });
        try {
            const user = userEvent.setup({ advanceTimers: vi.advanceTimersByTime });
            vi.mocked(postComment).mockResolvedValue({ status: 'queued' });
            render(<Harness />);
            const reply = await screen.findByRole('textbox', { name: 'Reply on GitHub' });
            await user.type(reply, 'On it.');
            vi.mocked(getPanelWrites).mockResolvedValue([write({})]);
            await user.click(screen.getByRole('button', { name: 'Comment' }));

            const changes = await screen.findByRole('list', { name: 'Recent changes to GitHub' });
            expect(changes).toHaveTextContent('Comment: On it.');
            expect(changes).toHaveTextContent('Waiting to go to GitHub. It goes out by itself.');
            expect(reply).toHaveValue('On it.');
            expect(JSON.stringify(Object.values(sessionStorage))).toContain('On it.');

            // The runner sends it, so the next look finds it gone and the issue shows the comment.
            vi.mocked(getPanelWrites).mockResolvedValue([]);
            vi.mocked(getIssue).mockResolvedValue(issue({ comments: [ownComment(904, 'On it.')] }));
            await vi.advanceTimersByTimeAsync(WRITES_POLL_MS);

            expect(await screen.findByRole('list', { name: 'Comments' })).toHaveTextContent('On it.');
            expect(reply).toHaveValue('');
            expect(screen.queryByRole('list', { name: 'Recent changes to GitHub' })).toBeNull();
        } finally {
            vi.useRealTimers();
        }
    });

    it('a comment posted a moment ago says so and clears the reply', async () => {
        const user = userEvent.setup();
        vi.mocked(postComment).mockResolvedValue({ status: 'alreadyPosted', issue: issue({ comments: [ownComment(903, 'On it.')] }) });
        render(<Harness />);
        const reply = await screen.findByRole('textbox', { name: 'Reply on GitHub' });
        await user.type(reply, 'On it.');
        await user.click(screen.getByRole('button', { name: 'Comment' }));

        expect(await screen.findByRole('status')).toHaveTextContent('You posted this comment a moment ago.');
        expect(reply).toHaveValue('');
        expect(screen.getByRole('list', { name: 'Comments' })).toHaveTextContent('On it.');
    });

    it('a change that went out without the issue loads the issue again', async () => {
        const user = userEvent.setup();
        vi.mocked(setIssueState).mockResolvedValue({ status: 'sent' });
        render(<Harness />);
        const close = await screen.findByRole('button', { name: 'Close issue' });
        vi.mocked(getIssue).mockResolvedValue(issue({ state: 'Closed' }));
        await user.click(close);

        expect(await screen.findByRole('button', { name: 'Reopen issue' })).toBeInTheDocument();
        expect(getIssue).toHaveBeenCalledTimes(2);
    });

    it('a comment that reached GitHub before the panel opened clears its draft once', async () => {
        const first = render(<Harness />);
        await userEvent.setup().type(await screen.findByRole('textbox', { name: 'Reply on GitHub' }), 'On it.');
        first.unmount();
        vi.mocked(getPanelWrites).mockResolvedValue([write({ status: 'done' })]);
        vi.mocked(getIssue).mockResolvedValue(issue({ comments: [ownComment(905, 'On it.')] }));

        render(<Harness />);

        await waitFor(() => expect(screen.getByRole('textbox', { name: 'Reply on GitHub' })).toHaveValue(''));
        expect(screen.getByRole('list', { name: 'Comments' })).toHaveTextContent('On it.');
        expect(screen.queryByRole('list', { name: 'Recent changes to GitHub' })).toBeNull();
    });

    it('a change that waits for a sign-in asks for the sign-in and keeps the issue as shown', async () => {
        const user = userEvent.setup();
        vi.mocked(setIssueState).mockResolvedValue({ status: 'waitingForSignIn' });
        render(<Harness />);
        const close = await screen.findByRole('button', { name: 'Close issue' });
        vi.mocked(getPanelWrites).mockResolvedValue([write({ kind: 'Close', value: null, status: 'waitingForSignIn' })]);
        await user.click(close);

        expect(await screen.findByRole('list', { name: 'Recent changes to GitHub' })).toHaveTextContent('Close issue');
        expect(screen.getByRole('alert')).toHaveTextContent('Sign in again to act on GitHub');
        expect(screen.getByText('Open', { selector: 'span' })).toBeInTheDocument();
    });

    it('a failed change shows why and sends it again', async () => {
        const user = userEvent.setup();
        vi.mocked(getPanelWrites).mockResolvedValue([write({ kind: 'Close', value: null, status: 'failed', code: 'githubForbidden' })]);
        vi.mocked(setIssueState).mockResolvedValue({ status: 'done', issue: issue({ state: 'Closed' }) });
        render(<Harness />);

        const changes = await screen.findByRole('list', { name: 'Recent changes to GitHub' });
        expect(changes).toHaveTextContent('Close issue');
        expect(changes).toHaveTextContent('GitHub does not allow this for your account.');
        vi.mocked(getPanelWrites).mockResolvedValue([]);
        await user.click(within(changes).getByRole('button', { name: 'Try again' }));

        expect(setIssueState).toHaveBeenCalledWith(11, 'Closed');
        expect(await screen.findByRole('button', { name: 'Reopen issue' })).toBeInTheDocument();
        await waitFor(() => expect(screen.queryByRole('list', { name: 'Recent changes to GitHub' })).toBeNull());
    });

    it('a comment that may have posted goes back in the reply box instead of out again', async () => {
        const user = userEvent.setup();
        vi.mocked(getPanelWrites).mockResolvedValue([write({ status: 'failed', code: 'commentMayHavePosted', value: 'Fixed in 3.2.1.' })]);
        render(<Harness />);

        const changes = await screen.findByRole('list', { name: 'Recent changes to GitHub' });
        expect(changes).toHaveTextContent('The comment may have posted, so check GitHub. The same text can go again in 10 minutes. An edited comment goes now.');
        expect(within(changes).queryByRole('button', { name: 'Try again' })).toBeNull();
        await user.click(within(changes).getByRole('button', { name: 'Put back in the reply box' }));

        expect(screen.getByRole('textbox', { name: 'Reply on GitHub' })).toHaveValue('Fixed in 3.2.1.');
        expect(postComment).not.toHaveBeenCalled();
    });

    it('the label editor shows a label still on the way and saves only what the owner toggled', async () => {
        const user = userEvent.setup();
        vi.mocked(getPanelWrites).mockResolvedValue([write({ kind: 'AddLabel', value: 'customer', status: 'waitingForSignIn' })]);
        vi.mocked(changeIssueLabels).mockResolvedValue({ status: 'queued' });
        render(<Harness />);
        await screen.findByRole('list', { name: 'Recent changes to GitHub' });

        await user.click(screen.getByRole('button', { name: 'Edit labels' }));
        expect(await screen.findByRole('checkbox', { name: 'customer' })).toBeChecked();
        await user.click(screen.getByRole('checkbox', { name: 'bug' }));
        await user.click(screen.getByRole('button', { name: 'Save labels' }));

        expect(changeIssueLabels).toHaveBeenCalledWith(11, [], ['bug']);
    });

    it('a failed label change goes again as that one change', async () => {
        const user = userEvent.setup();
        vi.mocked(getPanelWrites).mockResolvedValue([write({ kind: 'RemoveLabel', value: 'bug', status: 'failed', code: 'githubUnavailable' })]);
        vi.mocked(changeIssueLabels).mockResolvedValue({ status: 'queued' });
        render(<Harness />);

        const changes = await screen.findByRole('list', { name: 'Recent changes to GitHub' });
        await user.click(within(changes).getByRole('button', { name: 'Try again' }));

        expect(changeIssueLabels).toHaveBeenCalledWith(11, [], ['bug']);
    });

    it('while a change is on the way the panel looks again only while the tab shows', async () => {
        vi.useFakeTimers({ shouldAdvanceTime: true });
        const hidden = vi.spyOn(Document.prototype, 'visibilityState', 'get');
        try {
            vi.mocked(getPanelWrites).mockResolvedValue([write({})]);
            render(<Harness />);
            await screen.findByRole('list', { name: 'Recent changes to GitHub' });
            const looks = () => vi.mocked(getPanelWrites).mock.calls.length;

            hidden.mockReturnValue('hidden');
            const before = looks();
            await vi.advanceTimersByTimeAsync(WRITES_POLL_MS * 3);
            expect(looks()).toBe(before);

            hidden.mockReturnValue('visible');
            await vi.advanceTimersByTimeAsync(WRITES_POLL_MS);
            expect(looks()).toBe(before + 1);

            // After a minute it looks less often.
            await vi.advanceTimersByTimeAsync(60000 + WRITES_SLOW_POLL_MS);
            const slow = looks();
            await vi.advanceTimersByTimeAsync(WRITES_SLOW_POLL_MS);
            expect(looks() - slow).toBe(1);
        } finally {
            hidden.mockRestore();
            vi.useRealTimers();
        }
    });

    it('edits labels', async () => {
        const user = userEvent.setup();
        vi.mocked(changeIssueLabels).mockResolvedValue({
            status: 'done',
            issue: issue({ labels: [{ name: 'bug', color: 'd73a4a' }, { name: 'customer', color: '5319e7' }] }),
        });
        render(<Harness />);
        await user.click(await screen.findByRole('button', { name: 'Edit labels' }));
        expect(getRepoLabels).toHaveBeenCalledWith(1);
        await user.click(await screen.findByRole('checkbox', { name: 'customer' }));
        await user.click(screen.getByRole('button', { name: 'Save labels' }));
        expect(changeIssueLabels).toHaveBeenCalledWith(11, ['customer'], []);
        await waitFor(() => expect(screen.queryByRole('checkbox', { name: 'customer' })).toBeNull());
        expect(screen.getByText('customer')).toBeInTheDocument();
    });

    it('a click outside the panel leaves the open label picker and its picks alone', async () => {
        const user = userEvent.setup();
        const onClose = vi.fn();
        function Page() {
            const panelRef = useRef<HTMLElement>(null);
            useOutsideClose(true, panelRef, onClose);
            return (
                <main>
                    <p>Empty space</p>
                    <IssuePanel ref={panelRef} issueId={11} signInHref="/login" githubSignInNeeded={false} onGitHubSignInNeeded={() => {}} onClose={onClose} />
                </main>
            );
        }
        render(<Page />);
        await user.click(await screen.findByRole('button', { name: 'Edit labels' }));
        await user.click(await screen.findByRole('checkbox', { name: 'customer' }));
        await user.click(screen.getByText('Empty space'));

        expect(onClose).not.toHaveBeenCalled();
        expect(screen.getByRole('checkbox', { name: 'customer' })).toBeChecked();
    });

    it('a typed note survives a remount until it saves', async () => {
        const user = userEvent.setup();
        vi.mocked(savePlan).mockRejectedValue(new Error('offline'));
        const first = render(<Harness />);
        const note = await screen.findByRole('textbox', { name: 'Private note' });
        await waitFor(() => expect(note).toBeEnabled());
        await user.type(note, 'Check the MQTT reconnect');
        first.unmount();

        render(<Harness />);
        expect(await screen.findByRole('textbox', { name: 'Private note' })).toHaveValue('Check the MQTT reconnect');
    });

    it('an unsent reply survives a remount', async () => {
        const user = userEvent.setup();
        const first = render(<Harness />);
        await user.type(await screen.findByRole('textbox', { name: 'Reply on GitHub' }), 'Half a reply');
        first.unmount();

        render(<Harness />);
        expect(await screen.findByRole('textbox', { name: 'Reply on GitHub' })).toHaveValue('Half a reply');
    });

    it('panel lists linked pull requests with their state', async () => {
        vi.mocked(getIssue).mockResolvedValue(
            issue({
                linkedPullRequests: [
                    { number: 7, title: 'Fix the offline flag', state: 'merged', htmlUrl: 'https://github.com/x/y/pull/7', authorLogin: 'kari-n' },
                    { number: 9, title: 'Retry the handshake', state: 'open', htmlUrl: 'https://github.com/x/y/pull/9', authorLogin: 'kari-n' },
                ],
            }),
        );
        render(<Harness />);
        const panel = await screen.findByRole('region', { name: 'Issue garge-app #212' });
        const list = await within(panel).findByRole('list', { name: 'Linked pull requests' });
        const rows = within(list).getAllByRole('listitem');
        expect(rows).toHaveLength(2);
        expect(within(rows[0]).getByRole('link', { name: 'Fix the offline flag' })).toHaveAttribute('href', 'https://github.com/x/y/pull/7');
        expect(rows[0]).toHaveTextContent('#7');
        expect(rows[0]).toHaveTextContent('Merged');
        expect(rows[1]).toHaveTextContent('Open');
    });

    it('panel leaves out the pull request section when none are linked', async () => {
        render(<Harness />);
        await screen.findByRole('region', { name: 'Issue garge-app #212' });
        expect(screen.queryByText('Linked pull requests')).not.toBeInTheDocument();
    });
});
