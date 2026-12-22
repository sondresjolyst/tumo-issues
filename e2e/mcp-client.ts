// Connects to the MCP endpoint as Claude Code does: a loopback listener for the code, PKCE, the sign-in and consent
// pages in the browser, and the token request with Claude Code's real client ID. The API fetches that client
// metadata document from claude.ai, so the run needs internet.
import { createHash, randomBytes } from 'node:crypto';
import { createServer } from 'node:http';
import type { AddressInfo } from 'node:net';
import type { Page } from '@playwright/test';
import { Client } from '@modelcontextprotocol/sdk/client/index.js';
import { StreamableHTTPClientTransport } from '@modelcontextprotocol/sdk/client/streamableHttp.js';
import { expect, shoot } from './fixtures';

export const CLIENT_ID = 'https://claude.ai/oauth/claude-code-client-metadata';

export const mcpUrl = () => {
    const value = process.env.E2E_MCP_URL;
    if (!value) throw new Error('E2E_MCP_URL is not set. Run the suites through e2e/run.mjs.');
    return value;
};

/** A sign-in started in the browser, waiting on the login page. */
export interface PendingConnect {
    /** Resolves with the code the loopback listener receives. */
    code: Promise<string>;
    redirectUri: string;
    verifier: string;
    close: () => void;
}

/** Starts the loopback listener and opens the authorize URL, which lands on the login page. */
export async function openLogin(page: Page, scope: string): Promise<PendingConnect> {
    const state = randomBytes(16).toString('base64url');
    const verifier = randomBytes(32).toString('base64url');
    const challenge = createHash('sha256').update(verifier).digest('base64url');

    let received: (code: string) => void = () => {};
    let refused: (error: Error) => void = () => {};
    const code = new Promise<string>((resolve, reject) => {
        received = resolve;
        refused = reject;
    });
    const listener = createServer((req, res) => {
        const url = new URL(req.url ?? '/', 'http://localhost');
        if (url.pathname !== '/callback') {
            res.writeHead(url.pathname === '/favicon.ico' ? 204 : 404).end();
            return;
        }
        res.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8' }).end('<!doctype html><title>Connected</title><p>You can close this window.</p>');
        const answered = url.searchParams.get('code');
        if (url.searchParams.get('state') !== state || !answered) refused(new Error(`The callback came back without a code: ${url.search}`));
        else received(answered);
    });
    await new Promise<void>((resolve) => listener.listen(0, '127.0.0.1', resolve));
    const redirectUri = `http://localhost:${(listener.address() as AddressInfo).port}/callback`;

    const authorize = new URL('/oauth/authorize', mcpUrl());
    for (const [key, value] of Object.entries({
        response_type: 'code',
        client_id: CLIENT_ID,
        redirect_uri: redirectUri,
        scope,
        state,
        code_challenge: challenge,
        code_challenge_method: 'S256',
        resource: `${mcpUrl()}/mcp`,
    })) {
        authorize.searchParams.set(key, value);
    }
    await page.goto(authorize.toString());
    await expect(page.getByRole('link', { name: 'Sign in with GitHub' })).toBeVisible();
    return { code, redirectUri, verifier, close: () => listener.close() };
}

/**
 * Signs in as the owner through the login page and the fake GitHub, approves the consent page and returns the
 * tokens. With screenshots set, the login and consent pages are shot at 390, 768 and 1280 wide.
 */
export async function connect(page: Page, scope: string, screenshots = false): Promise<{ accessToken: string; refreshToken: string }> {
    const pending = await openLogin(page, scope);
    try {
        // GitHub is the only way in, so the page has no password form.
        await expect(page.locator('input[type="password"]')).toHaveCount(0);
        if (screenshots) await shoot(page, 'mcp-login');
        await page.getByRole('link', { name: 'Sign in with GitHub' }).click();
        await expect(page.getByRole('heading', { name: 'Authorize Tumo Issues' })).toBeVisible();
        await page.getByRole('link', { name: 'Authorize as owner' }).click();

        const readOnly = !scope.split(' ').includes('content:write');
        await expect(page.getByText(readOnly
            ? 'Claude Code can read your issues, inbox, board and rules. It cannot change anything.'
            : 'Claude Code can read your issues, inbox, board and rules. It can triage, plan and label issues, comment, and close or reopen issues on GitHub as you.')).toBeVisible();
        if (screenshots) await shoot(page, 'mcp-consent');
        await page.getByRole('button', { name: 'Allow' }).click();
        const code = await pending.code;

        const answer = await fetch(`${mcpUrl()}/oauth/token`, {
            method: 'POST',
            body: new URLSearchParams({
                grant_type: 'authorization_code',
                client_id: CLIENT_ID,
                code,
                redirect_uri: pending.redirectUri,
                code_verifier: pending.verifier,
            }),
        });
        const tokens = (await answer.json()) as { access_token?: string; refresh_token?: string; error?: string };
        expect(answer.status, JSON.stringify(tokens)).toBe(200);
        return { accessToken: tokens.access_token!, refreshToken: tokens.refresh_token! };
    } finally {
        pending.close();
    }
}

/** An MCP client on the Streamable HTTP transport that sends the access token. */
export async function openClient(accessToken: string): Promise<Client> {
    const client = new Client({ name: 'tumo-issues-e2e', version: '1.0.0' });
    const transport = new StreamableHTTPClientTransport(new URL(`${mcpUrl()}/mcp`), {
        requestInit: { headers: { Authorization: `Bearer ${accessToken}` } },
    });
    await client.connect(transport);
    return client;
}
