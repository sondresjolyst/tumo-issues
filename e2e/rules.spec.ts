import type { Page } from '@playwright/test';
import { customer, owner } from './fake-github';
import { expect, shoot, test } from './fixtures';
import { openIssue, recordedWrites, sendPullRequest } from './webhook';

test.describe.configure({ mode: 'serial' });

const lane = (page: Page, name: string) => page.getByRole('region', { name: `${name} column` });
const card = (page: Page, column: string, title: string) => lane(page, column).getByRole('button', { name: new RegExp(title) });
const runs = (page: Page) => page.getByRole('list', { name: 'Recent runs' }).getByRole('listitem');

/** Opens the Rules page with one rule picked, so its recent runs show as they are now. */
async function openRule(page: Page, name: string) {
    await page.goto('/rules');
    await page.getByRole('list', { name: 'Rules' }).getByRole('button', { name: new RegExp(`^${name}`) }).click();
    await expect(page.getByRole('form', { name: `Rule ${name}` })).toBeVisible();
}

test('a rule made on the Rules page acts on a new issue once, as the owner', async ({ page }) => {
    await page.goto('/rules');
    await expect(page.getByRole('heading', { name: 'Rules', level: 1 })).toBeVisible();
    await page.getByRole('button', { name: 'New rule' }).click();
    const form = page.getByRole('form', { name: 'New rule' });
    await form.getByRole('textbox', { name: 'Name' }).fill('Customer issues');
    await form.getByRole('combobox', { name: 'Trigger' }).selectOption({ label: 'An issue is opened' });
    await form.getByRole('button', { name: 'Add condition' }).click();
    await form.getByRole('group', { name: 'Add condition' }).getByRole('button', { name: 'Author' }).click();
    await form.getByRole('combobox', { name: 'Author kind' }).selectOption({ label: 'Another person' });
    const actions = form.getByRole('list', { name: 'Actions' });
    await actions.getByRole('listitem', { name: 'Action 1' }).getByRole('combobox', { name: 'Label' }).fill('customer');
    await form.getByRole('button', { name: 'Add action' }).click();
    const second = actions.getByRole('listitem', { name: 'Action 2' });
    await second.getByRole('combobox', { name: 'Action' }).selectOption({ label: 'Move to column' });
    await second.getByRole('combobox', { name: 'Column' }).selectOption({ label: 'Next' });
    await form.getByRole('button', { name: 'Save' }).click();
    await expect(page.getByRole('form', { name: 'Rule Customer issues' })).toBeVisible();
    await expect(page.getByRole('list', { name: 'Rules' }).getByRole('switch', { name: 'Customer issues' })).toBeChecked();

    const before = (await recordedWrites()).length;
    const now = new Date().toISOString();
    const redeliver = await openIssue({
        id: 9106, repo: 'alpha', number: 6, title: 'Invoice export is empty', body: 'The file has no rows.', state: 'open',
        author: customer, labels: [], pullRequest: false, createdAt: now, updatedAt: now, closedAt: null,
    });
    const labelWrite = { method: 'POST', path: '/repos/owner/alpha/issues/6/labels', body: { labels: ['customer'] }, login: 'owner' };
    await expect.poll(async () => (await recordedWrites()).slice(before)).toEqual([labelWrite]);

    await page.goto('/board');
    await expect(card(page, 'Next', 'Invoice export is empty')).toBeVisible();

    // The run shows with its steps once the label write has its answer stored.
    await expect(async () => {
        await openRule(page, 'Customer issues');
        await expect(runs(page)).toHaveText([/^alpha #6 · added customer, moved to Next/], { timeout: 1000 });
    }).toPass({ timeout: 10_000 });

    // The same delivery again changes nothing.
    await redeliver();
    await openRule(page, 'Customer issues');
    await expect(runs(page)).toHaveText([/^alpha #6 · added customer, moved to Next/]);
    expect((await recordedWrites()).slice(before)).toEqual([labelWrite]);
});

test('an issue closes once all its linked pull requests merged, with one comment first', async ({ page }) => {
    const now = new Date().toISOString();
    // The owner's own issue, so the rule for issues from other people leaves it alone.
    await openIssue({
        id: 9107, repo: 'alpha', number: 7, title: 'Speed up the report page', body: 'It takes ten seconds.', state: 'open',
        author: owner, labels: [], pullRequest: false, createdAt: now, updatedAt: now, closedAt: null,
    });
    const first = { id: 9601, repo: 'alpha', number: 8, title: 'Cache the report totals', body: 'Fixes #7', author: owner, createdAt: now };
    const second = { id: 9602, repo: 'alpha', number: 9, title: 'Index the report query', body: 'This closes #7 for good.', author: owner, createdAt: now };
    await sendPullRequest('opened', first);
    await sendPullRequest('opened', second);

    await page.goto('/board?issue=9107');
    const issueCard = card(page, 'Inbox', 'Speed up the report page');
    await expect(issueCard).toContainText('0 of 2 PRs merged');
    const linked = page.getByRole('region', { name: 'Issue alpha #7' }).getByRole('list', { name: 'Linked pull requests' }).getByRole('listitem');
    await expect(linked).toHaveText([/#8\s*Cache the report totals\s*Open/, /#9\s*Index the report query\s*Open/]);

    const before = (await recordedWrites()).length;
    await sendPullRequest('merged', first);
    await page.reload();
    await expect(issueCard).toContainText('1 of 2 PRs merged');
    await expect(linked).toHaveText([/#8.*Merged/, /#9.*Open/]);
    // The issue stays open while one linked pull request is still open.
    await page.waitForTimeout(1000);
    expect((await recordedWrites()).slice(before)).toEqual([]);

    await sendPullRequest('merged', second);
    await expect
        .poll(async () => (await recordedWrites()).slice(before))
        .toEqual([
            { method: 'PATCH', path: '/repos/owner/alpha/issues/7', body: { state: 'closed', state_reason: 'completed' }, login: 'owner' },
            { method: 'POST', path: '/repos/owner/alpha/issues/7/comments', body: { body: 'Closed by #8 and #9.' }, login: 'owner' },
        ]);

    await expect(async () => {
        await page.goto('/board');
        await expect(card(page, 'Done', 'Speed up the report page')).toBeVisible({ timeout: 1000 });
    }).toPass({ timeout: 10_000 });
    const closedCard = card(page, 'Done', 'Speed up the report page');
    await expect(closedCard).toContainText('Closed');
    await expect(closedCard).not.toContainText('PRs merged');

    await openRule(page, 'Close when all linked PRs merge');
    await expect(runs(page).first()).toHaveText(/^alpha #7 · closed, commented "Closed by #8 and #9\."/);
    await shoot(page, 'rules');
});
