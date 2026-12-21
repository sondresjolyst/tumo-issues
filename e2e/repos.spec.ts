import { expectedRepoRows } from './fake-github';
import { expect, shoot, test } from './fixtures';
import { editIssue } from './webhook';

test('the repos page matches the fake GitHub and shows live webhooks', async ({ page }) => {
    // A delivery that changes no inbox entry, so the untriaged counts stay at zero.
    await editIssue('alpha', 2);
    const rows = expectedRepoRows();

    await page.goto('/repos');
    await expect(page.getByRole('heading', { name: 'Repos', level: 1 })).toBeVisible();
    await expect(page.getByText(/^Webhooks live · /)).toBeVisible();

    // Each total is a card with its label and then its number.
    const total = (label: string) =>
        page.locator('div.rounded-xl.p-4').filter({ has: page.getByText(label, { exact: true }) }).locator('div').nth(1);
    await expect(total('Open issues')).toHaveText(String(rows.reduce((n, r) => n + r.open, 0)));
    await expect(total('Untriaged')).toHaveText('0');
    await expect(total('Waiting on your reply')).toHaveText(String(rows.reduce((n, r) => n + r.noReply, 0)));
    await expect(total('Repos')).toHaveText(String(rows.length));

    // One row per listed repo, in name order. The archived repo is left out.
    const body = page.locator('tbody tr');
    await expect(body).toHaveCount(rows.length);
    for (const [index, expected] of rows.entries()) {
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
});
