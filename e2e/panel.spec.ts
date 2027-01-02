import { join } from 'node:path';
import pg from 'pg';
import { expect, shoot, signIn, test } from './fixtures';
import { recordedWrites } from './webhook';

test.describe.configure({ mode: 'serial' });

test('comment, close, reopen and labels go to GitHub as the owner', async ({ page }) => {
    const before = (await recordedWrites()).length;
    await page.goto('/?issue=9101');
    const panel = page.getByRole('region', { name: 'Issue alpha #1' });
    await expect(panel.getByRole('heading', { name: 'The export button does nothing' })).toBeVisible();
    await shoot(page, 'issue-panel');

    const reply = panel.getByRole('textbox', { name: 'Reply on GitHub' });
    await reply.fill('Thanks, a fix is on the way.');
    await panel.getByRole('button', { name: 'Comment', exact: true }).click();
    await expect(panel.getByRole('list', { name: 'Comments' })).toContainText('Thanks, a fix is on the way.');
    await expect(reply).toHaveValue('');

    await panel.getByRole('button', { name: 'Close issue' }).click();
    await expect(panel.getByRole('button', { name: 'Reopen issue' })).toBeVisible();
    await expect(panel.getByText('Closed', { exact: true })).toBeVisible();
    await panel.getByRole('button', { name: 'Reopen issue' }).click();
    await expect(panel.getByRole('button', { name: 'Close issue' })).toBeVisible();
    await expect(panel.getByText('Open', { exact: true })).toBeVisible();

    await panel.getByRole('button', { name: 'Edit labels' }).click();
    const editor = panel.getByRole('group', { name: 'Labels' });
    await editor.getByRole('checkbox', { name: 'question' }).check();
    await shoot(page, 'issue-panel-labels');
    await editor.getByRole('button', { name: 'Save labels' }).click();
    await expect(editor).toHaveCount(0);
    await expect(panel.getByText('question', { exact: true })).toBeVisible();
    await expect(panel.getByText('bug', { exact: true })).toBeVisible();

    const writes = (await recordedWrites()).slice(before);
    expect(writes).toEqual([
        { method: 'POST', path: '/repos/owner/alpha/issues/1/comments', body: { body: 'Thanks, a fix is on the way.' }, login: 'owner' },
        { method: 'PATCH', path: '/repos/owner/alpha/issues/1', body: { state: 'closed', state_reason: 'completed' }, login: 'owner' },
        { method: 'PATCH', path: '/repos/owner/alpha/issues/1', body: { state: 'open', state_reason: 'reopened' }, login: 'owner' },
        { method: 'POST', path: '/repos/owner/alpha/issues/1/labels', body: { labels: ['question'] }, login: 'owner' },
    ]);
});

test('with the GitHub tokens gone a comment waits for the next sign-in and then goes out once', async ({ page }) => {
    const db = new pg.Client({ connectionString: process.env.E2E_DATABASE_URL });
    await db.connect();
    try {
        const removed = await db.query(`DELETE FROM "AspNetUserTokens" WHERE "LoginProvider" = 'GitHub'`);
        expect(removed.rowCount).toBeGreaterThan(0);
    } finally {
        await db.end();
    }
    const before = (await recordedWrites()).length;

    await page.goto('/?issue=9201');
    const panel = page.getByRole('region', { name: 'Issue beta #1' });
    const reply = panel.getByRole('textbox', { name: 'Reply on GitHub' });
    await reply.fill('A fix is ready to try.');
    await panel.getByRole('button', { name: 'Comment', exact: true }).click();
    const changes = panel.getByRole('list', { name: 'Changes on the way to GitHub' });
    await expect(changes).toContainText('Comment: A fix is ready to try.');
    await expect(changes).toContainText('Waiting to go to GitHub.');
    await expect(panel.getByText('Sign in again to act on GitHub')).toBeVisible();
    // The draft stays until the comment reaches GitHub.
    await expect(reply).toHaveValue('A fix is ready to try.');
    await expect(panel.getByRole('button', { name: 'Comment', exact: true })).toBeDisabled();
    await expect(panel.getByRole('button', { name: 'Close issue' })).toBeDisabled();
    await expect(panel.getByRole('button', { name: 'Edit labels' })).toBeDisabled();
    await shoot(page, 'issue-panel-sign-in-again');
    expect((await recordedWrites()).length).toBe(before);

    // Signing in again sends the waiting comment by itself, once.
    await panel.getByRole('link', { name: 'Sign in' }).click();
    await expect(page).toHaveURL(/\/login\?returnTo=/);
    await signIn(page, 'owner', page.url());
    await expect
        .poll(async () => (await recordedWrites()).slice(before), { timeout: 10_000 })
        .toEqual([{ method: 'POST', path: '/repos/owner/beta/issues/1/comments', body: { body: 'A fix is ready to try.' }, login: 'owner' }]);
    // The panel sees the comment land, shows it and lets the draft go.
    const back = page.getByRole('region', { name: 'Issue beta #1' });
    await expect(back.getByRole('list', { name: 'Comments' })).toContainText('A fix is ready to try.', { timeout: 10_000 });
    await expect(back.getByRole('textbox', { name: 'Reply on GitHub' })).toHaveValue('');
});

