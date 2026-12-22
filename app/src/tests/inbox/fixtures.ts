import type { BoardColumn, InboxItem, InboxPage, IssueDetail, RepoList } from '@/services/types';

export const item = (over: Partial<InboxItem> = {}): InboxItem => ({
    id: 1,
    issueId: 11,
    repoName: 'garge-app',
    number: 212,
    title: 'Sensor shows offline after firmware update',
    kind: 'IssueOpened',
    actorLogin: 'kari-n',
    actorIsBot: false,
    actorIsFirstTime: true,
    excerpt: null,
    labels: [{ name: 'bug', color: 'd73a4a' }],
    occurredAt: new Date().toISOString(),
    triaged: false,
    ...over,
});

export const page = (items: InboxItem[], over: Partial<InboxPage> = {}): InboxPage => ({
    items,
    untriagedCount: items.filter((i) => !i.triaged).length,
    repoCount: 6,
    page: 1,
    pageSize: 50,
    total: items.length,
    ...over,
});

export const repos: RepoList = {
    totals: { open: 0, untriaged: 0, waitingOnReply: 0, repos: 3 },
    rows: [
        { id: 1, name: 'garge-app', private: false, open: 0, untriaged: 0, noReply: 0, oldestOpenNumber: null, oldestOpenDays: null, lastActivityAt: null },
        { id: 2, name: 'garge-api', private: false, open: 0, untriaged: 0, noReply: 0, oldestOpenNumber: null, oldestOpenDays: null, lastActivityAt: null },
        { id: 3, name: 'altinnendata-app', private: true, open: 0, untriaged: 0, noReply: 0, oldestOpenNumber: null, oldestOpenDays: null, lastActivityAt: null },
    ],
};

export const issue = (over: Partial<IssueDetail> = {}): IssueDetail => ({
    id: 11,
    repositoryId: 1,
    repoName: 'garge-app',
    number: 212,
    title: 'Sensor shows offline after firmware update',
    body: 'After updating to **3.2.0** the sensor shows offline.',
    state: 'Open',
    authorLogin: 'kari-n',
    authorIsBot: false,
    createdAt: new Date().toISOString(),
    htmlUrl: 'https://github.com/sondresjolyst/garge-app/issues/212',
    labels: [{ name: 'bug', color: 'd73a4a' }],
    comments: [],
    plan: null,
    linkedPullRequests: [],
    ...over,
});

/** An error like the one app-kit's request throws for an API answer with a code. */
export const coded = (code: string, message = 'Request failed.') => Object.assign(new Error(message), { errorCode: code });

/** The default board columns. */
export const columns: BoardColumn[] = [
    { id: 1, name: 'Inbox', role: 'Inbox', position: 0, cardCount: 0 },
    { id: 2, name: 'Next', role: 'None', position: 1, cardCount: 0 },
    { id: 3, name: 'Doing', role: 'None', position: 2, cardCount: 0 },
    { id: 4, name: 'Done', role: 'Done', position: 3, cardCount: 0 },
];
