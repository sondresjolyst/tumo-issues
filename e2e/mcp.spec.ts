import { join } from 'node:path';
import type { Client } from '@modelcontextprotocol/sdk/client/index.js';
import { customer, owner } from './fake-github';
import { expect, test } from './fixtures';
import { connect, mcpUrl, openClient, openLogin } from './mcp-client';
import { addComment, openIssue, recordedWrites, revokeOwnerTokens } from './webhook';

test.describe.configure({ mode: 'serial' });

const READ_TOOLS = ['get_board', 'get_bulk_run', 'get_issue', 'get_runner_status', 'get_write', 'list_columns', 'list_inbox', 'list_issues', 'list_labels', 'list_repos', 'list_rules'];
const WRITE_TOOLS = ['add_label', 'bulk_action', 'close_issue', 'comment', 'mark_triaged', 'move_card', 'remove_label', 'reopen_issue', 'update_plan'];

// The owner's own issue, so the "Customer issues" rule from the rules suite leaves its labels and column alone.
const ISSUE = { id: 9120, repo: 'alpha', number: 11, title: 'Add a dark mode to the report page' };
const REPLY = 'Thanks. This is planned for the next release.';

let writer: { accessToken: string; client: Client };
let reader: { accessToken: string; client: Client };

const toolNames = async (client: Client) => (await client.listTools()).tools.map((t) => t.name).sort();

/** Calls a tool and returns its JSON answer. A refusal fails the test with the tool's text. */
async function call<T>(client: Client, name: string, args: Record<string, unknown> = {}): Promise<T> {
    const result = await client.callTool({ name, arguments: args });
    const text = (result.content as { type: string; text: string }[])[0].text;
    expect(result.isError, `${name} answered: ${text}`).toBeFalsy();
    return JSON.parse(text) as T;
}

/** A raw tools/list with the token, for the status code the SDK client would turn into an exception. */
const rawToolsList = (accessToken: string) =>
    fetch(`${mcpUrl()}/mcp`, {
        method: 'POST',
        headers: { Authorization: `Bearer ${accessToken}`, 'Content-Type': 'application/json', Accept: 'application/json, text/event-stream' },
        body: JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list', params: {} }),
    });

test.afterAll(async () => {
    await writer?.client.close();
    await reader?.client.close();
});

test('a read-only connection lists no write tools and cannot write', async ({ page }) => {
    const { accessToken } = await connect(page, 'content:read');
    reader = { accessToken, client: await openClient(accessToken) };
    expect(await toolNames(reader.client)).toEqual(READ_TOOLS);

    const before = (await recordedWrites()).length;
    await expect(reader.client.callTool({ name: 'add_label', arguments: { issueId: 9101, label: 'customer' } })).rejects.toThrow(/Access forbidden/);
    expect((await recordedWrites()).slice(before)).toEqual([]);
});

test('an agent connected through GitHub reads the inbox and labels, comments and plans as the owner', async ({ page }) => {
    const now = new Date().toISOString();
    await openIssue({ ...ISSUE, body: 'The page is too bright at night.', state: 'open', author: owner, labels: [], pullRequest: false, createdAt: now, updatedAt: now, closedAt: null });
    await addComment({ id: 7320, repo: ISSUE.repo, number: ISSUE.number, author: customer, body: 'Please, my eyes hurt.', createdAt: now, updatedAt: now });

    // The owner's tokens stop working, so a write that reaches GitHub used the token of the MCP sign-in.
    await revokeOwnerTokens();
    const { accessToken } = await connect(page, 'content:read content:write', true);
    writer = { accessToken, client: await openClient(accessToken) };
    expect(await toolNames(writer.client)).toEqual([...READ_TOOLS, ...WRITE_TOOLS].sort());

    const inbox = await call<{ items: { issueId: number; kind: string; actorLogin: string }[] }>(writer.client, 'list_inbox');
    expect(inbox.items.filter((i) => i.issueId === ISSUE.id).map((i) => i.actorLogin).sort()).toEqual(['customer', 'owner']);
    const issue = await call<{ title: string; commentCount: number; comments: { authorLogin: string; body: string }[] }>(writer.client, 'get_issue', { issueId: ISSUE.id });
    expect(issue.title).toBe(ISSUE.title);
    expect(issue.commentCount).toBe(1);
    expect(issue.comments).toEqual([expect.objectContaining({ authorLogin: 'customer', body: 'Please, my eyes hurt.' })]);

    const before = (await recordedWrites()).length;
    expect(await call<{ status: string }>(writer.client, 'add_label', { issueId: ISSUE.id, label: 'Customer' })).toMatchObject({ status: 'done' });
    expect(await call<{ status: string }>(writer.client, 'comment', { issueId: ISSUE.id, body: REPLY })).toMatchObject({ status: 'done' });
    expect((await recordedWrites()).slice(before)).toEqual([
        { method: 'POST', path: `/repos/owner/alpha/issues/${ISSUE.number}/labels`, body: { labels: ['customer'] }, login: 'owner' },
        { method: 'POST', path: `/repos/owner/alpha/issues/${ISSUE.number}/comments`, body: { body: REPLY }, login: 'owner' },
    ]);

    const columns = await call<{ id: number; name: string }[]>(writer.client, 'list_columns');
    const next = columns.find((c) => c.name === 'Next')!;
    expect(await call<{ columnId: number }>(writer.client, 'move_card', { issueId: ISSUE.id, columnId: next.id })).toMatchObject({ columnId: next.id });
    await page.goto('/board');
    await expect(page.getByRole('region', { name: 'Next column' }).getByRole('button', { name: new RegExp(ISSUE.title) })).toBeVisible();
});

