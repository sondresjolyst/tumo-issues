'use client';

import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { usePathname, useRouter, useSearchParams } from 'next/navigation';
import { Alert } from '@sjolystinnovation/app-kit/ui';
import { BoardFilters } from '@/components/board/BoardFilters';
import { IssuePanel } from '@/components/inbox/IssuePanel';
import type { MultiSelectOption } from '@/components/MultiSelect';
import { GITHUB_SIGN_IN_NEEDED } from '@/lib/actionErrors';
import { formatBulkProgress } from '@/lib/bulkProgress';
import { readBulkRun, storeBulkRun, type StoredBulkRun } from '@/lib/bulkRunStore';
import { storeHideBots, useStoredHideBots } from '@/lib/hideBotsStore';
import { toggleIds } from '@/lib/selection';
import { useBulkRunFollow } from '@/lib/useBulkRunFollow';
import { useEscapeClose } from '@/lib/useEscapeClose';
import { useOutsideClose } from '@/lib/useOutsideClose';
import { usePanelLeave } from '@/lib/panelLeave';
import { useStaleOnError } from '@/lib/useStaleOnError';
import { useVisiblePolling } from '@/lib/useVisiblePolling';
import { issueFiltersToParams, parseIssueFilters, type IssueFilters } from '@/lib/issueFilters';
import { signInHref } from '@/lib/returnTo';
import { getColumns } from '@/services/board';
import { listIssues, runBulk, type BulkAction, type IssueListQuery } from '@/services/issueList';
import { getLabels } from '@/services/labels';
import { getRepoLabels, getRepos } from '@/services/repos';
import { useRunnerStatus } from '@/services/runnerStatus';
import type { BoardColumn, BulkResult, BulkRun, IssueList, IssueListState, IssueRow } from '@/services/types';
import { useRefreshUntriaged } from '@/services/untriaged';
import { HeadingAside } from '@/components/HeadingAside';
import { BulkBar } from './BulkBar';
import { BulkResults, CLOSED_OUTSIDE_DONE, isDone, type NamedBulkResult } from './BulkResults';
import { IssueTable, rowName } from './IssueTable';

const POLL_MS = 30_000;

/**
 * The issues an action was asked for, in the order chosen, with the run that answers for them once it is known and
 * the filter it ran on.
 */
interface ShownRun {
    runId: number | null;
    filterKey: string;
    rows: { id: number; name: string; leftOut: boolean }[];
}

/** The page's GitHub run while it has issues to go. */
interface PageRun {
    id: number;
    action: string;
    label: string | null;
    total: number;
    finished: number;
}

/**
 * Results of a run, and the filter they belong to. They show only on that filter. Once the run has ended, `missed`
 * holds the issues that failed or were not tried.
 */
interface ShownResults {
    filterKey: string;
    named: NamedBulkResult[];
    missed: number[] | null;
}

