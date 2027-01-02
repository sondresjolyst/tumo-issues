// The API's JSON shapes. Names are camelCase and enums are their C# names as strings.

export type InboxKind = 'IssueOpened' | 'CommentCreated';
export type IssueState = 'Open' | 'Closed';
export type Priority = 'High' | 'Normal' | 'Low';
export type InboxShow = 'all' | 'issues' | 'comments';
export type BoardColumnRole = 'None' | 'Inbox' | 'Done';

export const PRIORITIES: readonly Priority[] = ['High', 'Normal', 'Low'];

export interface IssueLabel {
    name: string;
    color: string;
}

export interface InboxItem {
    id: number;
    issueId: number;
    repoName: string;
    number: number;
    title: string;
    kind: InboxKind;
    actorLogin: string;
    actorIsBot: boolean;
    actorIsFirstTime: boolean;
    excerpt: string | null;
    labels: IssueLabel[];
    occurredAt: string;
    triaged: boolean;
}

export interface InboxPage {
    items: InboxItem[];
    untriagedCount: number;
    repoCount: number;
    page: number;
    pageSize: number;
    total: number;
}

export interface IssueComment {
    id: number;
    authorLogin: string;
    authorIsBot: boolean;
    body: string;
    createdAt: string;
}

export interface BoardColumn {
    id: number;
    name: string;
    role: BoardColumnRole;
    position: number;
    cardCount: number;
}

export interface Plan {
    columnId: number;
    previousColumnId: number | null;
    priority: Priority;
    note: string | null;
    rank: string;
}

export interface IssueDetail {
    id: number;
    repositoryId: number;
    repoName: string;
    number: number;
    title: string;
    body: string;
    state: IssueState;
    authorLogin: string;
    authorIsBot: boolean;
    createdAt: string;
    htmlUrl: string;
    labels: IssueLabel[];
    comments: IssueComment[];
    plan: Plan | null;
    linkedPullRequests: LinkedPullRequest[];
}

/** A change to GitHub that the API has not sent yet. It goes out later by itself. */
export interface PendingAction {
    status: 'queued' | 'waitingForSignIn';
}

/**
 * How a comment, state or label change ended. An API that sends the change at once answers with the comment or the
 * issue. One that sends it through its queue answers with the issue, says the comment was posted already, says it went
 * out without the issue, or says it still waits.
 */
export type IssueAction =
    | { status: 'done'; issue: IssueDetail }
    | { status: 'posted'; comment: IssueComment }
    | { status: 'alreadyPosted'; issue: IssueDetail }
    | { status: 'sent' }
    | PendingAction;

/** A panel change for the issue that has not reached GitHub yet, failed, or reached it a moment ago. */
export interface PanelWrite {
    id: number;
    kind: 'AddLabel' | 'RemoveLabel' | 'Close' | 'Comment' | 'Reopen';
    value: string | null;
    status: 'queued' | 'waitingForSignIn' | 'failed' | 'done';
    code: string | null;
    createdAt: string;
}

export interface LinkedPullRequest {
    number: number;
    title: string;
    state: 'open' | 'merged' | 'closed';
    htmlUrl: string;
    authorLogin: string;
}

export interface PlanRequest {
    columnId: number;
    priority: Priority;
    note: string | null;
}

export interface RepoRow {
    id: number;
    name: string;
    private: boolean;
    open: number;
    untriaged: number;
    noReply: number;
    oldestOpenNumber: number | null;
    oldestOpenDays: number | null;
    lastActivityAt: string | null;
}

export interface RepoTotals {
    open: number;
    untriaged: number;
    waitingOnReply: number;
    repos: number;
}

export interface RepoList {
    totals: RepoTotals;
    rows: RepoRow[];
}

export interface SyncStatusDto {
    lastWebhookAt: string | null;
    lastCatchUpAt: string | null;
}

export interface BoardCard {
    issueId: number;
    repositoryId: number;
    repoName: string;
    number: number;
    title: string;
    state: IssueState;
    priority: Priority;
    labels: IssueLabel[];
    authorLogin: string;
    authorIsBot: boolean;
    rank: string;
    /** Set only while a linked pull request is open. */
    pullRequests?: PullRequestProgress | null;
}

export interface PullRequestProgress {
    merged: number;
    total: number;
}

export interface BoardLane {
    id: number;
    name: string;
    role: BoardColumnRole;
    total: number;
    cards: BoardCard[];
}