test('a GitHub account that is not on the allowlist cannot connect', async ({ page, guard }) => {
    // The no access page answers 403, which the browser reports.
    guard.allow(/status of 403 .*\/oauth\/external\/github\/callback\?/);
    const pending = await openLogin(page, 'content:read');
    try {
        await page.getByRole('link', { name: 'Sign in with GitHub' }).click();
        await page.getByRole('link', { name: 'Authorize as stranger' }).click();
        await expect(page.getByRole('heading', { name: 'No access' })).toBeVisible();
        await expect(page.getByText('Your account cannot connect apps to Tumo Issues. Sign in with another account.')).toBeVisible();
    } finally {
        pending.close();
    }
});

test('Settings lists the connections, and a removed one loses access at once', async ({ page }) => {
    const listed = page.waitForResponse((r) => r.request().method() === 'GET' && new URL(r.url()).pathname === '/api/mcp/connections');
    await page.goto('/settings');
    // The read-only and the writing consent of one client are two connections, each with the scopes it was given.
    const connections = (await (await listed).json()) as { scopes: string[] }[];
    expect(connections.map((c) => c.scopes)).toEqual([['content:read', 'content:write'], ['content:read']]);
    const section = page.getByRole('region', { name: 'AI connections' });
    await expect(section.getByText(`${mcpUrl()}/mcp`, { exact: true })).toBeVisible();
    const command = section.getByText(`claude mcp add --transport http tumo-issues ${mcpUrl()}/mcp`, { exact: true });
    await expect(command).toBeVisible();
    // One line at 1280 wide, not a block stretched to the address row's flex basis.
    expect((await command.boundingBox())!.height).toBeLessThan(60);
    const rows = section.getByRole('list', { name: 'AI clients' }).getByRole('listitem');
    await expect(rows).toHaveCount(2);
    await expect(rows.first()).toHaveText(/^Claude Code · claude\.ai · connected .* · last used /);
    await expect(rows.first().getByText('Read and change issues', { exact: true })).toBeVisible();
    await expect(section.getByRole('listitem', { name: 'Claude Code, Read only' }).getByText('Read only', { exact: true })).toBeVisible();

    const dir = process.env.E2E_SCREENSHOT_DIR;
    if (dir) {
        for (const width of [390, 1280]) {
            await page.setViewportSize({ width, height: 900 });
            await page.waitForTimeout(150);
            expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), `settings scrolls sideways at ${width}`).toBe(true);
            await section.screenshot({ path: join(dir, `settings-ai-${width}.png`) });
        }
    }

    // Newest first, so the first row is the connection that may write.
    await rows.first().getByRole('button', { name: 'Remove Claude Code, Read and change issues' }).click();
    const dialog = page.getByRole('dialog', { name: 'Remove the Read and change issues connection of Claude Code?' });
    await expect(dialog.getByText('This connection stops working at once. The other connection of Claude Code keeps its access.')).toBeVisible();
    if (dir) await page.screenshot({ path: join(dir, 'settings-ai-remove-1280.png') });
    await dialog.getByRole('button', { name: 'Remove', exact: true }).click();
    await expect(dialog).toHaveCount(0);
    await expect(rows).toHaveCount(1);

    expect((await rawToolsList(writer.accessToken)).status).toBe(401);
    expect(await toolNames(reader.client)).toEqual(READ_TOOLS);
    await page.reload();
    await expect(rows).toHaveCount(1);
});
