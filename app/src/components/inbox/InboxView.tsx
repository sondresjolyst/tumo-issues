'use client';

import { useCallback, useEffect, useId, useMemo, useRef, useState } from 'react';
import { usePathname, useRouter, useSearchParams } from 'next/navigation';
import { Alert } from '@sjolystinnovation/app-kit/ui';
import { storeHideBots, useStoredHideBots } from '@/lib/hideBotsStore';
import { storeShowTriaged, useStoredShowTriaged } from '@/lib/showTriagedStore';
import { toggleIds } from '@/lib/selection';
import { useEscapeClose } from '@/lib/useEscapeClose';
import { useOutsideClose } from '@/lib/useOutsideClose';
import { usePanelLeave } from '@/lib/panelLeave';
import { useStaleOnError } from '@/lib/useStaleOnError';
import { useVisiblePolling } from '@/lib/useVisiblePolling';
import { signInHref } from '@/lib/returnTo';
import { getInbox, triage, type InboxQuery } from '@/services/inbox';
import { getRepos } from '@/services/repos';
import type { InboxItem, InboxPage, InboxShow } from '@/services/types';
import { useRefreshUntriaged } from '@/services/untriaged';
import { HeadingAside } from '@/components/HeadingAside';
import { InboxFilters } from './InboxFilters';
import { InboxList } from './InboxList';
import { IssuePanel } from './IssuePanel';
import type { RepoOption } from './RepoMultiSelect';

const POLL_MS = 30_000;

const parseIds = (text: string | null): number[] =>
    (text ?? '')
        .split(',')
        .map((s) => Number(s))
        .filter((n) => Number.isSafeInteger(n) && n > 0);

const parseShow = (text: string | null): InboxShow => (text === 'issues' || text === 'comments' ? text : 'all');

const plural = (n: number, one: string, many: string) => `${n} ${n === 1 ? one : many}`;

