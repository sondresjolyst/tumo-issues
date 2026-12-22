// Puts an issue or a comment into the fake GitHub and delivers the signed webhook GitHub would send for it.
import { createHmac, randomUUID } from 'node:crypto';
import { installationId, owner, type FakeComment, type FakeIssue, type FakeUser } from './fake-github';

const env = (name: string) => {
    const value = process.env[name];
    if (!value) throw new Error(`${name} is not set. Run the suites through e2e/run.mjs.`);
    return value;
};

/** Signs the body like GitHub, with the X-Hub-Signature-256 header, and posts it to the API. A redelivery passes the first delivery's ID. */
export async function deliver(event: string, payload: unknown, deliveryId: string = randomUUID()): Promise<number> {
    const body = JSON.stringify(payload);
    const signature = `sha256=${createHmac('sha256', env('E2E_WEBHOOK_SECRET')).update(body).digest('hex')}`;
    const response = await fetch(`${env('E2E_API_URL')}/api/github/webhook`, {
        method: 'POST',
        headers: {
            'Content-Type': 'application/json',
            'User-Agent': 'GitHub-Hookshot/e2e',
            'X-GitHub-Event': event,
            'X-GitHub-Delivery': deliveryId,
            'X-Hub-Signature-256': signature,
        },
        body,
    });
    return response.status;
}

async function control<T>(path: string, body: unknown): Promise<T> {
    const response = await fetch(`${env('E2E_FAKE_GITHUB_URL')}${path}`, { method: 'POST', body: JSON.stringify(body) });
    if (!response.ok) throw new Error(`The fake GitHub answered ${response.status} to ${path}.`);
    return (await response.json()) as T;
}

const sender = (user: FakeUser) => ({ id: user.id, login: user.login, type: user.type });

/** A new issue on GitHub and its issues.opened delivery. Returns a redelivery of the same delivery. */
export async function openIssue(issue: FakeIssue): Promise<() => Promise<void>> {
    const shaped = await control<{ issue: unknown; repository: unknown }>('/__e2e/issues', issue);
    const payload = {
        action: 'opened',
        issue: shaped.issue,
        repository: shaped.repository,
        sender: sender(issue.author),
        installation: { id: installationId, account: { id: owner.id } },
    };
    const deliveryId = randomUUID();
    const send = async () => {
        const status = await deliver('issues', payload, deliveryId);
        if (status !== 200) throw new Error(`The API answered ${status} to the issues webhook.`);
    };
    await send();
    return send;
}

/** A pull request as a pull_request webhook carries it. The fake GitHub does not keep pull requests. */
export interface PullRequestShape {
    id: number;
    repo: string;
    number: number;
    title: string;
    body: string;
    author: FakeUser;
    createdAt: string;
}

/** A pull_request delivery: opened, or closed with merged_at when it merged. */
export async function sendPullRequest(action: 'opened' | 'merged', pr: PullRequestShape): Promise<void> {
    const repository = (await control<{ repository: unknown }>('/__e2e/repository', { repo: pr.repo })).repository;
    const now = new Date().toISOString();
    const merged = action === 'merged';
    const status = await deliver('pull_request', {
        action: merged ? 'closed' : 'opened',
        number: pr.number,
        pull_request: {
            id: pr.id,
            number: pr.number,
            title: pr.title,
            body: pr.body,
            state: merged ? 'closed' : 'open',
            user: sender(pr.author),
            labels: [],
            created_at: pr.createdAt,
            updated_at: merged ? now : pr.createdAt,
            closed_at: merged ? now : null,
            merged_at: merged ? now : null,
            html_url: `${env('E2E_FAKE_GITHUB_URL')}/${owner.login}/${pr.repo}/pull/${pr.number}`,
        },
        repository,
        sender: sender(pr.author),
        installation: { id: installationId, account: { id: owner.id } },
    });
    if (status !== 200) throw new Error(`The API answered ${status} to the pull_request webhook.`);
}

/** Makes the owner's GitHub tokens answer 401 and refuses their refresh, until the owner signs in again. */
export async function revokeOwnerTokens(): Promise<void> {
    await control('/__e2e/revoke', {});
}

/** Slows every write on the fake GitHub by this many milliseconds, or ends the slowdown with null. */
export async function delayWrites(ms: number | null): Promise<void> {
    const response = await fetch(`${env('E2E_FAKE_GITHUB_URL')}/__e2e/delay`, ms === null ? { method: 'DELETE' } : { method: 'POST', body: JSON.stringify({ ms }) });
    if (!response.ok) throw new Error(`The fake GitHub answered ${response.status} to /__e2e/delay.`);
}

/** An issues.edited delivery for an issue the fake already has. It changes no inbox entry. */
export async function editIssue(repo: string, number: number): Promise<void> {
    const shaped = await control<{ issue: unknown; repository: unknown }>('/__e2e/issue-shape', { repo, number });
    const status = await deliver('issues', {
        action: 'edited',
        issue: shaped.issue,
        repository: shaped.repository,
        sender: sender(owner),
        installation: { id: installationId, account: { id: owner.id } },
    });
    if (status !== 200) throw new Error(`The API answered ${status} to the issues webhook.`);
}

/** Closes or reopens an issue on the fake GitHub and delivers its issues.closed or issues.reopened webhook. */
export async function setIssueState(repo: string, number: number, state: 'open' | 'closed'): Promise<void> {
    const shaped = await control<{ issue: unknown; repository: unknown }>('/__e2e/issue-shape', { repo, number, state });
    const status = await deliver('issues', {
        action: state === 'closed' ? 'closed' : 'reopened',
        issue: shaped.issue,
        repository: shaped.repository,
        sender: sender(owner),
        installation: { id: installationId, account: { id: owner.id } },
    });
    if (status !== 200) throw new Error(`The API answered ${status} to the issues webhook.`);
}

/** Makes the fake GitHub answer the next write to one issue with this status. */
export async function failNextWrite(repo: string, number: number, status: number): Promise<void> {
    await control('/__e2e/fail', { repo, number, status });
}

/** Drops every write failure still waiting. */
export async function clearWriteFailures(): Promise<void> {
    const response = await fetch(`${env('E2E_FAKE_GITHUB_URL')}/__e2e/fail`, { method: 'DELETE' });
    if (!response.ok) throw new Error(`The fake GitHub answered ${response.status} to /__e2e/fail.`);
}

/** A new comment on GitHub and its issue_comment.created delivery. */
export async function addComment(comment: FakeComment): Promise<void> {
    const shaped = await control<{ comment: unknown; issue: unknown; repository: unknown }>('/__e2e/comments', comment);
    const status = await deliver('issue_comment', {
        action: 'created',
        comment: shaped.comment,
        issue: shaped.issue,
        repository: shaped.repository,
        sender: sender(comment.author),
        installation: { id: installationId, account: { id: owner.id } },
    });
    if (status !== 200) throw new Error(`The API answered ${status} to the issue_comment webhook.`);
}

/** The writes the fake GitHub recorded, with the login each token belongs to. */
export async function recordedWrites(): Promise<{ method: string; path: string; body: Record<string, unknown>; login: string }[]> {
    const response = await fetch(`${env('E2E_FAKE_GITHUB_URL')}/__e2e/writes`);
    return (await response.json()) as { method: string; path: string; body: Record<string, unknown>; login: string }[];
}
