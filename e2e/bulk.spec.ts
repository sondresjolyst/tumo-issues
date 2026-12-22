import type { Page } from '@playwright/test';
import { customer } from './fake-github';
import { expect, shoot, test } from './fixtures';
import { addComment, clearWriteFailures, failNextWrite, recordedWrites } from './webhook';

// A failure set up for a test that stopped early must not reach the next suite.
test.afterEach(() => clearWriteFailures());

const ROWS = ['alpha #1', 'alpha #2', 'alpha #5'];

const select = async (page: Page, names: string[]) => {
    for (const name of names) await page.getByRole('checkbox', { name: `Select ${name}` }).check();
    await expect(page.getByText(`${names.length} selected`)).toBeVisible();
};

/** Picks an option from one of the bar's menus, such as Add label. */
const pick = async (page: Page, menu: string, option: string) => {
    await page.getByRole('button', { name: menu, exact: true }).click();
    await page.getByRole('group', { name: menu }).getByRole('button', { name: option, exact: true }).click();
};

/** Waits for a run's result line, then dismisses it so the next run's result is new. */
const result = async (page: Page, text: string) => {
    const alert = page.getByRole('alert').filter({ hasText: 'Done for' });
    await expect(alert).toContainText(text);
    return alert;
};

const writesSince = async (before: number) =>
    (await recordedWrites()).slice(before).sort((a, b) => a.path.localeCompare(b.path));

test('bulk actions reach GitHub per issue and report the issue that failed', async ({ page }) => {
    const now = new Date().toISOString();
    await addComment({ id: 7302, repo: 'alpha', number: 2, author: customer, body: 'Is this still planned for the next release?', createdAt: now, updatedAt: now });

    await page.goto('/issues?repos=501');
    const inboxLink = page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: /^Inbox/ });
    await expect(inboxLink).toHaveText('Inbox1');
    for (const name of ROWS) await expect(page.getByRole('checkbox', { name: `Select ${name}` })).toBeVisible();

    // Remove label calls GitHub only for the issue that has it.
    let before = (await recordedWrites()).length;
    await select(page, ROWS);
    await pick(page, 'Remove label', 'customer');
    await (await result(page, 'Done for 3 of 3 issues.')).getByRole('button', { name: 'Dismiss' }).click();
    expect(await writesSince(before)).toEqual([
        { method: 'DELETE', path: '/repos/owner/alpha/issues/5/labels/customer', body: {}, login: 'owner' },
    ]);

    before = (await recordedWrites()).length;
    await select(page, ROWS);
    await pick(page, 'Add label', 'customer');
    await (await result(page, 'Done for 3 of 3 issues.')).getByRole('button', { name: 'Dismiss' }).click();
    expect(await writesSince(before)).toEqual(
        [1, 2, 5].map((n) => ({ method: 'POST', path: `/repos/owner/alpha/issues/${n}/labels`, body: { labels: ['customer'] }, login: 'owner' })),
    );

    // GitHub refuses one issue. The others close, and the refused one stays listed and selected.
    await failNextWrite('alpha', 2, 403);
    before = (await recordedWrites()).length;
    await select(page, ROWS);
    await page.getByRole('button', { name: 'Close', exact: true }).click();
    const closeResult = await result(page, 'Done for 2 of 3 issues.');
    await expect(closeResult.getByRole('listitem')).toHaveText(['alpha #2: GitHub does not allow this for your account.']);
    await expect(page.getByRole('checkbox', { name: 'Select alpha #2' })).toBeChecked();
    await expect(page.getByText('1 selected')).toBeVisible();
    await expect(page.getByRole('checkbox', { name: 'Select alpha #1' })).toHaveCount(0);
    // The ended run leaves no progress line on the page or in the sidebar, and Close works again.
    await expect(page.getByText(/Closing:/)).toHaveCount(0);
    await expect(page.getByRole('button', { name: 'Close', exact: true })).toBeEnabled();
    expect((await writesSince(before)).map((w) => `${w.method} ${w.path}`)).toEqual([
        'PATCH /repos/owner/alpha/issues/1',
        'PATCH /repos/owner/alpha/issues/5',
    ]);
    await shoot(page, 'issues-bulk-result');
    await closeResult.getByRole('button', { name: 'Dismiss' }).click();

    await pick(page, 'Move to', 'Next');
    await (await result(page, 'Done for 1 of 1 issue.')).getByRole('button', { name: 'Dismiss' }).click();
    await select(page, ['alpha #2']);
    await page.getByRole('button', { name: 'Mark triaged' }).click();
    await result(page, 'Done for 1 of 1 issue.');
    await expect(inboxLink).toHaveText('Inbox');

    await page.goto('/board');
    const lane = (name: string) => page.getByRole('region', { name: `${name} column` });
    await expect(lane('Next').getByRole('button', { name: /Plan the next release/ })).toBeVisible();
    for (const title of ['The export button does nothing', 'Cannot save my settings']) {
        await expect(lane('Done').getByRole('button', { name: new RegExp(title) })).toContainText('Closed');
    }
});

test('the labels page groups the open issues by label', async ({ page }) => {
    await page.goto('/labels');
    await expect(page.getByRole('heading', { name: 'Labels', level: 1 })).toBeVisible();
    // Of the three issues labelled customer above, only alpha #2 is still open.
    await expect(page.getByRole('list', { name: 'Labels' }).getByRole('link', { name: /^customer/ })).toContainText('1 open');
    await shoot(page, 'labels');
});
