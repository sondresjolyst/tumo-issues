// The page every suite uses. It fails the test on a console error, a page error or a CSP violation, and it
// takes the full-page screenshots at the three widths.
import { mkdirSync } from 'node:fs';
import { join } from 'node:path';
import { test as base, expect, type Page } from '@playwright/test';

export { expect };

const WIDTHS = [390, 768, 1280];

interface Guard {
    /** Lets a console error through when it matches, for a failure the test causes on purpose. */
    allow: (pattern: RegExp) => void;
}

export const test = base.extend<{ guard: Guard }>({
    guard: [
        async ({ page }, use) => {
            const problems: string[] = [];
            const allowed: RegExp[] = [];
            await page.exposeFunction('__e2eCspViolation', (text: string) => problems.push(`CSP violation: ${text}`));
            await page.addInitScript(() => {
                document.addEventListener('securitypolicyviolation', (e) => {
                    void (window as unknown as { __e2eCspViolation: (t: string) => void }).__e2eCspViolation(
                        `${e.violatedDirective} blocked ${e.blockedURI} on ${location.pathname}`,
                    );
                });
            });
            page.on('console', (message) => {
                if (message.type() !== 'error') return;
                const text = `${message.text()} (${message.location().url})`;
                if (!allowed.some((p) => p.test(text))) problems.push(`console error: ${text}`);
            });
            page.on('pageerror', (error) => problems.push(`page error: ${error.message}`));
            // The fake owner's id belongs to a real GitHub account, so its avatar is a stand-in that needs no network.
            // The browser still checks the Content-Security-Policy before the route answers.
            await page.route('https://avatars.githubusercontent.com/**', (route) =>
                route.fulfill({
                    contentType: 'image/svg+xml',
                    body: '<svg xmlns="http://www.w3.org/2000/svg" width="64" height="64"><rect width="64" height="64" fill="#9ca3af"/></svg>',
                }),
            );
            await use({ allow: (pattern) => allowed.push(pattern) });
            expect(problems, 'console errors, page errors and CSP violations').toEqual([]);
        },
        { auto: true },
    ],
});

/** Full-page screenshots of the current page at 390, 768 and 1280 wide, then back to the starting size. */
export async function shoot(page: Page, name: string): Promise<void> {
    const dir = process.env.E2E_SCREENSHOT_DIR;
    if (!dir) return;
    mkdirSync(dir, { recursive: true });
    const start = page.viewportSize() ?? { width: 1280, height: 900 };
    for (const width of WIDTHS) {
        await page.setViewportSize({ width, height: 900 });
        // Let the layout settle after the resize. A page with an installed clock has no real animation frames.
        await page.waitForTimeout(150);
        expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), `${name} scrolls sideways at ${width}`).toBe(true);
        await page.screenshot({ path: join(dir, `${name}-${width}.png`), fullPage: true });
    }
    await page.setViewportSize(start);
}

/** Signs in through the real login page and the fake authorize page, as one of the fake accounts. */
export async function signIn(page: Page, login: string, start = '/login'): Promise<void> {
    await page.goto(start);
    await page.getByRole('button', { name: 'Sign in with GitHub' }).click();
    await expect(page.getByRole('heading', { name: 'Authorize Tumo Issues' })).toBeVisible();
    await page.getByRole('link', { name: `Authorize as ${login}` }).click();
}