/** One named result per chosen issue. A closed issue left out of a move says why, and an issue the answer lacks was not tried. */
function nameResults(shown: ShownRun, answer: BulkRun | null): NamedBulkResult[] {
    const byId = new Map(answer?.results.map((r) => [r.issueId, r]));
    return shown.rows.map((row): NamedBulkResult => {
        const result: BulkResult = row.leftOut
            ? { issueId: row.id, outcome: 'NotAttempted', code: CLOSED_OUTSIDE_DONE }
            : (byId.get(row.id) ?? { issueId: row.id, outcome: 'NotAttempted', code: null });
        return { ...result, name: row.name };
    });
}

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
    const { refresh: refreshRunner } = useRunnerStatus();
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
    const { loadError, reconnecting, succeeded, failed } = useStaleOnError(query);
    const [selected, setSelected] = useState<ReadonlySet<number>>(new Set());
    const [columns, setColumns] = useState<BoardColumn[]>([]);
    const [repos, setRepos] = useState<MultiSelectOption<number>[]>([]);
    const [reposLoading, setReposLoading] = useState(true);
    const [labels, setLabels] = useState<MultiSelectOption<string>[]>([]);
    const [labelsLoading, setLabelsLoading] = useState(true);
    const [repoLabels, setRepoLabels] = useState<ReadonlyMap<number, string[]>>(new Map());
    const [running, setRunning] = useState(false);
    const [results, setResults] = useState<ShownResults | null>(null);
    const [pageRun, setPageRun] = useState<PageRun | null>(null);
    // The run shown when the owner left the page is followed again until its first answer says whether it still
    // runs, and its results show again on the filter it ran on, the final ones once it has ended.
    const [kept] = useState(() => (typeof window === 'undefined' ? null : readBulkRun()));
    const [restoredId, setRestoredId] = useState(kept?.runId ?? null);
    const restored = useRef<StoredBulkRun | null>(kept);
    const [runError, setRunError] = useState<string | null>(null);
    const [githubSignInNeeded, setGithubSignInNeeded] = useState(false);

    // A page past the end, as after a bulk run that emptied the last page, moves to the new last page and loads it.
    const pages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1;
    if (data && data.page === pageNo && pageNo > pages) setPaging({ key: filterKey, page: pages });

    const titles = useRef(new Map<number, HTMLButtonElement>());
    const panelRef = useRef<HTMLElement>(null);
    const headingRef = useRef<HTMLHeadingElement>(null);
    const { leaveRef, afterLeave } = usePanelLeave(params.toString());
    const labelRequests = useRef(new Set<number>());

    // Only the newest request may show its answer, so a slow one never overwrites a later filter.
    const sequence = useRef(0);
    const load = useCallback(async (q: IssueListQuery) => {
        const mine = ++sequence.current;
        try {
            const list = await listIssues(q);
            if (mine !== sequence.current) return;
            setData(list);
            succeeded();
            // Only issues on screen stay selected, so an action never reaches one the owner cannot see.
            const shown = new Set(list.items.map((r) => r.id));
            setSelected((current) => new Set([...current].filter((id) => shown.has(id))));
        } catch (err) {
            if (mine !== sequence.current) return;
            failed(err, err instanceof Error ? err.message : 'Could not load the issues.');
        }
    }, [succeeded, failed]);

    // Loads now and every 30 s while the tab is visible.
    const poll = useCallback(() => void load(query), [load, query]);
    useVisiblePolling(poll, POLL_MS);

    // The run whose results show, so a run that finishes after a later action leaves that action's results alone.
    const shown = useRef<ShownRun | null>(kept && { runId: kept.runId, filterKey: kept.filterKey, rows: kept.rows });
    const latestQuery = useRef(query);
    useEffect(() => {
        latestQuery.current = query;
    }, [query]);

    const showResults = useCallback((named: NamedBulkResult[], key: string) => {
        setResults({ filterKey: key, named, missed: null });
        if (named.some((r) => r.code === GITHUB_SIGN_IN_NEEDED)) setGithubSignInNeeded(true);
    }, []);

    /** Keeps the issues of an ended run that failed or were not tried, for the effect below to select. */
    const keepMissed = useCallback((named: NamedBulkResult[], key: string) => {
        const missed = named.filter((r) => !isDone(r)).map((r) => r.issueId);
        setResults((current) => (current?.filterKey === key ? { ...current, missed } : current));
    }, []);

    // The missed issues are selected on the filter the run ran on, also on the way back to it, so the owner can try
    // them again. A run never selects issues for another list. It is set while rendering, when the results or the
    // filter changed.
    const [seen, setSeen] = useState({ results, filterKey });
    if (seen.results !== results || seen.filterKey !== filterKey) {
        setSeen({ results, filterKey });
        if (results?.missed && results.filterKey === filterKey) setSelected(new Set(results.missed));
    }

    // Follows the page's GitHub run until no issue is pending, and reloads the list as issues finish.
    const runId = pageRun?.id ?? restoredId;
    const endRun = () => {
        setPageRun(null);
        setRestoredId(null);
        restored.current = null;
        // The sidebar drops the run now instead of at its next poll.
        refreshRunner();
    };
    useBulkRunFollow(runId, {
        onProgress: (answer) => {
            const mine = shown.current?.runId === answer.id ? shown.current : null;
            const named = mine ? nameResults(mine, answer) : null;
            if (mine && named) showResults(named, mine.filterKey);
            if (answer.finished >= answer.total) {
                endRun();
                if (mine && named) keepMissed(named, mine.filterKey);
            } else {
                const back = restored.current?.runId === answer.id ? restored.current : null;
                setPageRun((current) =>
                    current?.id === answer.id
                        ? { ...current, finished: answer.finished }
                        : back
                          ? { id: back.runId, action: back.action, label: back.label, total: back.total, finished: answer.finished }
                          : current,
                );
            }
            void load(latestQuery.current);
        },
        onLost: (error) => {
            if (error === null && readBulkRun()?.runId === runId) storeBulkRun(null);
            endRun();
            setRunError(error ? 'Could not load the progress of the bulk action.' : 'The bulk action is gone, so its progress no longer shows here.');
            void load(latestQuery.current);
        },
    });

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

    const onSelect = (ids: number[], checked: boolean) => setSelected((current) => toggleIds(current, ids, checked));

    const run = async (action: BulkAction) => {
        const chosen = selectedRows;
        // A closed card outside the Done column drops off the board, so a move leaves closed issues out unless it goes to Done.
        const target = action.kind === 'move' ? columns.find((c) => c.id === action.columnId) : undefined;
        const leaveOut = (r: IssueRow) => action.kind === 'move' && r.state === 'Closed' && target?.role !== 'Done';
        const send = chosen.filter((r) => !leaveOut(r)).map((r) => r.id);

        const mine: ShownRun = {
            runId: null,
            filterKey,
            rows: chosen.map((r) => ({ id: r.id, name: rowName(r), leftOut: leaveOut(r) })),
        };
        shown.current = mine;
        // A run kept from an earlier visit gives way to the new one.
        restored.current = null;
        setRestoredId(null);

        setRunning(true);
        setResults(null);
        setRunError(null);
        const answer = send.length > 0 ? await runBulk(send, action) : null;
        mine.runId = answer?.id ?? null;
        const named = nameResults(mine, answer);
        showResults(named, filterKey);

        // A GitHub action runs in the background. The page follows it, and the sidebar learns of it at once.
        if (answer?.id != null) {
            refreshRunner();
            const label = action.kind === 'addLabel' || action.kind === 'removeLabel' ? action.label : null;
            storeBulkRun({ runId: answer.id, filterKey, action: action.kind, label, total: answer.total, rows: mine.rows });
            if (answer.finished < answer.total) {
                setPageRun({ id: answer.id, action: action.kind, label, total: answer.total, finished: answer.finished });
                setRunning(false);
                return;
            }
        }

        if (answer?.id == null) storeBulkRun(null);
        keepMissed(named, filterKey);
        if (action.kind === 'triage') refreshUntriaged();
        await load(query);
        setRunning(false);
    };

    const dismissResults = () => {
        // A dismissed run no longer shows its results or changes the selection when it ends.
        shown.current = null;
        storeBulkRun(null);
        setResults(null);
    };

    const open = (row: IssueRow) =>
        afterLeave(() => {
            const next = new URLSearchParams(params.toString());
            next.set('issue', String(row.id));
            replaceUrl(next);
            // On a phone the panel sits below the list.
            requestAnimationFrame(() => panelRef.current?.scrollIntoView?.({ block: 'nearest' }));
        });

    const close = useCallback(
        () =>
            afterLeave(() => {
                const closed = issueParam;
                const next = new URLSearchParams(params.toString());
                next.delete('issue');
                replaceUrl(next);
                // Focus goes back to the title, or to the heading when the issue is not on this page.
                ((closed !== null ? titles.current.get(closed) : undefined) ?? headingRef.current)?.focus();
            }),
        [issueParam, params, replaceUrl, afterLeave],
    );

    useEscapeClose(issueParam !== null, close);
    useOutsideClose(issueParam !== null, panelRef, close);

    const titleRef = useCallback((issueId: number, el: HTMLButtonElement | null) => {
        if (el) titles.current.set(issueId, el);
        else titles.current.delete(issueId);
    }, []);

    const repoName =
        filters.repoIds.length === 1
            ? (repos.find((r) => r.value === filters.repoIds[0])?.label ?? rows.find((r) => r.repositoryId === filters.repoIds[0])?.repoName)
            : undefined;
    const returnTo = params.toString() ? `${pathname}?${params.toString()}` : pathname;

    return (
        <div className="-m-8 flex flex-wrap items-start">
            <section aria-label="Issue list" className="box-border flex min-w-0 flex-[999_1_480px] flex-col gap-5 p-8">
                <div className="flex flex-wrap items-baseline justify-between gap-3">
                    <h1 ref={headingRef} tabIndex={-1} className="text-[28px] font-bold wrap-anywhere outline-none">
                        {headingOf(filters, repoName)}
                    </h1>
                    <HeadingAside reconnecting={reconnecting}>{data && plural(data.total, 'issue', 'issues')}</HeadingAside>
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
                    progress={pageRun && formatBulkProgress(pageRun)}
                    addLabels={addLabels}
                    addLabelsLoading={addLabelsLoading}
                    removeLabels={removeLabels}
                    columns={columns}
                    githubSignInNeeded={githubSignInNeeded}
                    signInHref={signInHref(returnTo)}
                    onRun={(action) => void run(action)}
                />

                {results?.filterKey === filterKey && <BulkResults results={results.named} onDismiss={dismissResults} />}
                {runError && <Alert variant="error">{runError}</Alert>}
                {loadError && <Alert variant="error">{loadError}</Alert>}
                {!data && !loadError && <p className="text-sm text-gray-600">Loading...</p>}
                {data && data.page === pageNo && rows.length === 0 && (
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
                    leaveRef={leaveRef}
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