/** The inbox: filters, the list and the issue panel. The filters and the open issue live in the URL. */
export function InboxView() {
    const params = useSearchParams();
    const router = useRouter();
    const pathname = usePathname();
    const refreshUntriaged = useRefreshUntriaged();
    const storedHideBots = useStoredHideBots();
    const storedShowTriaged = useStoredShowTriaged();

    const reposParam = params.get('repos');
    const repoIds = useMemo(() => parseIds(reposParam), [reposParam]);
    const show = parseShow(params.get('show'));
    const hideBotsParam = params.get('hideBots');
    const hideBots = hideBotsParam === null ? storedHideBots : hideBotsParam === '1';
    const triagedParam = params.get('triaged');
    const showTriaged = triagedParam === null ? storedShowTriaged : triagedParam === '1';
    const issueParam = parseIds(params.get('issue'))[0] ?? null;

    const [pageNo, setPageNo] = useState(1);
    const [data, setData] = useState<InboxPage | null>(null);
    const [selected, setSelected] = useState<ReadonlySet<number>>(new Set());
    const [triaging, setTriaging] = useState(false);
    const [triageError, setTriageError] = useState<string | null>(null);
    const [repos, setRepos] = useState<RepoOption[]>([]);
    const [reposLoading, setReposLoading] = useState(true);
    const [githubSignInNeeded, setGithubSignInNeeded] = useState(false);
    const reasonId = useId();

    const rowButtons = useRef(new Map<number, HTMLButtonElement>());
    const openedFrom = useRef<number | null>(null);
    const panelRef = useRef<HTMLElement>(null);
    const headingRef = useRef<HTMLHeadingElement>(null);
    const { leaveRef, afterLeave } = usePanelLeave(params.toString());

    const query = useMemo<InboxQuery>(
        () => ({ repoIds, hideBots, show, page: pageNo, includeTriaged: showTriaged }),
        [repoIds, hideBots, show, pageNo, showTriaged],
    );
    const { loadError, reconnecting, succeeded, failed } = useStaleOnError(query);

    // Only the newest request may show its answer, so a slow one never overwrites a later filter.
    const sequence = useRef(0);
    const load = useCallback(async (q: InboxQuery) => {
        const mine = ++sequence.current;
        try {
            const page = await getInbox(q);
            if (mine !== sequence.current) return;
            setData(page);
            succeeded();
        } catch (err) {
            if (mine !== sequence.current) return;
            failed(err, err instanceof Error ? err.message : 'Could not load the inbox.');
        }
    }, [succeeded, failed]);

    // Loads now and every 30 s while the tab is visible. A poll leaves the selection alone.
    const poll = useCallback(() => void load(query), [load, query]);
    useVisiblePolling(poll, POLL_MS);

    useEffect(() => {
        let active = true;
        getRepos()
            .then(
                (list) => active && setRepos(list.rows.map((r) => ({ id: r.id, name: r.name }))),
                () => {},
            )
            .finally(() => active && setReposLoading(false));
        return () => {
            active = false;
        };
    }, []);

    const setParams = (changes: Record<string, string | null>) => {
        const next = new URLSearchParams(params.toString());
        for (const [key, value] of Object.entries(changes)) {
            if (value === null) next.delete(key);
            else next.set(key, value);
        }
        const qs = next.toString();
        router.replace(qs ? `${pathname}?${qs}` : pathname, { scroll: false });
    };

    /** A new filter starts from the first page with nothing selected. */
    const setFilter = (changes: Record<string, string | null>) => {
        setPageNo(1);
        setSelected(new Set());
        setParams(changes);
    };

    /** Another page shows other items, so the selection starts empty. */
    const turnPage = (to: number) => {
        setSelected(new Set());
        setPageNo(to);
    };

    const onHideBots = (hide: boolean) => {
        storeHideBots(hide);
        setFilter({ hideBots: hide ? '1' : null });
    };

    const onShowTriaged = (on: boolean) => {
        storeShowTriaged(on);
        setFilter({ triaged: on ? '1' : null });
    };

    const onSelect = (ids: number[], checked: boolean) => setSelected((current) => toggleIds(current, ids, checked));

    const markTriaged = async () => {
        setTriaging(true);
        setTriageError(null);
        let failure: string | null = null;
        try {
            await triage([...selected]);
            setSelected(new Set());
        } catch (err) {
            // A batch may have gone through before the failure, so the list reloads either way.
            failure = err instanceof Error ? err.message : 'Could not mark them triaged.';
        }
        // With triaged items shown they move down the list, so the pages shift and the list starts over. Without
        // them the page reloads, and moves back when it is past the last page.
        if (pageNo === 1 || !showTriaged) await load(query);
        else setPageNo(1);
        refreshUntriaged();
        setTriageError(failure);
        setTriaging(false);
    };

    const open = (item: InboxItem) =>
        afterLeave(() => {
            openedFrom.current = item.id;
            setParams({ issue: String(item.issueId) });
            // On a phone the panel sits below the list.
            requestAnimationFrame(() => panelRef.current?.scrollIntoView?.({ block: 'nearest' }));
        });

    const close = useCallback(
        () =>
            afterLeave(() => {
                const closedIssue = issueParam;
                const next = new URLSearchParams(params.toString());
                next.delete('issue');
                const qs = next.toString();
                router.replace(qs ? `${pathname}?${qs}` : pathname, { scroll: false });
                const fromRow = openedFrom.current !== null ? rowButtons.current.get(openedFrom.current) : undefined;
                const fallback = data?.items.find((i) => i.issueId === closedIssue);
                const row = fromRow ?? (fallback ? rowButtons.current.get(fallback.id) : undefined);
                // With no row for the issue on this page, focus goes to the heading so it is not lost.
                (row ?? headingRef.current)?.focus();
                openedFrom.current = null;
            }),
        [issueParam, params, pathname, router, data, afterLeave],
    );

    useEscapeClose(issueParam !== null, close);
    useOutsideClose(issueParam !== null, panelRef, close);

    const rowRef = useCallback((id: number, el: HTMLButtonElement | null) => {
        if (el) rowButtons.current.set(id, el);
        else rowButtons.current.delete(id);
    }, []);

    const pages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1;
    const pastLastPage = data !== null && data.page === pageNo && pageNo > pages;
    if (pastLastPage) setPageNo(pages);
    const repoTotal = repoIds.length > 0 ? repoIds.length : (data?.repoCount ?? 0);

    const actions = (
        <>
            <span id={reasonId} className="text-[13px] text-gray-600">
                {selected.size === 0 ? 'Select items to act on them' : `${selected.size} selected`}
            </span>
            <button
                type="button"
                disabled={selected.size === 0 || triaging}
                aria-describedby={selected.size === 0 ? reasonId : undefined}
                onClick={() => void markTriaged()}
                className="rounded-lg border border-gray-300 bg-white px-3.5 py-2 text-sm text-gray-900 hover:bg-gray-50 disabled:cursor-not-allowed disabled:border-gray-200 disabled:bg-gray-100 disabled:text-gray-500"
            >
                {triaging ? 'Marking...' : 'Mark triaged'}
            </button>
        </>
    );

    return (
        <div className="-m-8 flex flex-wrap items-start">
            <section aria-label="Inbox list" className="box-border flex min-w-0 flex-[999_1_480px] flex-col gap-5 p-8">
                <div className="flex flex-wrap items-baseline justify-between gap-3">
                    <h1 ref={headingRef} tabIndex={-1} className="text-[28px] font-bold outline-none">
                        Inbox
                    </h1>
                    <HeadingAside reconnecting={reconnecting}>
                        {data && (
                            <>
                                {data.untriagedCount} untriaged across {plural(repoTotal, 'repo', 'repos')}
                            </>
                        )}
                    </HeadingAside>
                </div>

                <InboxFilters
                    repos={repos}
                    reposLoading={reposLoading}
                    repoIds={repoIds}
                    onRepoIds={(ids) => setFilter({ repos: ids.length > 0 ? ids.join(',') : null })}
                    show={show}
                    onShow={(value) => setFilter({ show: value === 'all' ? null : value })}
                    hideBots={hideBots}
                    onHideBots={onHideBots}
                    showTriaged={showTriaged}
                    onShowTriaged={onShowTriaged}
                    actions={actions}
                />

                {triageError && <Alert variant="error">{triageError}</Alert>}
                {loadError && <Alert variant="error">{loadError}</Alert>}
                {!data && !loadError && <p className="text-sm text-gray-600">Loading...</p>}
                {/* While another page loads the old answer is not shown as empty. */}
                {data && data.page === pageNo && !pastLastPage && data.items.length === 0 && (
                    <p className="rounded-xl border border-gray-200 bg-white px-4 py-6 text-sm text-gray-600">
                        {showTriaged ? 'No issues or comments match.' : 'Nothing to triage.'}
                    </p>
                )}
                {data && data.items.length > 0 && (
                    <InboxList
                        items={data.items}
                        selected={selected}
                        onSelect={onSelect}
                        openIssueId={issueParam}
                        onOpen={open}
                        rowRef={rowRef}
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
                    signInHref={signInHref(params.toString() ? `${pathname}?${params.toString()}` : pathname)}
                    githubSignInNeeded={githubSignInNeeded}
                    onGitHubSignInNeeded={() => setGithubSignInNeeded(true)}
                    onClose={close}
                />
            )}
        </div>
    );
}