export interface Board {
    columns: BoardLane[];
    openCount: number;
    repoCount: number;
}

/** A label name across repos, counted over open issues. */
export interface LabelGroup {
    name: string;
    color: string;
    open: number;
    repos: number;
}

export type IssueListState = 'open' | 'closed' | 'all';

/** One issue in a list. A null column means no plan yet, so it sits in the Inbox role column. */
export interface IssueRow {
    id: number;
    repositoryId: number;
    repoName: string;
    number: number;
    title: string;
    state: IssueState;
    labels: IssueLabel[];
    authorLogin: string;
    authorIsBot: boolean;
    columnId: number | null;
    priority: Priority | null;
    untriaged: number;
    updatedAt: string;
}

export interface IssueList {
    items: IssueRow[];
    total: number;
    page: number;
    pageSize: number;
}

/** `Pending` is a GitHub write still queued or running. */
export type BulkOutcome = 'Done' | 'Unchanged' | 'Failed' | 'NotAttempted' | 'Pending';

/** What a bulk action did to one issue. The code says why it failed or was not attempted. */
export interface BulkResult {
    issueId: number;
    outcome: BulkOutcome;
    code: string | null;
}

/**
 * A bulk action with one result per issue in request order. `id` is the background run of a GitHub action, null for a
 * move or triage, which are final at once. `finished` counts the results that are not pending.
 */
export interface BulkRun {
    id: number | null;
    action: string;
    total: number;
    finished: number;
    results: BulkResult[];
}

export interface SavedReply {
    id: number;
    title: string;
    body: string;
    updatedAt: string;
}

export interface SavedReplyRequest {
    title: string;
    body: string;
}

/** A bot seen on an inbox entry or as an issue author. */
export interface Bot {
    id: number;
    login: string;
    hidden: boolean;
    lastSeenAt: string;
}

/** A bulk run that still has issues to go. `finished` counts the issues that are no longer pending. */
export interface BulkRunSummary {
    id: number;
    action: string;
    label: string | null;
    total: number;
    finished: number;
}

export interface RunnerStatus {
    waitingForSignIn: number;
    activeBulkRuns: BulkRunSummary[];
}

export type RuleTrigger = 'IssueOpened' | 'CommentCreated' | 'LabelAdded' | 'PullRequestMerged';
export type AuthorKind = 'Owner' | 'Person' | 'Bot';
export type RuleActionKind = 'AddLabel' | 'RemoveLabel' | 'MoveToColumn' | 'Close' | 'PostSavedReply' | 'MarkTriaged';

/** What an event must match. An empty list or a null value matches everything. */
export interface RuleConditions {
    repositoryIds: number[];
    author: AuthorKind | null;
    labels: string[];
    text: string | null;
}

export interface RuleAction {
    kind: RuleActionKind;
    label: string | null;
    columnId: number | null;
    savedReplyId: number | null;
}

export interface RuleRequest {
    name: string;
    enabled: boolean;
    trigger: RuleTrigger;
    triggerLabel: string | null;
    conditions: RuleConditions;
    actions: RuleAction[];
}

/** A rule with the number of times it acted in the last seven days. */
export interface Rule extends RuleRequest {
    id: number;
    isBuiltIn: boolean;
    runsLast7Days: number;
}

export type RuleStepStatus = 'Queued' | 'Waiting' | 'Running' | 'Done' | 'Unchanged' | 'Failed' | 'NotAttempted';

/** One action of a rule run. `valueIsComment` means `value` is the comment text, not a saved reply title. */
export interface RuleRunStep {
    kind: RuleActionKind;
    value: string | null;
    status: RuleStepStatus;
    code: string | null;
    valueIsComment: boolean;
}

export interface RuleRun {
    id: number;
    repoName: string;
    number: number;
    issueId: number;
    firedAt: string;
    steps: RuleRunStep[];
}

/** The address of the MCP server and its name, as the connections API reports them. */
export interface McpServer {
    resourceUrl: string;
    name: string;
}

/** An AI client the owner has connected to the MCP server. */
export interface McpConnection {
    id: string;
    clientName: string | null;
    clientHost: string | null;
    createdAt: string | null;
    lastUsedAt: string | null;
    /** The scopes the owner granted, sorted, such as content:read and content:write. An older API leaves it out. */
    scopes?: string[];
}
