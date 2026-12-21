import { expect, shoot, signIn, test } from './fixtures';

test('a signed-out visitor goes to the login page', async ({ page }) => {
    await page.goto('/repos');
    await expect(page).toHaveURL(/\/login\?returnTo=%2Frepos$/);
    await expect(page.getByRole('heading', { name: 'Tumo Issues' })).toBeVisible();
    await expect(page.getByRole('button', { name: 'Sign in with GitHub' })).toBeVisible();
    await shoot(page, 'login');
});

test('the owner signs in with GitHub and lands on the inbox', async ({ page }) => {
    await signIn(page, 'owner');
    await expect(page).toHaveURL((url) => url.pathname === '/' && url.search === '');
    await expect(page.getByRole('heading', { name: 'Inbox', level: 1 })).toBeVisible();
    const sidebar = page.getByRole('navigation', { name: 'Main' });
    await expect(sidebar.getByText('owner', { exact: true })).toBeVisible();
    await expect(sidebar.getByRole('button', { name: 'Sign out' })).toBeVisible();
    await shoot(page, 'inbox-empty');

    // The later suites start from this session.
    await page.context().storageState({ path: process.env.E2E_STATE_FILE! });
});

test('a GitHub user not on the allowlist is not let in', async ({ page, guard }) => {
    // The sign-in answer for a refused account is an error status, which the browser logs.
    guard.allow(/status of 401 .*\/api\/auth\/callback\/external/);
    await signIn(page, 'stranger');
    await expect(page.getByText('This account is not allowed to sign in.')).toBeVisible();
    await expect(page.getByRole('link', { name: 'Try again' })).toHaveAttribute('href', '/login');
    await shoot(page, 'login-not-allowed');

    await page.goto('/');
    await expect(page).toHaveURL(/\/login\?returnTo=%2F$/);
});
