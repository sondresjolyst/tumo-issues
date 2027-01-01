import { join } from 'node:path';
import type { Locator, Page } from '@playwright/test';
import { owner } from './fake-github';
import { expect, shoot, test } from './fixtures';
import { openIssue, setIssueState } from './webhook';

test.describe.configure({ mode: 'serial' });

// The board polls every 30 s. The page clock jumps over one poll, so the run does not wait for it.
const ONE_POLL = '00:31';

const lane = (page: Page, name: string) => page.getByRole('region', { name: `${name} column` });
const card = (scope: Page | Locator, title: string) => scope.getByRole('button', { name: new RegExp(title) });
const order = (scope: Locator) => scope.locator('[data-issue-id]').evaluateAll((els) => els.map((e) => (e as HTMLElement).dataset.issueId));
const savedMove = (page: Page) => page.waitForResponse((r) => r.url().includes('/api/board/cards/') && r.request().method() === 'PUT' && r.ok());

/**
 * Moves the held pointer a pixel and back until the board shows the drop spot. A pointer drag joins a lane only once
 * the board has rendered the move, which a slow machine does after the last stepped move.
 */
async function holdUntil(page: Page, at: { x: number; y: number }, ready: () => Promise<unknown>) {
    await expect(async () => {
        await page.mouse.move(at.x + 1, at.y);
        await page.mouse.move(at.x, at.y);
        await ready();
    }).toPass({ timeout: 10_000 });
}

/** Moves the held pointer and waits until the dragged card has moved as far, so dnd-kit has taken the new spot. */
async function follow(page: Page, overlay: Locator, from: { x: number; y: number }, to: { x: number; y: number }) {
    const before = (await overlay.boundingBox())!;
    await page.mouse.move(to.x, to.y);
    await expect
        .poll(async () => {
            const now = (await overlay.boundingBox())!;
            return Math.abs(now.x - before.x - (to.x - from.x)) < 1 && Math.abs(now.y - before.y - (to.y - from.y)) < 1;
        })
        .toBe(true);
}

