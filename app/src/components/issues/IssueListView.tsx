'use client';

import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { usePathname, useRouter, useSearchParams } from 'next/navigation';
import { Alert } from '@sjolystinnovation/app-kit/ui';
import { BoardFilters } from '@/components/board/BoardFilters';
import { IssuePanel } from '@/components/inbox/IssuePanel';
import type { MultiSelectOption } from '@/components/MultiSelect';
import { GITHUB_SIGN_IN_NEEDED } from '@/lib/actionErrors';
import { storeHideBots, useStoredHideBots } from '@/lib/hideBotsStore';
import { issueFiltersToParams, parseIssueFilters, type IssueFilters } from '@/lib/issueFilters';
import { signInHref } from '@/lib/returnTo';
import { getColumns } from '@/services/board';
import { listIssues, runBulk, type BulkAction, type IssueListQuery } from '@/services/issueList';
import { getLabels } from '@/services/labels';
import { getRepoLabels, getRepos } from '@/services/repos';
import type { BoardColumn, BulkResult, IssueList, IssueListState, IssueRow } from '@/services/types';
import { useRefreshUntriaged } from '@/services/untriaged';
import { BulkBar } from './BulkBar';
import { BulkResults, CLOSED_OUTSIDE_DONE, isDone, type NamedBulkResult } from './BulkResults';
import { IssueTable, rowName } from './IssueTable';

const POLL_MS = 30_000;

const STATES: { value: IssueListState; label: string }[] = [
    { value: 'open', label: 'Open' },
    { value: 'closed', label: 'Closed' },
    { value: 'all', label: 'All' },
];

const parseState = (text: string | null): IssueListState => (text === 'closed' || text === 'all' ? text : 'open');

const plural = (n: number, one: string, many: string) => `${n} ${n === 1 ? one : many}`;

/** Names the list by its one filter: a repo, a label or a search. Any other mix is just "Issues". */
function headingOf(filters: IssueFilters, repoName: string | undefined): string {
    const { q, repoIds, labels } = filters;
    if (repoIds.length === 1 && labels.length === 0 && !q && repoName) return repoName;
    if (labels.length === 1 && repoIds.length === 0 && !q) return `Label: ${labels[0]}`;
    if (q && repoIds.length === 0 && labels.length === 0) return `Search: ${q}`;
    return 'Issues';
}

/** Label names without repeats that differ only in case, sorted. */
function uniqueNames(names: string[]): string[] {
    const seen = new Map<string, string>();
    for (const name of names) if (!seen.has(name.toLowerCase())) seen.set(name.toLowerCase(), name);
    return [...seen.values()].sort((a, b) => a.localeCompare(b, 'en', { sensitivity: 'base' }));
}

