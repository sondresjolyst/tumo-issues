// A fake github.com and api.github.com for the end-to-end run. It serves the OAuth sign-in, the GitHub App
// routes the API reads with, and the write routes the owner acts through. Every value is invented.
// The file uses only syntax Node can strip, so run.mjs imports it without a build step.
import { createServer, type IncomingMessage, type Server, type ServerResponse } from 'node:http';
import type { AddressInfo } from 'node:net';
import { createHash, createVerify, generateKeyPairSync, randomBytes, type KeyObject } from 'node:crypto';

export interface FakeUser {
    id: number;
    login: string;
    name: string | null;
    email: string;
    type: 'User' | 'Bot';
}

export interface FakeRepo {
    id: number;
    name: string;
    private: boolean;
    archived: boolean;
}

export interface FakeLabel {
    name: string;
    color: string;
}

export interface FakeIssue {
    id: number;
    repo: string;
    number: number;
    title: string;
    body: string;
    state: 'open' | 'closed';
    author: FakeUser;
    labels: string[];
    pullRequest: boolean;
    createdAt: string;
    updatedAt: string;
    closedAt: string | null;
}

export interface FakeComment {
    id: number;
    repo: string;
    number: number;
    author: FakeUser;
    body: string;
    createdAt: string;
    updatedAt: string;
}

/** A write the fake received, with the GitHub user its token belongs to. */
export interface RecordedWrite {
    method: string;
    path: string;
    body: unknown;
    login: string;
}

export const owner: FakeUser = { id: 1001, login: 'owner', name: 'Owen Owner', email: 'owner@example.com', type: 'User' };
export const stranger: FakeUser = { id: 2002, login: 'stranger', name: 'Sam Stranger', email: 'stranger@example.com', type: 'User' };
export const customer: FakeUser = { id: 3003, login: 'customer', name: 'Cora Customer', email: 'customer@example.com', type: 'User' };
export const bot: FakeUser = { id: 4004, login: 'helper[bot]', name: null, email: 'bot@example.com', type: 'Bot' };

/** The accounts the authorize page offers. */
export const signInUsers = [owner, stranger];

export const clientId = 'Iv23liE2eFakeClient';
export const appId = '424242';
export const installationId = 77;

const HOUR = 3_600_000;
const DAY = 24 * HOUR;
// An hour off the whole day, so a count of days never sits on a boundary.
const daysAgo = (days: number) => new Date(Date.now() - days * DAY - HOUR).toISOString();

export const repos: FakeRepo[] = [
    { id: 501, name: 'alpha', private: false, archived: false },
    { id: 502, name: 'beta', private: true, archived: false },
    { id: 503, name: 'gamma', private: false, archived: false },
    { id: 504, name: 'old', private: false, archived: true },
];

export const labels: Record<string, FakeLabel[]> = {
    alpha: [
        { name: 'bug', color: 'd73a4a' },
        { name: 'customer', color: '0e8a16' },
        { name: 'question', color: 'cc317c' },
    ],
    beta: [{ name: 'bug', color: 'd73a4a' }],
    gamma: [],
    old: [],
};

const issue = (
    id: number,
    repo: string,
    number: number,
    title: string,
    author: FakeUser,
    createdDaysAgo: number,
    more: Partial<FakeIssue> = {},
): FakeIssue => {
    const createdAt = daysAgo(createdDaysAgo);
    return { id, repo, number, title, body: `${title}. Steps to see it are below.`, state: 'open', author, labels: [], pullRequest: false, createdAt, updatedAt: createdAt, closedAt: null, ...more };
};