test('on a wide window the panel fills the viewport height beside a short issue', async ({ page }) => {
    await page.setViewportSize({ width: 1280, height: 900 });
    await page.goto('/?issue=9101');
    const panel = page.getByRole('region', { name: 'Issue alpha #1' });
    await expect(panel.getByRole('heading', { name: 'The export button does nothing' })).toBeVisible();
    const box = await panel.boundingBox();
    expect((box?.y ?? 0) + (box?.height ?? 0)).toBe(900);
});

test('on a wide window the board drawer and its panel fill the viewport', async ({ page }) => {
    await page.setViewportSize({ width: 1280, height: 900 });
    await page.goto('/board?issue=9101');
    const panel = page.getByRole('region', { name: 'Issue alpha #1' });
    await expect(panel.getByRole('heading', { name: 'The export button does nothing' })).toBeVisible();
    const box = await panel.boundingBox();
    expect(box?.width).toBe(520);
    expect((box?.y ?? 0) + (box?.height ?? 0)).toBe(900);
});

test('a click beside the panel closes it on the inbox and the issue list, while their controls keep it open', async ({ page }) => {
    await page.setViewportSize({ width: 1280, height: 900 });
    await page.goto('/?issue=9101');
    const panel = page.getByRole('region', { name: 'Issue alpha #1' });
    await expect(panel.getByRole('heading', { name: 'The export button does nothing' })).toBeVisible();
    await page.getByRole('switch', { name: 'Hide bots' }).click();
    await expect(page).toHaveURL(/[?&]hideBots=/);
    await expect(panel).toBeVisible();
    await page.getByRole('heading', { name: 'Inbox', level: 1 }).click();
    await expect(page).not.toHaveURL(/issue=/);
    await expect(panel).toHaveCount(0);
    await expect(page.getByRole('heading', { name: 'Inbox', level: 1 })).toBeFocused();

    await page.goto('/issues?issue=9101');
    await expect(panel.getByRole('heading', { name: 'The export button does nothing' })).toBeVisible();
    const shots = process.env.E2E_SCREENSHOT_DIR;
    if (shots) await page.screenshot({ path: join(shots, 'outside-click-issues-open-1280.png') });
    await page.getByRole('combobox', { name: 'State' }).selectOption('closed');
    await expect(panel).toBeVisible();
    // The empty space under the list, inside main.
    const main = (await page.locator('main').boundingBox())!;
    await page.mouse.click(main.x + main.width / 4, main.y + main.height - 12);
    await expect(page).not.toHaveURL(/issue=/);
    await expect(panel).toHaveCount(0);
    if (shots) await page.screenshot({ path: join(shots, 'outside-click-issues-closed-1280.png') });

    // On a phone the panel sits below the list, and a tap on the list closes it the same way.
    await page.setViewportSize({ width: 390, height: 844 });
    await page.goto('/issues?issue=9101');
    await expect(panel.getByRole('heading', { name: 'The export button does nothing' })).toBeVisible();
    await panel.scrollIntoViewIfNeeded();
    if (shots) await page.screenshot({ path: join(shots, 'outside-click-issues-open-390.png') });
    await page.evaluate(() => window.scrollTo(0, 0));
    await page.getByRole('heading', { level: 1 }).click();
    await expect(page).not.toHaveURL(/issue=/);
    await expect(panel).toHaveCount(0);
});