/** An issue list by repo, label or search, with bulk actions. The filters, the state and the open issue live in the URL. */
export function IssueListView() {
    const params = useSearchParams();
    const router = useRouter();
    const pathname = usePathname();
    const refreshUntriaged = useRefreshUntriaged();
    const storedHideBots = useStoredHideBots();

    const paramsKey = params.toString();
    const filters = useMemo(
        () => parseIssueFilters(new URLSearchParams(paramsKey), storedHideBots),
        [paramsKey, storedHideBots],
    );
    const state = parseState(params.get('state'));
    const issueNumber = Number(params.get('issue'));
    const issueParam = Number.isSafeInteger(issueNumber) && issueNumber > 0 ? issueNumber : null;

    // Another filter starts from the first page.
    const filterKey = `${JSON.stringify(filters)}|${state}`;
    const [paging, setPaging] = useState({ key: filterKey, page: 1 });
    const pageNo = paging.key === filterKey ? paging.page : 1;
    const query = useMemo<IssueListQuery>(() => ({ ...filters, state, page: pageNo }), [filters, state, pageNo]);

    const [data, setData] = useState<IssueList | null>(null);
    const [loadError, setLoadError] = useState<string | null>(null);
    const [selected, setSelected] = useState<ReadonlySet<number>>(new Set());
    const [columns, setColumns] = useState<BoardColumn[]>([]);
    const [repos, setRepos] = useState<MultiSelectOption<number>[]>([]);
    const [reposLoading, setReposLoading] = useState(true);
    const [labels, setLabels] = useState<MultiSelectOption<string>[]>([]);
    const [labelsLoading, setLabelsLoading] = useState(true);
    const [repoLabels, setRepoLabels] = useState<ReadonlyMap<number, string[]>>(new Map());
    const [running, setRunning] = useState(false);
    const [results, setResults] = useState<NamedBulkResult[] | null>(null);
    const [githubSignInNeeded, setGithubSignInNeeded] = useState(false);

    const titles = useRef(new Map<number, HTMLButtonElement>());
    const panelRef = useRef<HTMLElement>(null);
    const headingRef = useRef<HTMLHeadingElement>(null);
    const labelRequests = useRef(new Set<number>());

    // Only the newest request may show its answer, so a slow one never overwrites a later filter.
    const sequence = useRef(0);
    const load = useCallback(async (q: IssueListQuery) => {
        const mine = ++sequence.current;
        try {
            const list = await listIssues(q);
            if (mine !== sequence.current) return;
            setData(list);
            setLoadError(null);
            // Only issues on screen stay selected, so an action never reaches one the owner cannot see.
            const shown = new Set(list.items.map((r) => r.id));
            setSelected((current) => new Set([...current].filter((id) => shown.has(id))));
        } catch (err) {
            if (mine !== sequence.current) return;
            setLoadError(err instanceof Error ? err.message : 'Could not load the issues.');
        }
    }, []);

    // Loads now and every 30 s while the tab is visible.
    useEffect(() => {
        let timer: ReturnType<typeof setInterval> | undefined;
        const start = () => {
            void load(query);
            timer = setInterval(() => void load(query), POLL_MS);
        };
        const stop = () => {
            clearInterval(timer);
            timer = undefined;
        };
        const onVisibility = () => {
            stop();
            if (document.visibilityState === 'visible') start();
        };
        if (document.visibilityState === 'visible') start();
        document.addEventListener('visibilitychange', onVisibility);
        return () => {
            stop();
            document.removeEventListener('visibilitychange', onVisibility);
        };
    }, [load, query]);

    useEffect(() => {
        let active = true;
        getColumns().then(
            (list) => active && setColumns(list),
            () => {},
        );
        getRepos()
            .then(
                (list) => active && setRepos(list.rows.map((r) => ({ value: r.id, label: r.name }))),
                () => {},
            )
            .finally(() => active && setReposLoading(false));
        getLabels()
            .then(
                (groups) => active && setLabels(groups.map((g) => ({ value: g.name, label: g.name }))),
                () => {},
            )
            .finally(() => active && setLabelsLoading(false));
        return () => {
            active = false;
        };
    }, []);

    const rows = useMemo(() => data?.items ?? [], [data]);
    const selectedRows = useMemo(() => rows.filter((r) => selected.has(r.id)), [rows, selected]);
    const selectedRepoIds = useMemo(() => [...new Set(selectedRows.map((r) => r.repositoryId))], [selectedRows]);

    // The labels of each selected issue's repo, fetched once per repo. A repo whose labels fail to load offers none.
    useEffect(() => {
        for (const repoId of selectedRepoIds) {
            if (labelRequests.current.has(repoId)) continue;
            labelRequests.current.add(repoId);
            getRepoLabels(repoId).then(
                (list) => setRepoLabels((current) => new Map(current).set(repoId, list.map((l) => l.name))),
                () => setRepoLabels((current) => new Map(current).set(repoId, [])),
            );
        }
    }, [selectedRepoIds]);

    const addLabels = uniqueNames(selectedRepoIds.flatMap((id) => repoLabels.get(id) ?? []));
    const addLabelsLoading = selectedRepoIds.some((id) => !repoLabels.has(id));
    const removeLabels = uniqueNames(selectedRows.flatMap((r) => r.labels.map((l) => l.name)));

    const replaceUrl = useCallback(
        (next: URLSearchParams) => {
            const qs = next.toString();
            router.replace(qs ? `${pathname}?${qs}` : pathname, { scroll: false });
        },
        [router, pathname],
    );

    const setFilters = (next: IssueFilters) => {
        if (next.hideBots !== filters.hideBots) storeHideBots(next.hideBots);
        setSelected(new Set());
        replaceUrl(issueFiltersToParams(next, params));
    };

    const setState = (value: IssueListState) => {
        const next = new URLSearchParams(params.toString());
        if (value === 'open') next.delete('state');
        else next.set('state', value);
        setSelected(new Set());
        replaceUrl(next);
    };

    /** Another page shows other issues, so the selection starts empty. */
    const turnPage = (to: number) => {
        setSelected(new Set());
        setPaging({ key: filterKey, page: to });
    };

    const onSelect = (ids: number[], checked: boolean) =>
        setSelected((current) => {
            const next = new Set(current);
            for (const id of ids) {
                if (checked) next.add(id);
                else next.delete(id);
            }
            return next;
        });

    const run = async (action: BulkAction) => {
        const chosen = selectedRows;
        // A closed card outside the Done column drops off the board, so a move leaves closed issues out unless it goes to Done.
        const target = action.kind === 'move' ? columns.find((c) => c.id === action.columnId) : undefined;
        const leaveOut = (r: IssueRow) => action.kind === 'move' && r.state === 'Closed' && target?.role !== 'Done';
        const send = chosen.filter((r) => !leaveOut(r)).map((r) => r.id);

        setRunning(true);
        setResults(null);
        const answer = send.length > 0 ? await runBulk(send, action) : [];
        const byId = new Map(answer.map((r) => [r.issueId, r]));
        const named = chosen.map((row): NamedBulkResult => {
            const result: BulkResult = leaveOut(row)
                ? { issueId: row.id, outcome: 'NotAttempted', code: CLOSED_OUTSIDE_DONE }
                : (byId.get(row.id) ?? { issueId: row.id, outcome: 'NotAttempted', code: null });
            return { ...result, name: rowName(row) };
        });

        setResults(named);
        setSelected(new Set(named.filter((r) => !isDone(r)).map((r) => r.issueId)));
        if (named.some((r) => r.code === GITHUB_SIGN_IN_NEEDED)) setGithubSignInNeeded(true);
        if (action.kind === 'triage') refreshUntriaged();
        await load(query);
        setRunning(false);
    };

    const open = (row: IssueRow) => {
        const next = new URLSearchParams(params.toString());
        next.set('issue', String(row.id));
        replaceUrl(next);
        // On a phone the panel sits below the list.
        requestAnimationFrame(() => panelRef.current?.scrollIntoView?.({ block: 'nearest' }));
    };

    const close = useCallback(() => {
        const closed = issueParam;
        const next = new URLSearchParams(params.toString());
        next.delete('issue');
        replaceUrl(next);
        // Focus goes back to the title, or to the heading when the issue is not on this page.
        ((closed !== null ? titles.current.get(closed) : undefined) ?? headingRef.current)?.focus();
    }, [issueParam, params, replaceUrl]);

    useEffect(() => {
        if (issueParam === null) return;
        const onKey = (e: KeyboardEvent) => {
            if (e.key !== 'Escape' || e.defaultPrevented) return;
            // A reply being written stays open, the draft is not thrown away by Escape.
            const target = e.target;
            if (target instanceof HTMLTextAreaElement && target.hasAttribute('data-reply-box') && target.value.trim() !== '') return;
            close();
        };
        document.addEventListener('keydown', onKey);
        return () => document.removeEventListener('keydown', onKey);
    }, [issueParam, close]);

    const titleRef = useCallback((issueId: number, el: HTMLButtonElement | null) => {
        if (el) titles.current.set(issueId, el);
        else titles.current.delete(issueId);
    }, []);

    const repoName =
        filters.repoIds.length === 1
            ? (repos.find((r) => r.value === filters.repoIds[0])?.label ?? rows.find((r) => r.repositoryId === filters.repoIds[0])?.repoName)
            : undefined;
    const pages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1;
    const returnTo = params.toString() ? `${pathname}?${params.toString()}` : pathname;

    return (
        <div className="-m-8 flex flex-wrap items-start">
            <section aria-label="Issue list" className="box-border flex min-w-0 flex-[999_1_480px] flex-col gap-5 p-8">
                <div className="flex flex-wrap items-baseline justify-between gap-3">
                    <h1 ref={headingRef} tabIndex={-1} className="text-[28px] font-bold wrap-anywhere outline-none">
                        {headingOf(filters, repoName)}
                    </h1>
                    {data && <div className="text-sm text-gray-600">{plural(data.total, 'issue', 'issues')}</div>}
                </div>

                <BoardFilters
                    filters={filters}
                    onChange={setFilters}
                    repos={repos}
                    reposLoading={reposLoading}
                    labels={labels}
                    labelsLoading={labelsLoading}
                >
                    <label className="flex items-center gap-2 text-sm text-gray-700">
                        State
                        <select
                            value={state}
                            onChange={(e) => setState(parseState(e.target.value))}
                            className="rounded-lg border border-gray-300 bg-white px-2.5 py-2 text-sm text-gray-900"
                        >
                            {STATES.map((s) => (
                                <option key={s.value} value={s.value}>
                                    {s.label}
                                </option>
                            ))}
                        </select>
                    </label>
                </BoardFilters>

                <BulkBar
                    selected={selectedRows.length}
                    running={running}
                    addLabels={addLabels}
                    addLabelsLoading={addLabelsLoading}
                    removeLabels={removeLabels}
                    columns={columns}
                    githubSignInNeeded={githubSignInNeeded}
                    signInHref={signInHref(returnTo)}
                    onRun={(action) => void run(action)}
                />

                {results && <BulkResults results={results} onDismiss={() => setResults(null)} />}
                {loadError && <Alert variant="error">{loadError}</Alert>}
                {!data && !loadError && <p className="text-sm text-gray-600">Loading...</p>}
                {data && rows.length === 0 && (
                    <p className="rounded-xl border border-gray-200 bg-white px-4 py-6 text-sm text-gray-600">No issues match.</p>
                )}
                {rows.length > 0 && (
                    <IssueTable
                        rows={rows}
                        columns={columns}
                        selected={selected}
                        onSelect={onSelect}
                        openIssueId={issueParam}
                        onOpen={open}
                        titleRef={titleRef}
                    />
                )}
                {pages > 1 && (
                    <nav aria-label="Pages" className="flex items-center justify-end gap-3 text-sm text-gray-700">
                        <button
                            type="button"
                            disabled={pageNo <= 1}
                            onClick={() => turnPage(pageNo - 1)}
                            className="rounded-lg border border-gray-300 bg-white px-3 py-1.5 disabled:text-gray-500"
                        >
                            Previous
                        </button>
                        <span>
                            Page {pageNo} of {pages}
                        </span>
                        <button
                            type="button"
                            disabled={pageNo >= pages}
                            onClick={() => turnPage(pageNo + 1)}
                            className="rounded-lg border border-gray-300 bg-white px-3 py-1.5 disabled:text-gray-500"
                        >
                            Next
                        </button>
                    </nav>
                )}
            </section>

            {issueParam !== null && (
                <IssuePanel
                    key={issueParam}
                    ref={panelRef}
                    issueId={issueParam}
                    signInHref={signInHref(returnTo)}
                    githubSignInNeeded={githubSignInNeeded}
                    onGitHubSignInNeeded={() => setGithubSignInNeeded(true)}
                    onClose={close}
                    onChanged={() => void load(query)}
                />
            )}
        </div>
    );
}
