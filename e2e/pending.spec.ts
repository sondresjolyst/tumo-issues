import { customer } from './fake-github';
import { expect, shoot, test } from './fixtures';
import { openIssue, recordedWrites, revokeOwnerTokens } from './webhook';

const WAITING = '1 rule action waits for GitHub. Sign in again to run it.';

test('a rule action waits while GitHub refuses the token, and runs after a new sign-in', async ({ page }) => {
    await revokeOwnerTokens();
    const before = (await recordedWrites()).length;
    const now = new Date().toISOString();
    await openIssue({
        id: 9110, repo: 'alpha', number: 10, title: 'Receipt email never arrives', body: 'Nothing in the inbox or spam.', state: 'open',
        author: customer, labels: [], pullRequest: false, createdAt: now, updatedAt: now, closedAt: null,
    });

    const rulesLink = page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: /^Rules/ });
    const notice = page.getByText(WAITING);
    // The runner tries once, GitHub answers 401, and the write waits. The page shows it from its first status.
    await expect(async () => {
        await page.goto('/rules');
        await expect(notice).toBeVisible({ timeout: 1000 });
    }).toPass({ timeout: 15_000 });
    await expect(rulesLink).toContainText('1 rule actions waiting');
    expect((await recordedWrites()).slice(before)).toEqual([]);
    // The rule's run names the step that waits. The column move needs no GitHub token and is done.
    await page.getByRole('list', { name: 'Rules' }).getByRole('button', { name: /^Customer issues/ }).click();
    const latestRun = page.getByRole('list', { name: 'Recent runs' }).getByRole('listitem').first();
    await expect(latestRun).toHaveText(/^alpha #10 · add customer waits for sign-in, moved to Next/);
    await shoot(page, 'rules-waiting');

    await page.getByRole('link', { name: 'Sign in with GitHub' }).click();
    await expect(page).toHaveURL(/\/login\?returnTo=%2Frules$/);
    await page.getByRole('button', { name: 'Sign in with GitHub' }).click();
    await expect(page.getByRole('heading', { name: 'Authorize Tumo Issues' })).toBeVisible();
    await page.getByRole('link', { name: 'Authorize as owner' }).click();
    await expect(page).toHaveURL(/\/rules$/);

    // The old tokens are gone on the fake, so a write that goes through used the token of the new sign-in.
    await expect
        .poll(async () => (await recordedWrites()).slice(before), { timeout: 10_000 })
        .toEqual([{ method: 'POST', path: '/repos/owner/alpha/issues/10/labels', body: { labels: ['customer'] }, login: 'owner' }]);
    await expect(async () => {
        await page.reload();
        await expect(page.getByRole('heading', { name: 'Rules', level: 1 })).toBeVisible({ timeout: 1000 });
        await expect(notice).toHaveCount(0);
        await expect(rulesLink).toHaveText('Rules');
    }).toPass({ timeout: 10_000 });
    await page.getByRole('list', { name: 'Rules' }).getByRole('button', { name: /^Customer issues/ }).click();
    await expect(latestRun).toHaveText(/^alpha #10 · added customer, moved to Next/);
});