/** Picks a card up with Space, moves it one column right and drops it with Space. */
async function moveRight(page: Page, title: string) {
    const inbox = lane(page, 'Inbox');
    const picked = card(inbox, title);
    await picked.focus();
    await page.keyboard.press('Space');
    await expect(picked).toHaveAttribute('aria-pressed', 'true');
    // dnd-kit can miss an arrow key pressed right after the pickup. A heard press can take a while to show on a slow
    // machine, so the key is pressed again only while the card is still in the Inbox.
    await expect(async () => {
        if ((await card(inbox, title).count()) > 0) await page.keyboard.press('ArrowRight');
        await expect(card(lane(page, 'Next'), title)).toBeVisible({ timeout: 2000 });
    }).toPass({ timeout: 10_000 });
    const saved = savedMove(page);
    await page.keyboard.press('Space');
    await saved;
    // The move is saved before dnd-kit ends the drop, and the other cards only start to slide once it has.
    await expect(page.locator('[data-dnd-dragging]')).toHaveCount(0);
    await expect(card(lane(page, 'Next'), title)).toHaveAttribute('aria-pressed', 'false');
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
    const lowerCard = next.locator(`[data-issue-id="${bottom}"]`);
    // After a move the other cards slide to their new spots. A trial hover waits until a card holds still, so the
    // press lands on the card and not on the spot it is leaving.
    await dragged.hover({ trial: true });
    await lowerCard.hover({ trial: true });
    const from = (await dragged.boundingBox())!;
    const lower = (await lowerCard.boundingBox())!;
    // The pointer goes past Next to just outside its cards, then back in near their right edge. At this height the dragged
    // card overlaps only the lower card, and it overlaps Next more than the empty lane beside it. So dnd-kit finds the same
    // cards and lanes under it at both spots and picks no new drop target once the pointer is inside. Above the middle of
    // the lower card, the card drops above it.
    const y = lower.y + lower.height / 2 - 10;
    const start = { x: from.x + from.width / 2, y: from.y + from.height / 2 };
    await page.mouse.move(start.x, start.y);
    await page.mouse.down();
    await page.mouse.move(start.x + 8, start.y, { steps: 2 });
    // dnd-kit takes pointer moves only once the drag has started, and then the last spot once a frame. So each move waits
    // until the dragged card has followed the pointer.
    const overlay = page.locator('[data-dnd-dragging]');
    await expect(overlay).toBeVisible();
    const picked = (await overlay.boundingBox())!;
    const held = { x: start.x + 20, y: start.y };
    await page.mouse.move(held.x, held.y);
    await expect.poll(async () => (await overlay.boundingBox())!.x).not.toBe(picked.x);
    await follow(page, overlay, held, { x: lower.x + lower.width + 8, y });
    await page.mouse.move(lower.x + lower.width - 40, y);
    await expect.poll(() => order(next)).toContain('9202');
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

test('a click on empty board space closes the panel, a click on a card switches it, and a drag keeps it', async ({ page }) => {
    // Every URL the board writes, so a switch that closes and reopens the panel shows up.
    await page.addInitScript(() => {
        const urls: string[] = [];
        (window as unknown as { __urls: string[] }).__urls = urls;
        const replace = history.replaceState.bind(history);
        history.replaceState = (data, unused, url) => {
            urls.push(String(url));
            replace(data, unused, url);
        };
    });
    await page.setViewportSize({ width: 1280, height: 900 });
    await page.goto('/board?issue=9101');
    const first = page.getByRole('region', { name: 'Issue alpha #1' });
    await expect(first.getByRole('heading', { name: 'The export button does nothing' })).toBeVisible();
    const shots = process.env.E2E_SCREENSHOT_DIR;
    if (shots) await page.screenshot({ path: join(shots, 'outside-click-board-open-1280.png') });

    // A click on another card switches the panel without closing it first.
    await card(lane(page, 'Inbox'), 'Plan the next release').click();
    await expect(page).toHaveURL(/[?&]issue=9102/);
    const second = page.getByRole('region', { name: 'Issue alpha #2' });
    await expect(second.getByRole('heading', { name: 'Plan the next release' })).toBeVisible();
    const urls = await page.evaluate(() => (window as unknown as { __urls: string[] }).__urls);
    expect(urls.filter((u) => !/[?&]issue=/.test(u))).toEqual([]);

    // A mouse drag of a card, and one over empty space, keep the panel open.
    const held = card(lane(page, 'Inbox'), 'Cannot save my settings');
    await held.hover({ trial: true });
    const box = (await held.boundingBox())!;
    const at = { x: box.x + box.width / 2, y: box.y + box.height / 2 };
    await page.mouse.move(at.x, at.y);
    await page.mouse.down();
    await page.mouse.move(at.x + 40, at.y + 60, { steps: 8 });
    await expect(page.locator('[data-dnd-dragging]')).toBeVisible();
    await page.mouse.move(at.x, at.y, { steps: 8 });
    await page.mouse.up();
    const main = (await page.locator('main').boundingBox())!;
    await page.mouse.move(main.x + 12, main.y + 300);
    await page.mouse.down();
    await page.mouse.move(main.x + 200, main.y + 320, { steps: 8 });
    await page.mouse.up();
    await expect(page).toHaveURL(/[?&]issue=9102/);
    await expect(second).toBeVisible();

    // A click on the gap between two lanes closes it, and focus goes back to the card.
    const inbox = (await lane(page, 'Inbox').boundingBox())!;
    await page.mouse.click(inbox.x + inbox.width + 8, inbox.y + 40);
    await expect(page).not.toHaveURL(/issue=/);
    await expect(second).toHaveCount(0);
    await expect(card(lane(page, 'Inbox'), 'Plan the next release')).toBeFocused();
    if (shots) await page.screenshot({ path: join(shots, 'outside-click-board-closed-1280.png') });

    // The padding around the board counts too.
    await card(lane(page, 'Inbox'), 'Plan the next release').click();
    await expect(second).toBeVisible();
    await page.mouse.click(main.x + 12, main.y + 300);
    await expect(page).not.toHaveURL(/issue=/);

    if (shots) {
        await page.setViewportSize({ width: 390, height: 844 });
        await page.goto('/board?issue=9102');
        await expect(second.getByRole('heading', { name: 'Plan the next release' })).toBeVisible();
        await page.screenshot({ path: join(shots, 'outside-click-board-open-390.png') });
        await page.setViewportSize({ width: 1280, height: 900 });
    }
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

test('while the API restarts the board keeps its cards and says it is reconnecting', async ({ page, guard }) => {
    guard.allow(/ERR_CONNECTION_REFUSED/);
    const boardCall = /\/api\/board(\?|$)/;
    await page.clock.install();
    await page.goto('/board');
    const kept = card(lane(page, 'Inbox'), 'Plan the next release');
    await expect(kept).toBeVisible();
    const note = page.getByText('Reconnecting to the server...');
    await expect(note).toHaveCount(0);
    const headingTop = async () => (await page.getByRole('heading', { name: 'Board', level: 1 }).boundingBox())!.y;
    const laneTop = async () => (await lane(page, 'Inbox').boundingBox())!.y;
    const before = [await headingTop(), await laneTop()];

    await page.route(boardCall, (route) => route.abort('connectionrefused'));
    await page.clock.fastForward(ONE_POLL);
    await expect(note).toBeVisible();
    await expect(kept).toBeVisible();
    await expect(page.getByText('Could not load the board.')).toHaveCount(0);
    expect([await headingTop(), await laneTop()]).toEqual(before);
    await shoot(page, 'board-reconnecting');

    await page.unroute(boardCall);
    await page.clock.fastForward(ONE_POLL);
    await expect(note).toHaveCount(0);
    await expect(kept).toBeVisible();
});

test('a long lane scrolls inside the window, and the lane row scrolls sideways on screen', async ({ page }) => {
    const now = new Date().toISOString();
    for (let n = 1; n <= 45; n++) {
        await openIssue({
            id: 9300 + n, repo: 'gamma', number: n, title: `Long lane card ${n}`, body: 'One of many.', state: 'open',
            author: owner, labels: [], pullRequest: false, createdAt: now, updatedAt: now, closedAt: null,
        });
    }
    await page.goto('/board');
    const inbox = lane(page, 'Inbox');
    await expect(card(inbox, 'Long lane card 45')).toBeAttached();
    const row = inbox.locator('xpath=../..');
    const list = inbox.locator('[data-issue-id]').first().locator('xpath=..');
    const box = (l: Locator) => l.evaluate((e) => ({ scrollWidth: e.scrollWidth, clientWidth: e.clientWidth, scrollHeight: e.scrollHeight, clientHeight: e.clientHeight, scrollLeft: e.scrollLeft, scrollTop: e.scrollTop, bottom: e.getBoundingClientRect().bottom }));

    // The page never scrolls on a wide screen. The row and its scrollbar end inside the window, and the long lane scrolls its own cards.
    const doc = await page.evaluate(() => ({ height: document.documentElement.scrollHeight, viewport: window.innerHeight }));
    expect(doc.height).toBe(doc.viewport);
    const wide = await box(row);
    expect(wide.bottom).toBeLessThanOrEqual(doc.viewport);
    expect(wide.scrollWidth).toBeGreaterThan(wide.clientWidth);
    const inner = await box(list);
    expect(inner.scrollHeight).toBeGreaterThan(inner.clientHeight);
    await expect(inbox.getByRole('heading', { name: 'Inbox' })).toBeInViewport();
    await shoot(page, 'board-long-lane');

    // A card held near the bottom of the long lane scrolls the lane, and near the right edge it scrolls the row.
    const first = card(inbox, 'Long lane card');
    const from = (await first.first().boundingBox())!;
    const listBox = (await list.boundingBox())!;
    await page.mouse.move(from.x + from.width / 2, from.y + from.height / 2);
    await page.mouse.down();
    await page.mouse.move(from.x + from.width / 2, listBox.y + listBox.height - 5, { steps: 10 });
    await expect.poll(async () => (await box(list)).scrollTop).toBeGreaterThan(0);
    const rowBox = (await row.boundingBox())!;
    await page.mouse.move(rowBox.x + rowBox.width - 5, rowBox.y + 100, { steps: 10 });
    await expect.poll(async () => (await box(row)).scrollLeft).toBeGreaterThan(0);
    await page.keyboard.press('Escape');
    await page.mouse.up();

    // A keyboard move into the Done lane, out of view to the right, brings it into view. Escape puts the card back.
    await row.evaluate((e) => e.scrollTo({ left: 0 }));
    const picked = card(lane(page, 'Next'), 'Login page is slow');
    await picked.focus();
    await page.keyboard.press('Space');
    await expect(picked).toHaveAttribute('aria-pressed', 'true');
    await expect(async () => {
        await page.keyboard.press('ArrowRight');
        await expect(card(lane(page, 'Done'), 'Login page is slow')).toBeInViewport({ timeout: 1000 });
    }).toPass({ timeout: 10_000 });
    expect((await box(row)).scrollLeft).toBeGreaterThan(0);
    await page.keyboard.press('Escape');
    await expect(card(lane(page, 'Next'), 'Login page is slow')).toBeVisible();

    // On a phone each lane is capped below the window height and scrolls its own cards, so the row's scrollbar fits on screen.
    await page.setViewportSize({ width: 390, height: 844 });
    await row.evaluate((e) => e.scrollTo({ left: 0 }));
    await row.evaluate((e) => e.scrollIntoView({ block: 'start' }));
    const phone = await box(row);
    expect(phone.bottom).toBeLessThanOrEqual(844);
    const phoneList = await box(list);
    expect(phoneList.scrollHeight).toBeGreaterThan(phoneList.clientHeight);
    const dir = process.env.E2E_SCREENSHOT_DIR;
    if (dir) await page.screenshot({ path: join(dir, 'board-phone-390.png') });

    // The owner's new issues are in the inbox too. Triaging them leaves the later suites an empty inbox.
    await page.setViewportSize({ width: 1280, height: 900 });
    await page.goto('/');
    await expect(page.getByRole('list', { name: 'Inbox items' }).getByRole('listitem')).toHaveCount(45);
    await page.getByRole('checkbox', { name: 'Select all on this page' }).check();
    await page.getByRole('button', { name: 'Mark triaged' }).click();
    await expect(page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: /^Inbox/ })).toHaveText('Inbox');
});

/** Drags a card by mouse to a point, drops it once the board is ready for it there, and waits for the saved move. Returns the PUT body. */
async function dragTo(page: Page, dragged: Locator, to: { x: number; y: number }, ready: () => Promise<unknown>) {
    await dragged.scrollIntoViewIfNeeded();
    await dragged.hover({ trial: true });
    const from = (await dragged.boundingBox())!;
    await page.mouse.move(from.x + from.width / 2, from.y + from.height / 2);
    await page.mouse.down();
    await page.mouse.move(to.x, to.y, { steps: 10 });
    await holdUntil(page, to, ready);
    const put = page.waitForRequest((r) => r.url().includes('/api/board/cards/') && r.method() === 'PUT');
    const saved = savedMove(page);
    await page.mouse.up();
    const body = (await put).postDataJSON();
    await saved;
    return body;
}

/** Picks a card up with Space and presses a key until the check passes. dnd-kit can miss a key pressed right after the pickup. */
async function pickAndPress(page: Page, picked: Locator, key: string, check: () => Promise<void>) {
    await picked.focus();
    await page.keyboard.press('Space');
    await expect(picked).toHaveAttribute('aria-pressed', 'true');
    await expect(async () => {
        await page.keyboard.press(key);
        await check();
    }).toPass({ timeout: 10_000 });
}

test('a folded column stays folded after a reload and takes a dragged card at its top', async ({ page }) => {
    await page.goto('/board');
    const next = lane(page, 'Next');
    const doing = lane(page, 'Doing');
    await expect(next.locator('[data-issue-id]').first()).toBeVisible();
    const before = await order(next);

    // Two cards in Doing, the lane after Next.
    const inDoing = (n: number) => () => expect(doing.locator('[data-issue-id]')).toHaveCount(n, { timeout: 1000 });
    const placeholder = (await doing.getByText('No issues').boundingBox())!;
    await dragTo(page, card(lane(page, 'Inbox'), 'Write the release notes'), { x: placeholder.x + placeholder.width / 2, y: placeholder.y + placeholder.height / 2 }, inDoing(1));
    const firstInDoing = (await doing.locator('[data-issue-id]').first().boundingBox())!;
    await dragTo(page, card(lane(page, 'Inbox'), 'Long lane card 45'), { x: firstInDoing.x + firstInDoing.width / 2, y: firstInDoing.y + firstInDoing.height - 4 }, inDoing(2));
    const [a, b] = await order(doing);
    expect([a, b].every(Boolean)).toBe(true);

    // The arrow keys still reorder an open lane of two cards.
    const keySaved = savedMove(page);
    await pickAndPress(page, doing.locator(`[data-issue-id="${a}"]`), 'ArrowDown', () => expect.poll(() => order(doing), { timeout: 1000 }).toEqual([b, a]));
    await page.keyboard.press('Space');
    await keySaved;
    expect(await order(doing)).toEqual([b, a]);
    expect(await order(next)).toEqual(before);

    await next.getByRole('button', { name: 'Fold Next' }).click();
    const unfold = next.getByRole('button', { name: 'Unfold Next' });
    await expect(unfold).toHaveAttribute('aria-expanded', 'false');
    await expect(unfold).toBeFocused();
    await expect(next.locator('[data-issue-id]')).toHaveCount(0);

    await page.reload();
    await expect(unfold).toHaveAttribute('aria-expanded', 'false');
    await expect(next.getByRole('heading', { name: 'Next' })).toBeVisible();
    await expect(next).toContainText(String(before.length));
    await expect(next.locator('[data-issue-id]')).toHaveCount(0);
    const widths = await page.evaluate(() => ({ scroll: document.documentElement.scrollWidth, client: document.documentElement.clientWidth }));
    expect(widths.scroll).toBe(widths.client);
    expect((await next.boundingBox())!.width).toBeLessThan(60);

    // A card dropped anywhere on the strip goes to the top of the folded column.
    const id = await card(lane(page, 'Inbox'), 'Plan the next release').getAttribute('data-issue-id');
    const strip = (await next.boundingBox())!;
    const body = await dragTo(page, card(lane(page, 'Inbox'), 'Plan the next release'), { x: strip.x + strip.width / 2, y: strip.y + strip.height / 2 }, () =>
        expect(next).toHaveClass(/bg-blue-50/, { timeout: 1000 }),
    );
    expect(body).toMatchObject({ aboveIssueId: null, belowIssueId: null, top: true });
    await expect(next).toContainText(String(before.length + 1));
    await expect(card(lane(page, 'Inbox'), 'Plan the next release')).toHaveCount(0);

    // An arrow key step goes onto the strip, not past it to the cards in Doing, and the drop goes to the top as well.
    const picked = card(lane(page, 'Inbox'), 'Cannot save my settings');
    const pickedId = await picked.getAttribute('data-issue-id');
    await pickAndPress(page, picked, 'ArrowRight', () => expect(next).toHaveClass(/bg-blue-50/, { timeout: 1000 }));
    await expect(doing).not.toHaveClass(/bg-blue-50/);
    expect(await order(doing)).toEqual([b, a]);
    const keyPut = page.waitForRequest((r) => r.url().includes(`/api/board/cards/${pickedId}`) && r.method() === 'PUT');
    const stripSaved = savedMove(page);
    await page.keyboard.press('Space');
    expect((await keyPut).postDataJSON()).toMatchObject({ aboveIssueId: null, belowIssueId: null, top: true });
    await stripSaved;
    await expect(next).toContainText(String(before.length + 2));

    // On a phone the strip still shows its button, and the page does not scroll sideways.
    const dir = process.env.E2E_SCREENSHOT_DIR;
    if (dir) await page.screenshot({ path: join(dir, 'board-folded-1280.png') });
    await page.setViewportSize({ width: 390, height: 844 });
    await next.locator('xpath=../..').evaluate((e) => e.scrollIntoView({ block: 'start' }));
    await expect(unfold).toBeInViewport();
    expect(await page.evaluate(() => document.documentElement.scrollWidth === document.documentElement.clientWidth)).toBe(true);
    if (dir) await page.screenshot({ path: join(dir, 'board-folded-390.png') });
    await page.setViewportSize({ width: 1280, height: 900 });

    await unfold.click();
    await expect.poll(() => order(next)).toEqual([pickedId, id, ...before]);
});

test('a card dragged over a taller card in its lane moves once, when the pointer reaches its landing spot', async ({ page }) => {
    await page.goto('/board');
    const next = lane(page, 'Next');
    await expect(next.locator('[data-issue-id="9101"]')).toBeVisible();
    const ids = await order(next);
    // The bug label gives this card a row more than the card above it.
    const tallIndex = ids.indexOf('9101');
    expect(tallIndex).toBeGreaterThan(0);
    const shortId = ids[tallIndex - 1]!;
    const short = (await next.locator(`[data-issue-id="${shortId}"]`).boundingBox())!;
    const tall = (await next.locator('[data-issue-id="9101"]').boundingBox())!;
    const gap = tall.y - (short.y + short.height);
    // Inside the tall card, above where the short card lands. The tall card still covers this spot once they swap.
    const stillCovered = tall.y + tall.height - short.height - gap;
    expect(stillCovered - tall.y).toBeGreaterThan(8);
    const x = tall.x + tall.width / 2;
    const over = { x, y: (tall.y + stillCovered) / 2 };
    const landing = { x, y: tall.y + tall.height - short.height / 2 };

    // Counts every order the lane shows, a frame at a time.
    const list = next.locator('[data-issue-id]').first().locator('xpath=..');
    await list.evaluate((el) => {
        const w = window as unknown as { laneOrders: string[] };
        const read = () => Array.from(el.querySelectorAll<HTMLElement>('[data-issue-id]'), (e) => e.dataset.issueId).join(',');
        w.laneOrders = [read()];
        const sample = () => {
            const now = read();
            if (now !== w.laneOrders.at(-1)) w.laneOrders.push(now);
            requestAnimationFrame(sample);
        };
        requestAnimationFrame(sample);
    });
    const orders = () => page.evaluate(() => (window as unknown as { laneOrders: string[] }).laneOrders);

    const start = { x: short.x + short.width / 2, y: short.y + short.height / 2 };
    await page.mouse.move(start.x, start.y);
    await page.mouse.down();
    const picked = { x: start.x, y: start.y + 8 };
    await page.mouse.move(picked.x, picked.y, { steps: 2 });
    const overlay = page.locator('[data-dnd-dragging]');
    await expect(overlay).toBeVisible();
    await follow(page, overlay, picked, over);
    // A swap back and forth needs no pointer move, so the pointer stays a while before the orders are read.
    await page.waitForTimeout(500);
    expect(await orders()).toHaveLength(1);

    await follow(page, overlay, over, landing);
    const swapped = ids.toSpliced(tallIndex - 1, 2, '9101', shortId);
    await expect.poll(() => order(next)).toEqual(swapped);
    await page.waitForTimeout(500);
    expect(await orders()).toEqual([ids.join(','), swapped.join(',')]);

    const saved = savedMove(page);
    await page.mouse.up();
    await saved;
    await page.reload();
    await expect.poll(() => order(lane(page, 'Next'))).toEqual(swapped);

    // Over the lane header the last card goes to the top of its lane.
    const lastId = swapped.at(-1)!;
    const header = (await lane(page, 'Next').getByRole('heading', { name: 'Next' }).boundingBox())!;
    await dragTo(page, lane(page, 'Next').locator(`[data-issue-id="${lastId}"]`), { x: header.x + header.width / 2, y: header.y + header.height / 2 }, () =>
        expect.poll(async () => (await order(lane(page, 'Next')))[0], { timeout: 1000 }).toBe(lastId),
    );
    await page.reload();
    await expect.poll(() => order(lane(page, 'Next'))).toEqual([lastId, ...swapped.slice(0, -1)]);

    // In a long lane scrolled to its end, the first card is out of view and the header still takes the card to the top.
    const inbox = lane(page, 'Inbox');
    const inboxList = inbox.locator('[data-issue-id]').first().locator('xpath=..');
    await inboxList.evaluate((e) => e.scrollTo({ top: e.scrollHeight }));
    const bottomId = (await order(inbox)).at(-1)!;
    const inboxHeader = (await inbox.getByRole('heading', { name: 'Inbox' }).boundingBox())!;
    await dragTo(page, inbox.locator(`[data-issue-id="${bottomId}"]`), { x: inboxHeader.x + inboxHeader.width / 2, y: inboxHeader.y + inboxHeader.height / 2 }, () =>
        expect.poll(async () => (await order(lane(page, 'Inbox')))[0], { timeout: 1000 }).toBe(bottomId),
    );
    await page.reload();
    await expect.poll(async () => (await order(lane(page, 'Inbox')))[0]).toBe(bottomId);
});

test.describe('on a touch screen', () => {
    test.use({ hasTouch: true });

    /** Sends one touch through Chromium's input pipeline, so the browser scrolls and fires pointer events as on a phone. */
    async function touch(page: Page) {
        const cdp = await page.context().newCDPSession(page);
        const send = (type: 'touchStart' | 'touchMove' | 'touchEnd', x: number, y: number) =>
            cdp.send('Input.dispatchTouchEvent', { type, touchPoints: type === 'touchEnd' ? [] : [{ x, y }] });
        return {
            start: (x: number, y: number) => send('touchStart', x, y),
            async moveTo(from: { x: number; y: number }, to: { x: number; y: number }, steps: number) {
                for (let i = 1; i <= steps; i++) {
                    await send('touchMove', from.x + ((to.x - from.x) * i) / steps, from.y + ((to.y - from.y) * i) / steps);
                }
            },
            end: () => send('touchEnd', 0, 0),
        };
    }

    const center = (box: { x: number; y: number; width: number; height: number }) => ({ x: box.x + box.width / 2, y: box.y + box.height / 2 });

    test('a swipe over a card scrolls the long lane and moves nothing', async ({ page }) => {
        const puts: string[] = [];
        page.on('request', (r) => {
            if (r.method() === 'PUT' && r.url().includes('/api/board/cards/')) puts.push(r.url());
        });
        await page.goto('/board');
        const inbox = lane(page, 'Inbox');
        const first = inbox.locator('[data-issue-id]').first();
        await expect(first).toHaveAttribute('aria-pressed', 'false');
        const list = first.locator('xpath=..');
        expect(await list.evaluate((e) => e.scrollTop)).toBe(0);

        const from = center((await first.boundingBox())!);
        const finger = await touch(page);
        await finger.start(from.x, from.y);
        await finger.moveTo(from, { x: from.x, y: from.y - 250 }, 5);
        await finger.end();

        await expect.poll(() => list.evaluate((e) => e.scrollTop)).toBeGreaterThan(0);
        await expect(first).toHaveAttribute('aria-pressed', 'false');
        await page.waitForTimeout(500);
        expect(puts).toEqual([]);
    });

    test('a held card drags to another lane', async ({ page }) => {
        await page.goto('/board');
        const inbox = lane(page, 'Inbox');
        const held = inbox.locator('[data-issue-id]').first();
        const id = await held.getAttribute('data-issue-id');
        const from = center((await held.boundingBox())!);
        const to = center((await lane(page, 'Next').locator('[data-issue-id]').last().boundingBox())!);

        const finger = await touch(page);
        await finger.start(from.x, from.y);
        await page.waitForTimeout(300);
        await expect(held).toHaveAttribute('aria-pressed', 'true');
        const spot = { x: to.x, y: to.y + 20 };
        await finger.moveTo(from, spot, 10);
        // A slow machine renders the card in Next after the last move, so the finger stays until it is there.
        await expect(async () => {
            await finger.moveTo(spot, { x: spot.x + 1, y: spot.y }, 1);
            await finger.moveTo({ x: spot.x + 1, y: spot.y }, spot, 1);
            await expect(lane(page, 'Next').locator(`[data-issue-id="${id}"]`)).toBeAttached({ timeout: 1000 });
        }).toPass({ timeout: 10_000 });
        const saved = savedMove(page);
        await finger.end();
        await saved;
        await expect(lane(page, 'Next').locator(`[data-issue-id="${id}"]`)).toBeVisible();
    });
});
