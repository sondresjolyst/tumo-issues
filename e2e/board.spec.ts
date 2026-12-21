import type { Locator, Page } from '@playwright/test';
import { expect, shoot, test } from './fixtures';
import { setIssueState } from './webhook';

test.describe.configure({ mode: 'serial' });

// The board polls every 30 s. The page clock jumps over one poll, so the run does not wait for it.
const ONE_POLL = '00:31';

const lane = (page: Page, name: string) => page.getByRole('region', { name: `${name} column` });
const card = (scope: Page | Locator, title: string) => scope.getByRole('button', { name: new RegExp(title) });
const order = (scope: Locator) => scope.locator('[data-issue-id]').evaluateAll((els) => els.map((e) => (e as HTMLElement).dataset.issueId));
const savedMove = (page: Page) => page.waitForResponse((r) => r.url().includes('/api/board/cards/') && r.request().method() === 'PUT' && r.ok());

/** Picks a card up with Space, moves it one column right and drops it with Space. */
async function moveRight(page: Page, title: string) {
    const picked = card(lane(page, 'Inbox'), title);
    await picked.focus();
    await page.keyboard.press('Space');
    await expect(picked).toHaveAttribute('aria-pressed', 'true');
    // dnd-kit listens for the arrow keys only from the task after the pickup, so an early press can go unheard.
    await expect(async () => {
        await page.keyboard.press('ArrowRight');
        await expect(card(lane(page, 'Next'), title)).toBeVisible({ timeout: 1000 });
    }).toPass({ timeout: 10_000 });
    const saved = savedMove(page);
    await page.keyboard.press('Space');
    await saved;
}

test('cards move by mouse and keyboard, and filters and the panel work', async ({ page }) => {
    await page.goto('/board');
    await expect(page.getByRole('heading', { name: 'Board', level: 1 })).toBeVisible();
    const inbox = lane(page, 'Inbox');
    for (const title of ['The export button does nothing', 'Plan the next release', 'Cannot save my settings', 'Login page is slow', 'Wrong total on the invoice']) {
        await expect(card(inbox, title)).toBeVisible();
    }
    // A pull request is never a card.
    await expect(card(page, 'Bump a dependency')).toHaveCount(0);

    await moveRight(page, 'Login page is slow');
    // The lane row scrolls inside main, so the page itself never scrolls sideways and the row starts at the heading.
    const widths = await page.evaluate(() => ({ scroll: document.documentElement.scrollWidth, client: document.documentElement.clientWidth }));
    expect(widths.scroll).toBe(widths.client);
    const row = inbox.locator('xpath=../..');
    const heading = page.getByRole('heading', { name: 'Board', level: 1 });
    expect((await row.boundingBox())!.x).toBe((await heading.boundingBox())!.x);

    await moveRight(page, 'The export button does nothing');
    const next = lane(page, 'Next');
    const [top, bottom] = await order(next);
    expect([top, bottom].sort()).toEqual(['9101', '9201']);

    // Drag a card from the Inbox to the gap between the two cards in Next.
    const dragged = card(inbox, 'Wrong total on the invoice');
    const from = (await dragged.boundingBox())!;
    const lower = (await next.locator(`[data-issue-id="${bottom}"]`).boundingBox())!;
    await page.mouse.move(from.x + from.width / 2, from.y + from.height / 2);
    await page.mouse.down();
    await page.mouse.move(lower.x + lower.width / 2, lower.y + 4, { steps: 10 });
    const saved = savedMove(page);
    await page.mouse.up();
    await saved;
    await expect.poll(() => order(next)).toEqual([top, '9202', bottom]);
    await page.reload();
    await expect.poll(() => order(lane(page, 'Next'))).toEqual([top, '9202', bottom]);
    await expect(page).not.toHaveURL(/issue=/);

    // Clicking a card opens its panel, and Escape closes it.
    await card(lane(page, 'Inbox'), 'Plan the next release').click();
    await expect(page).toHaveURL(/[?&]issue=9102/);
    await expect(page.getByRole('region', { name: 'Issue alpha #2' }).getByRole('heading', { name: 'Plan the next release' })).toBeVisible();
    await page.keyboard.press('Escape');
    await expect(page).not.toHaveURL(/issue=/);
    await shoot(page, 'board');

    // The Repos and Labels filters land in the URL and survive a reload.
    await page.getByRole('button', { name: /^Repos/ }).click();
    await page.getByRole('group', { name: 'Repos' }).getByRole('checkbox', { name: 'alpha' }).check();
    await page.keyboard.press('Escape');
    await page.getByRole('button', { name: /^Labels/ }).click();
    await page.getByRole('group', { name: 'Labels' }).getByRole('checkbox', { name: 'bug' }).check();
    await page.keyboard.press('Escape');
    await expect(page).toHaveURL(/[?&]repos=501(&|$)/);
    await expect(page).toHaveURL(/[?&]labels=bug(&|$)/);
    await page.reload();
    await expect(card(page, 'The export button does nothing')).toBeVisible();
    await expect(card(page, 'Plan the next release')).toHaveCount(0);
    await expect(card(page, 'Login page is slow')).toHaveCount(0);
    await shoot(page, 'board-filtered');
});

test('a closed issue moves to Done within one poll and back when reopened', async ({ page }) => {
    await page.clock.install();
    await page.goto('/board');
    await expect(card(lane(page, 'Inbox'), 'Plan the next release')).toBeVisible();

    await setIssueState('alpha', 2, 'closed');
    await page.clock.fastForward(ONE_POLL);
    const closed = card(lane(page, 'Done'), 'Plan the next release');
    await expect(closed).toBeVisible();
    await expect(closed).toContainText('Closed');
    await expect(card(lane(page, 'Inbox'), 'Plan the next release')).toHaveCount(0);

    await setIssueState('alpha', 2, 'open');
    await page.clock.fastForward(ONE_POLL);
    await expect(card(lane(page, 'Inbox'), 'Plan the next release')).toBeVisible();
    await expect(card(lane(page, 'Done'), 'Plan the next release')).toHaveCount(0);
});
