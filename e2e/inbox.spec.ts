import { bot, customer, owner } from './fake-github';
import { expect, shoot, test } from './fixtures';
import { addComment, openIssue } from './webhook';

// The inbox polls every 30 s. The page clock jumps over one poll, so the run does not wait for it.
const ONE_POLL = '00:31';

test('webhooks fill the inbox, and its filters and triage work', async ({ page }) => {
    await page.clock.install();
    await page.goto('/');
    await expect(page.getByRole('heading', { name: 'Inbox', level: 1 })).toBeVisible();
    await expect(page.getByText('Nothing to triage.', { exact: false })).toBeVisible();

    // On a wide screen the sidebar runs the full height of the window, even when the page has little content.
    const viewport = page.viewportSize()!;
    const sidebarBox = await page.getByRole('navigation', { name: 'Main' }).boundingBox();
    expect(sidebarBox?.y).toBe(0);
    expect(sidebarBox?.height).toBe(viewport.height);

    const now = new Date().toISOString();
    await openIssue({
        id: 9105, repo: 'alpha', number: 5, title: 'Cannot save my settings', body: 'The save button spins forever.', state: 'open',
        author: customer, labels: ['customer'], pullRequest: false, createdAt: now, updatedAt: now, closedAt: null,
    });
    await page.clock.fastForward(ONE_POLL);
    const items = page.getByRole('list', { name: 'Inbox items' }).getByRole('listitem');
    const customerIssue = items.filter({ hasText: 'Cannot save my settings' });
    await expect(customerIssue).toBeVisible();
    await expect(customerIssue).toContainText('alpha #5 · new issue');

    // An issue the owner opens counts too.
    await openIssue({
        id: 9203, repo: 'beta', number: 3, title: 'Write the release notes', body: 'For the next version.', state: 'open',
        author: owner, labels: [], pullRequest: false, createdAt: now, updatedAt: now, closedAt: null,
    });

    await addComment({ id: 7301, repo: 'beta', number: 1, author: bot, body: 'This issue has had no activity for a while.', createdAt: now, updatedAt: now });
    await page.clock.fastForward(ONE_POLL);
    const botComment = items.filter({ hasText: 'helper[bot]: This issue has had no activity' });
    await expect(botComment).toBeVisible();
    const ownerIssue = items.filter({ hasText: 'Write the release notes' });
    await expect(ownerIssue).toContainText('beta #3 · new issue');
    await expect(page.getByText('3 untriaged across 3 repos')).toBeVisible();
    await shoot(page, 'inbox');

    // Hide bots leaves out the bot comment and keeps the customer issue.
    const hideBots = page.getByRole('switch', { name: 'Hide bots' });
    await hideBots.click();
    await expect(botComment).toHaveCount(0);
    await expect(customerIssue).toBeVisible();
    await hideBots.click();
    await expect(botComment).toBeVisible();

    // The repo filter shows one repo's items.
    await page.getByRole('button', { name: 'Repos All repos' }).click();
    const picker = page.getByRole('group', { name: 'Repos' });
    await picker.getByRole('checkbox', { name: 'beta' }).check();
    await expect(customerIssue).toHaveCount(0);
    await expect(botComment).toBeVisible();
    await expect(page).toHaveURL(/[?&]repos=502(&|$)/);
    await shoot(page, 'inbox-filtered');
    await picker.getByRole('button', { name: 'Clear' }).click();
    await page.keyboard.press('Escape');
    await expect(customerIssue).toBeVisible();

    // Mark triaged clears the badge on the sidebar.
    const inboxLink = page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: /^Inbox/ });
    await expect(inboxLink).toHaveText('Inbox3');
    await page.getByRole('checkbox', { name: 'Select all on this page' }).check();
    await expect(page.getByText('3 selected')).toBeVisible();
    await page.getByRole('button', { name: 'Mark triaged' }).click();
    await expect(inboxLink).toHaveText('Inbox');
    await expect(page.getByText('0 untriaged across 3 repos')).toBeVisible();

    // Triaged items leave the list until Show triaged is on.
    await expect(items).toHaveCount(0);
    await expect(page.getByText('Nothing to triage.', { exact: false })).toBeVisible();
    await shoot(page, 'inbox-switch-off');
    const showTriaged = page.getByRole('switch', { name: 'Show triaged' });
    await showTriaged.click();
    await expect(page).toHaveURL(/[?&]triaged=1(&|$)/);
    await expect(customerIssue).toContainText('triaged');
    await expect(items).toHaveCount(3);
    await shoot(page, 'inbox-switch-on');

    // The choice is remembered without the URL.
    await page.goto('/');
    await expect(page.getByRole('switch', { name: 'Show triaged' })).toHaveAttribute('aria-checked', 'true');
    await expect(customerIssue).toBeVisible();
});
