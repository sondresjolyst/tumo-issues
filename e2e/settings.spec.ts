import type { Page } from '@playwright/test';
import { bot } from './fake-github';
import { expect, shoot, test } from './fixtures';
import { addComment, recordedWrites } from './webhook';

test.describe.configure({ mode: 'serial' });

const settingsColumns = (page: Page) =>
    page.getByRole('list', { name: 'Columns' }).getByRole('listitem').evaluateAll((els) => els.map((e) => e.getAttribute('aria-label')));
const boardColumns = (page: Page) =>
    page.locator('section[aria-label$=" column"]').evaluateAll((els) => els.map((e) => e.getAttribute('aria-label')!.replace(/ column$/, '')));

test('a column added, renamed, moved and deleted in settings changes the board the same way', async ({ page }) => {
    await page.goto('/settings');
    await expect(page.getByRole('heading', { name: 'Settings', level: 1 })).toBeVisible();
    const row = (name: string) => page.getByRole('list', { name: 'Columns' }).getByRole('listitem', { name, exact: true });

    // The Inbox and Done columns cannot go, and say why.
    await expect(row('Inbox').getByRole('button', { name: 'Delete' })).toBeDisabled();
    await expect(row('Inbox').getByRole('button', { name: 'Delete' })).toHaveAccessibleDescription('New issues land here');
    await expect(row('Done').getByRole('button', { name: 'Delete' })).toBeDisabled();
    await expect(row('Done').getByRole('button', { name: 'Delete' })).toHaveAccessibleDescription('Closed issues land here');

    await page.getByRole('textbox', { name: 'New column name' }).fill('Review');
    await page.getByRole('button', { name: 'Add column' }).click();
    await expect.poll(() => settingsColumns(page)).toEqual(['Inbox', 'Next', 'Doing', 'Review', 'Done']);
    const name = page.getByRole('textbox', { name: 'Name of Review' });
    await name.fill('In review');
    await name.press('Enter');
    await expect.poll(() => settingsColumns(page)).toEqual(['Inbox', 'Next', 'Doing', 'In review', 'Done']);
    await row('In review').getByRole('button', { name: 'Move up' }).click();
    await expect.poll(() => settingsColumns(page)).toEqual(['Inbox', 'Next', 'In review', 'Doing', 'Done']);
    await shoot(page, 'settings');

    // A card moved into the new column from its panel.
    await page.goto('/board?issue=9201');
    await expect.poll(() => boardColumns(page)).toEqual(['Inbox', 'Next', 'In review', 'Doing', 'Done']);
    const panel = page.getByRole('region', { name: 'Issue beta #1' });
    await panel.getByRole('combobox', { name: 'Column' }).selectOption({ label: 'In review' });
    const lane = (column: string) => page.getByRole('region', { name: `${column} column` });
    await expect(lane('In review').getByRole('button', { name: /Login page is slow/ })).toBeVisible();

    await page.goto('/settings');
    await row('In review').getByRole('button', { name: 'Delete' }).click();
    const dialog = page.getByRole('dialog', { name: 'Delete the In review column' });
    await dialog.getByRole('combobox', { name: 'Move its cards to' }).selectOption({ label: 'Next' });
    await dialog.getByRole('button', { name: 'Delete column' }).click();
    await expect(dialog).toHaveCount(0);
    await expect.poll(() => settingsColumns(page)).toEqual(['Inbox', 'Next', 'Doing', 'Done']);

    await page.goto('/board');
    await expect.poll(() => boardColumns(page)).toEqual(['Inbox', 'Next', 'Doing', 'Done']);
    await expect(lane('Next').getByRole('button', { name: /Login page is slow/ })).toBeVisible();
});

test('a saved reply picked in the reply box goes to GitHub as the owner', async ({ page }) => {
    const text = 'Thanks for the report. A fix is on the way.';
    await page.goto('/settings');
    await page.getByRole('button', { name: 'New saved reply' }).click();
    const form = page.getByRole('form', { name: 'New saved reply' });
    await form.getByLabel('Title').fill('On the way');
    await form.getByLabel('Reply in Markdown').fill(text);
    await form.getByRole('button', { name: 'Save' }).click();
    await expect(page.getByRole('list', { name: 'Saved replies' }).getByRole('listitem', { name: 'On the way' })).toBeVisible();

    const before = (await recordedWrites()).length;
    await page.goto('/board?issue=9201');
    const panel = page.getByRole('region', { name: 'Issue beta #1' });
    await panel.getByRole('combobox', { name: 'Saved reply' }).selectOption({ label: 'On the way' });
    const reply = panel.getByRole('textbox', { name: 'Reply on GitHub' });
    await expect(reply).toHaveValue(text);
    await panel.getByRole('button', { name: 'Comment', exact: true }).click();
    await expect(panel.getByRole('list', { name: 'Comments' })).toContainText(text);
    expect((await recordedWrites()).slice(before)).toEqual([
        { method: 'POST', path: '/repos/owner/beta/issues/1/comments', body: { body: text }, login: 'owner' },
    ]);
});

test('hiding a bot takes its entries out of the inbox and the badge', async ({ page }) => {
    const now = new Date().toISOString();
    await addComment({ id: 7303, repo: 'beta', number: 2, author: bot, body: 'Reminder: this issue waits for a reply.', createdAt: now, updatedAt: now });

    await page.goto('/');
    const inboxLink = page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: /^Inbox/ });
    const entry = page.getByRole('list', { name: 'Inbox items' }).getByRole('listitem').filter({ hasText: 'helper[bot]: Reminder' });
    await expect(entry).toBeVisible();
    await expect(inboxLink).toHaveText('Inbox1');

    await page.goto('/settings');
    const hide = page.getByRole('list', { name: 'Bots' }).getByRole('listitem', { name: 'helper[bot]' }).getByRole('switch', { name: 'Hide' });
    await hide.click();
    await expect(hide).toBeChecked();
    await expect(hide).toBeEnabled();

    await page.goto('/?triaged=1');
    // A triaged entry from a person stays, so the list has loaded when the bot entry is gone.
    await expect(page.getByRole('list', { name: 'Inbox items' }).getByRole('listitem').filter({ hasText: 'Is this still planned' })).toBeVisible();
    await expect(inboxLink).toHaveText('Inbox');
    await expect(entry).toHaveCount(0);
});