/** The issues the first catch-up sync finds. */
export const seedIssues = (): FakeIssue[] => [
    issue(9101, 'alpha', 1, 'The export button does nothing', customer, 10, { labels: ['bug'] }),
    issue(9102, 'alpha', 2, 'Plan the next release', owner, 5),
    issue(9103, 'alpha', 3, 'Old crash on start', customer, 30, { state: 'closed', closedAt: daysAgo(25), updatedAt: daysAgo(25) }),
    issue(9104, 'alpha', 4, 'Bump a dependency', bot, 2, { pullRequest: true }),
    issue(9201, 'beta', 1, 'Login page is slow', customer, 3, { updatedAt: daysAgo(2) }),
    issue(9202, 'beta', 2, 'Wrong total on the invoice', customer, 20, { updatedAt: daysAgo(1) }),
];

export const seedComments = (): FakeComment[] => [
    { id: 7201, repo: 'beta', number: 1, author: owner, body: 'Thanks, I am looking at it.', createdAt: daysAgo(2), updatedAt: daysAgo(2) },
    { id: 7202, repo: 'beta', number: 2, author: owner, body: 'Can you send the invoice number?', createdAt: daysAgo(15), updatedAt: daysAgo(15) },
    { id: 7203, repo: 'beta', number: 2, author: customer, body: 'It is invoice 1042.', createdAt: daysAgo(1), updatedAt: daysAgo(1) },
];

/** What the repos page must show for the seed, before the inbox and panel suites change anything. */
export function expectedRepoRows(issues: FakeIssue[] = seedIssues(), comments: FakeComment[] = seedComments()) {
    return repos
        .filter((r) => !r.archived)
        .sort((a, b) => a.name.localeCompare(b.name))
        .map((r) => {
            const open = issues.filter((i) => i.repo === r.name && !i.pullRequest && i.state === 'open');
            const noReply = open.filter((i) => {
                const notes = comments.filter((c) => c.repo === r.name && c.number === i.number);
                const owners = [i.author.id === owner.id ? i.createdAt : null, ...notes.filter((c) => c.author.id === owner.id).map((c) => c.createdAt)];
                const others = [
                    i.author.id !== owner.id && i.author.type !== 'Bot' ? i.createdAt : null,
                    ...notes.filter((c) => c.author.id !== owner.id && c.author.type !== 'Bot').map((c) => c.createdAt),
                ];
                const lastOwner = owners.filter((t) => t !== null).sort().at(-1) ?? '';
                const lastOther = others.filter((t) => t !== null).sort().at(-1);
                return lastOther !== undefined && lastOther > lastOwner;
            });
            const oldest = [...open].sort((a, b) => a.createdAt.localeCompare(b.createdAt))[0];
            return {
                name: r.name,
                private: r.private,
                open: open.length,
                noReply: noReply.length,
                oldestOpen: oldest ? `#${oldest.number} · ${Math.floor((Date.now() - Date.parse(oldest.createdAt)) / DAY)} days` : 'None',
            };
        });
}

export interface FakeGitHub {
    url: string;
    privateKey: string;
    close: () => Promise<void>;
    /** Requests no route answered, which the run reports as a failure. */
    unhandled: string[];
}

interface CodeGrant {
    user: FakeUser;
    redirectUri: string;
    challenge: string;
}

const token = (prefix: string) => `${prefix}_${randomBytes(18).toString('hex')}`;

function readBody(req: IncomingMessage): Promise<string> {
    return new Promise((resolve, reject) => {
        const chunks: Buffer[] = [];
        req.on('data', (c: Buffer) => chunks.push(c));
        req.on('end', () => resolve(Buffer.concat(chunks).toString('utf8')));
        req.on('error', reject);
    });
}

function send(res: ServerResponse, status: number, body: unknown, headers: Record<string, string> = {}) {
    const text = typeof body === 'string' ? body : JSON.stringify(body);
    res.writeHead(status, { 'Content-Type': typeof body === 'string' ? 'text/html; charset=utf-8' : 'application/json', ...headers });
    res.end(text);
}

