import { expectedRepoRows, owner } from './fake-github';
import { expect, shoot, test } from './fixtures';
import { editIssue } from './webhook';

test('the repos page matches the fake GitHub and shows live webhooks', async ({ page }) => {
    // A delivery that changes no inbox entry, so the untriaged counts stay at zero.
    await editIssue('alpha', 2);
    const rows = expectedRepoRows();

    await page.goto('/repos');
    await expect(page.getByRole('heading', { name: 'Repos', level: 1 })).toBeVisible();
    await expect(page.getByText(/^Webhooks live · /)).toBeVisible();
    // The sidebar shows the owner's GitHub avatar, and the fixture fails the test if the CSP blocks it.
    await expect(page.getByRole('navigation', { name: 'Main' }).locator('img')).toHaveAttribute(
        'src',
        `https://avatars.githubusercontent.com/u/${owner.id}?s=64`,
    );

    // Each total is a card with its label and then its number.
    const total = (label: string) =>
        page.locator('div.rounded-xl.p-4').filter({ has: page.getByText(label, { exact: true }) }).locator('div').nth(1);
    await expect(total('Open issues')).toHaveText(String(rows.reduce((n, r) => n + r.open, 0)));
    await expect(total('Untriaged')).toHaveText('0');
    await expect(total('Waiting on your reply')).toHaveText(String(rows.reduce((n, r) => n + r.noReply, 0)));
    await expect(total('Repos')).toHaveText(String(rows.length));

    // One row per listed repo, those waiting on a reply first and then by name. The archived repo is left out.
    // No issue is untriaged here, so the untriaged count does not decide the order.
    const byName = (a: { name: string }, b: { name: string }) => a.name.localeCompare(b.name);
    const attention = [...rows].sort((a, b) => b.noReply - a.noReply || byName(a, b));
    const body = page.locator('tbody tr');
    await expect(body).toHaveCount(rows.length);
    for (const header of await page.getByRole('columnheader').all()) await expect(header).not.toHaveAttribute('aria-sort');
    for (const [index, expected] of attention.entries()) {
        await expect(body.nth(index).getByRole('cell')).toHaveText([
            `${expected.name} ${expected.private ? 'private' : 'public'}`,
            String(expected.open),
            '0',
            String(expected.noReply),
            expected.oldestOpen,
            expected.open === 0 ? 'None' : /ago$|^yesterday$/,
        ]);
    }
    await expect(page.getByRole('link', { name: 'alpha', exact: true })).toHaveAttribute('href', '/issues?repos=501');
    await shoot(page, 'repos');

    // A header sorts by its column, most first, and the sort survives a reload.
    const repoNames = () => body.locator('td:first-child a');
    const byOpen = [...rows].sort((a, b) => b.open - a.open || byName(a, b)).map((r) => r.name);
    await page.getByRole('button', { name: 'Open', exact: true }).click();
    await expect(page).toHaveURL(/\/repos\?sort=open&dir=desc$/);
    await expect(page.getByRole('columnheader', { name: 'Open', exact: true })).toHaveAttribute('aria-sort', 'descending');
    await expect(repoNames()).toHaveText(byOpen);
    await page.reload();
    await expect(page.getByRole('columnheader', { name: 'Open', exact: true })).toHaveAttribute('aria-sort', 'descending');
    await expect(repoNames()).toHaveText(byOpen);
    await shoot(page, 'repos-sorted');
});