const escapeHtml = (s: string) => s.replace(/[&<>"']/g, (c) => `&#${c.charCodeAt(0)};`);

/** Checks an RS256 App JWT like GitHub does: the signature, the issuer and the expiry. */
function validAppJwt(bearer: string | undefined, publicKey: KeyObject): boolean {
    if (!bearer) return false;
    const [head, claims, signature] = bearer.split('.');
    if (!head || !claims || !signature) return false;
    const verify = createVerify('RSA-SHA256');
    verify.update(`${head}.${claims}`);
    if (!verify.verify(publicKey, Buffer.from(signature, 'base64url'))) return false;
    const parsed = JSON.parse(Buffer.from(claims, 'base64url').toString('utf8')) as { iss?: string; exp?: number; iat?: number };
    const now = Date.now() / 1000;
    return parsed.iss === appId && typeof parsed.exp === 'number' && parsed.exp > now && parsed.exp - (parsed.iat ?? 0) <= 600;
}

/** The web app signs in on appOrigin, the MCP sign-in pages on apiOrigin. Both are callback origins of the GitHub App. */
export async function startFakeGitHub(options: { clientSecret: string; appOrigin: string; apiOrigin: string; port?: number }): Promise<FakeGitHub> {
    const { publicKey, privateKey } = generateKeyPairSync('rsa', { modulusLength: 2048 });
    const privatePem = privateKey.export({ type: 'pkcs1', format: 'pem' }).toString();

    const issues = seedIssues();
    const comments = seedComments();
    let nextCommentId = 8000;
    const codes = new Map<string, CodeGrant>();
    const userTokens = new Map<string, FakeUser>();
    const refreshTokens = new Map<string, FakeUser>();
    const installationTokens = new Set<string>();
    const writes: RecordedWrite[] = [];
    // The status the next write to an issue answers with, keyed by repo and number, set by the test run.
    const failNext = new Map<string, number>();
    // How long every write waits before it is answered, set by the test run to watch progress.
    let writeDelayMs = 0;
    const issueKey = (repo: string, number: number) => `${repo}#${number}`;
    const unhandled: string[] = [];
    let base = '';

    const repoJson = (r: FakeRepo) => ({
        id: r.id,
        name: r.name,
        full_name: `${owner.login}/${r.name}`,
        private: r.private,
        archived: r.archived,
        html_url: `${base}/${owner.login}/${r.name}`,
        owner: { id: owner.id, login: owner.login },
        has_issues: true,
    });
    const userJson = (u: FakeUser) => ({ id: u.id, login: u.login, type: u.type });
    const labelsOf = (repo: string, names: string[]) =>
        names.map((n) => labels[repo]?.find((l) => l.name === n) ?? { name: n, color: 'ededed' });
    const issueJson = (i: FakeIssue) => ({
        id: i.id,
        number: i.number,
        title: i.title,
        body: i.body,
        state: i.state,
        state_reason: i.state === 'closed' ? 'completed' : null,
        user: userJson(i.author),
        labels: labelsOf(i.repo, i.labels),
        ...(i.pullRequest ? { pull_request: { merged_at: null } } : {}),
        created_at: i.createdAt,
        updated_at: i.updatedAt,
        closed_at: i.closedAt,
        html_url: `${base}/${owner.login}/${i.repo}/${i.pullRequest ? 'pull' : 'issues'}/${i.number}`,
    });
    const commentJson = (c: FakeComment) => ({
        id: c.id,
        issue_url: `${base}/repos/${owner.login}/${c.repo}/issues/${c.number}`,
        user: userJson(c.author),
        body: c.body,
        created_at: c.createdAt,
        updated_at: c.updatedAt,
    });
    const repoJsonByName = (name: string) => repoJson(repos.find((r) => r.name === name)!);

    /** One page of a list sorted by update time, with GitHub's since, per_page and page parameters. */
    const page = <T extends { updatedAt: string }>(items: T[], query: URLSearchParams) => {
        const since = query.get('since');
        const sorted = items.filter((i) => !since || i.updatedAt >= since).sort((a, b) => a.updatedAt.localeCompare(b.updatedAt));
        const perPage = Number(query.get('per_page') ?? 30);
        const pageNo = Number(query.get('page') ?? 1);
        return sorted.slice((pageNo - 1) * perPage, pageNo * perPage);
    };

    const bearerOf = (req: IncomingMessage) => /^(?:Bearer|token) (.+)$/.exec(req.headers.authorization ?? '')?.[1];

    const handle = async (req: IncomingMessage, res: ServerResponse) => {
        const url = new URL(req.url ?? '/', base);
        const path = url.pathname;
        const method = req.method ?? 'GET';
        const bearer = bearerOf(req);
        const body = await readBody(req);

        // The control routes of the test run.
        if (path === '/__e2e/writes' && method === 'GET') return send(res, 200, writes);
        if (path === '/__e2e/issues' && method === 'POST') {
            const added = JSON.parse(body) as FakeIssue;
            issues.push(added);
            return send(res, 201, { issue: issueJson(added), repository: repoJsonByName(added.repo) });
        }
        if (path === '/__e2e/fail' && method === 'POST') {
            const wanted = JSON.parse(body) as { repo: string; number: number; status: number };
            failNext.set(issueKey(wanted.repo, wanted.number), wanted.status);
            return send(res, 200, {});
        }
        if (path === '/__e2e/fail' && method === 'DELETE') {
            failNext.clear();
            return send(res, 200, {});
        }
        if (path === '/__e2e/repository' && method === 'POST') {
            // The repository as a webhook carries it, for deliveries the test run shapes itself.
            const wanted = JSON.parse(body) as { repo: string };
            return send(res, 200, { repository: repoJsonByName(wanted.repo) });
        }
        if (path === '/__e2e/revoke' && method === 'POST') {
            // The owner's tokens stop working, as when the GitHub App's authorization is revoked. A new sign-in issues new ones.
            for (const map of [userTokens, refreshTokens]) {
                for (const [issued, user] of map) if (user.id === owner.id) map.delete(issued);
            }
            return send(res, 200, {});
        }
        if (path === '/__e2e/delay' && method === 'POST') {
            writeDelayMs = (JSON.parse(body) as { ms: number }).ms;
            return send(res, 200, {});
        }
        if (path === '/__e2e/delay' && method === 'DELETE') {
            writeDelayMs = 0;
            return send(res, 200, {});
        }
        if (path === '/__e2e/issue-shape' && method === 'POST') {
            // With a state, the issue is closed or reopened on the fake first, as on GitHub before its delivery.
            const wanted = JSON.parse(body) as { repo: string; number: number; state?: 'open' | 'closed' };
            const found = issues.find((i) => i.repo === wanted.repo && i.number === wanted.number);
            if (!found) return send(res, 404, { message: 'No such issue in the fake' });
            if (wanted.state) {
                const now = new Date().toISOString();
                found.state = wanted.state;
                found.closedAt = wanted.state === 'closed' ? now : null;
                found.updatedAt = now;
            }
            return send(res, 200, { issue: issueJson(found), repository: repoJsonByName(found.repo) });
        }
        if (path === '/__e2e/comments' && method === 'POST') {
            const added = JSON.parse(body) as FakeComment;
            comments.push(added);
            const parent = issues.find((i) => i.repo === added.repo && i.number === added.number)!;
            return send(res, 201, { comment: commentJson(added), issue: issueJson(parent), repository: repoJsonByName(added.repo) });
        }

        if (path === '/favicon.ico') {
            res.writeHead(204);
            return res.end();
        }

        // The OAuth sign-in.
        if (path === '/login/oauth/authorize' && method === 'GET') {
            const redirectUri = url.searchParams.get('redirect_uri') ?? '';
            const state = url.searchParams.get('state') ?? '';
            const challenge = url.searchParams.get('code_challenge') ?? '';
            const callbackOrigin = [options.appOrigin, options.apiOrigin].some((origin) => redirectUri.startsWith(`${origin}/`));
            if (url.searchParams.get('client_id') !== clientId || !callbackOrigin
                || url.searchParams.get('code_challenge_method') !== 'S256' || !challenge || !state) {
                return send(res, 400, '<!doctype html><title>Bad request</title><p>The authorize request is not valid.</p>');
            }
            const links = signInUsers.map((user) => {
                const code = token('code');
                codes.set(code, { user, redirectUri, challenge });
                const back = new URL(redirectUri);
                back.searchParams.set('code', code);
                back.searchParams.set('state', state);
                return `<li><a href="${escapeHtml(back.toString())}">Authorize as ${escapeHtml(user.login)}</a></li>`;
            });
            return send(res, 200, `<!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width"><title>Authorize Tumo Issues</title></head><body style="font-family:sans-serif;padding:16px"><h1>Authorize Tumo Issues</h1><p>Fake GitHub for the end-to-end run.</p><ul>${links.join('')}</ul></body></html>`);
        }
        if (path === '/login/oauth/access_token' && method === 'POST') {
            const form = new URLSearchParams(body);
            if (form.get('client_id') !== clientId || form.get('client_secret') !== options.clientSecret) return send(res, 200, { error: 'incorrect_client_credentials' });
            let user: FakeUser | undefined;
            if (form.get('grant_type') === 'refresh_token') {
                const refresh = form.get('refresh_token') ?? '';
                user = refreshTokens.get(refresh);
                if (!user) return send(res, 200, { error: 'bad_refresh_token' });
                refreshTokens.delete(refresh);
            } else {
                const code = form.get('code') ?? '';
                const grant = codes.get(code);
                codes.delete(code);
                const verifier = form.get('code_verifier') ?? '';
                const challenge = createHash('sha256').update(verifier).digest('base64url');
                if (!grant || grant.redirectUri !== form.get('redirect_uri') || grant.challenge !== challenge) return send(res, 200, { error: 'bad_verification_code' });
                user = grant.user;
            }
            const access = token('gho');
            const refresh = token('ghr');
            userTokens.set(access, user);
            refreshTokens.set(refresh, user);
            return send(res, 200, { access_token: access, token_type: 'bearer', expires_in: 28800, refresh_token: refresh, refresh_token_expires_in: 15897600, scope: '' });
        }
        if (path === '/user' && method === 'GET') {
            const user = bearer ? userTokens.get(bearer) : undefined;
            if (!user) return send(res, 401, { message: 'Bad credentials' });
            return send(res, 200, { id: user.id, login: user.login, name: user.name, type: user.type });
        }
        if (path === '/user/emails' && method === 'GET') {
            const user = bearer ? userTokens.get(bearer) : undefined;
            if (!user) return send(res, 401, { message: 'Bad credentials' });
            return send(res, 200, [{ email: user.email, primary: true, verified: true, visibility: 'private' }]);
        }

        // The GitHub App.
        if (path === '/app/installations' && method === 'GET') {
            if (!validAppJwt(bearer, publicKey)) return send(res, 401, { message: 'A JSON web token could not be decoded' });
            return send(res, 200, [{ id: installationId, account: { id: owner.id, login: owner.login } }]);
        }
        if (path === `/app/installations/${installationId}/access_tokens` && method === 'POST') {
            if (!validAppJwt(bearer, publicKey)) return send(res, 401, { message: 'A JSON web token could not be decoded' });
            const issued = token('ghs');
            installationTokens.add(issued);
            return send(res, 201, { token: issued, expires_at: new Date(Date.now() + HOUR).toISOString() });
        }

        const installation = bearer !== undefined && installationTokens.has(bearer);
        const actor = bearer ? userTokens.get(bearer) : undefined;
        if (path === '/installation/repositories' && method === 'GET') {
            if (!installation) return send(res, 401, { message: 'Bad credentials' });
            return send(res, 200, { total_count: repos.length, repositories: repos.map(repoJson) });
        }

        const repoRoute = /^\/repos\/([^/]+)\/([^/]+)\/(issues|labels)(?:\/(comments|\d+))?(?:\/(comments|labels))?(?:\/([^/]+))?$/.exec(path);
        const repo = repoRoute && repoRoute[1] === owner.login ? repos.find((r) => r.name === repoRoute[2]) : undefined;
        if (repoRoute && repo) {
            if (!installation && !actor) return send(res, 401, { message: 'Bad credentials' });
            const [, , , kind, second, third, labelName] = repoRoute;
            if (kind === 'labels' && !second && method === 'GET') return send(res, 200, labels[repo.name] ?? []);
            if (kind === 'issues' && !second && method === 'GET') {
                return send(res, 200, page(issues.filter((i) => i.repo === repo.name), url.searchParams).map(issueJson));
            }
            if (kind === 'issues' && second === 'comments' && method === 'GET') {
                return send(res, 200, page(comments.filter((c) => c.repo === repo.name), url.searchParams).map(commentJson));
            }
            const target = second && /^\d+$/.test(second) ? issues.find((i) => i.repo === repo.name && i.number === Number(second)) : undefined;
            if (target && !third && method === 'GET') return send(res, 200, issueJson(target));
            if (target && method !== 'GET') {
                // Writes act as a person, so an installation token is refused here.
                if (!actor) return send(res, 403, { message: 'Resource not accessible by integration' });
                if (writeDelayMs > 0) await new Promise((resolve) => setTimeout(resolve, writeDelayMs));
                const failure = failNext.get(issueKey(repo.name, target.number));
                if (failure !== undefined) {
                    failNext.delete(issueKey(repo.name, target.number));
                    return send(res, failure, { message: `The fake answered ${failure} on purpose` });
                }
                const parsed = JSON.parse(body || '{}') as { body?: string; state?: string; labels?: string[] };
                writes.push({ method, path, body: parsed, login: actor.login });
                const now = new Date().toISOString();
                if (third === 'comments' && method === 'POST') {
                    const added: FakeComment = { id: nextCommentId++, repo: repo.name, number: target.number, author: actor, body: parsed.body ?? '', createdAt: now, updatedAt: now };
                    comments.push(added);
                    target.updatedAt = now;
                    return send(res, 201, commentJson(added));
                }
                if (!third && method === 'PATCH') {
                    target.state = parsed.state === 'closed' ? 'closed' : 'open';
                    target.closedAt = target.state === 'closed' ? now : null;
                    target.updatedAt = now;
                    return send(res, 200, issueJson(target));
                }
                if (third === 'labels' && !labelName && method === 'POST') {
                    target.labels = [...new Set([...target.labels, ...(parsed.labels ?? [])])];
                    target.updatedAt = now;
                    return send(res, 200, labelsOf(repo.name, target.labels));
                }
                if (third === 'labels' && labelName && method === 'DELETE') {
                    const name = decodeURIComponent(labelName);
                    if (!target.labels.includes(name)) return send(res, 404, { message: 'Label does not exist' });
                    target.labels = target.labels.filter((l) => l !== name);
                    target.updatedAt = now;
                    return send(res, 200, labelsOf(repo.name, target.labels));
                }
                if (third === 'labels' && method === 'PUT') {
                    target.labels = parsed.labels ?? [];
                    target.updatedAt = now;
                    return send(res, 200, labelsOf(repo.name, target.labels));
                }
            }
        }

        unhandled.push(`${method} ${path}`);
        return send(res, 404, { message: 'Not Found' });
    };

    const server: Server = createServer((req, res) => {
        handle(req, res).catch((error: unknown) => {
            unhandled.push(`${req.method} ${req.url} threw ${error instanceof Error ? error.message : String(error)}`);
            if (!res.headersSent) send(res, 500, { message: 'The fake failed' });
        });
    });
    await new Promise<void>((resolve) => server.listen(options.port ?? 0, '127.0.0.1', resolve));
    base = `http://127.0.0.1:${(server.address() as AddressInfo).port}`;

    return {
        url: base,
        privateKey: privatePem,
        unhandled,
        close: () =>
            new Promise<void>((resolve) => {
                server.closeAllConnections();
                server.close(() => resolve());
            }),
    };
}
