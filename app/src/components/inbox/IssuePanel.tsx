'use client';

import { useEffect, useId, useRef, useState, type Ref, type RefObject } from 'react';
import Link from 'next/link';
import { Markdown } from '@sjolystinnovation/app-kit/markdown';
import { Alert, TextArea } from '@sjolystinnovation/app-kit/ui';
import { actionErrorText, codeText, errorCode, GITHUB_SIGN_IN_NEEDED, PLAN_CONFLICT } from '@/lib/actionErrors';
import { readDraft, readNoteDraft, writeDraft, writeNoteDraft } from '@/lib/drafts';
import type { PanelLeave } from '@/lib/panelLeave';
import { ageAgo } from '@/lib/time';
import { getColumns } from '@/services/board';
import { changeIssueLabels, getIssue, getPanelWrites, postComment, savePlan, setIssueState } from '@/services/issues';
import {
    PRIORITIES,
    type BoardColumn,
    type IssueAction,
    type IssueDetail,
    type IssueLabel,
    type PanelWrite,
    type Plan,
    type PlanRequest,
    type Priority,
} from '@/services/types';
import { LabelEditor } from './LabelEditor';
import { LinkedPullRequests } from './LinkedPullRequests';
import { SavedReplyPicker } from './SavedReplyPicker';

export interface IssuePanelProps {
    issueId: number;
    /** The sign-in page with a way back to this issue. */
    signInHref: string;
    /** True once GitHub has answered that the owner must sign in again. It holds until the page reloads. */
    githubSignInNeeded: boolean;
    onGitHubSignInNeeded: () => void;
    onClose: () => void;
    /** Called after a saved plan, state or label change, so a page showing the issue can reload. */
    onChanged?: () => void;
    ref?: Ref<HTMLElement>;
    /** Gets the panel's save for typed text, which runs before the page closes the panel or switches issue. */
    leaveRef?: RefObject<PanelLeave | null>;
}

const DEFAULT_PRIORITY: Priority = 'Normal';
const NOTE_MAX = 4000;

/** The plan as the panel holds it. A null column means the issue has no plan yet, so it sits in the Inbox role column. */
type PanelPlan = Omit<PlanRequest, 'columnId'> & { columnId: number | null };

const NO_PLAN: PanelPlan = { columnId: null, priority: DEFAULT_PRIORITY, note: null };

const planOf = (plan: Plan | null): PanelPlan => ({
    columnId: plan?.columnId ?? null,
    priority: plan?.priority ?? DEFAULT_PRIORITY,
    note: plan?.note ?? null,
});

const WAITING = 'Waiting to go to GitHub. It goes out by itself.';
const WAITING_FOR_SIGN_IN = 'Waiting to go to GitHub.';
const ALREADY_POSTED = 'You posted this comment a moment ago.';
const MAY_HAVE_POSTED = 'commentMayHavePosted';

/** How often the panel looks again while a change is on the way to GitHub, and later how often once it waited a minute. */
export const WRITES_POLL_MS = 3000;
export const WRITES_SLOW_POLL_MS = 15000;
const SLOW_AFTER_MS = 60000;

const NEW_LABEL_COLOR = 'ededed';

const sameLabel = (a: string, b: string | null) => a.trim().toLowerCase() === (b ?? '').trim().toLowerCase();

/** The issue's labels as they will be once its label changes on the way to GitHub have gone out. */
function labelsToBe(labels: IssueLabel[], writes: PanelWrite[]): IssueLabel[] {
    let next = labels;
    for (const w of writes) {
        if (w.status === 'failed' || (w.kind !== 'AddLabel' && w.kind !== 'RemoveLabel')) continue;
        const name = w.value ?? '';
        if (w.kind === 'RemoveLabel') next = next.filter((l) => !sameLabel(l.name, name));
        else if (!next.some((l) => sameLabel(l.name, name))) next = [...next, { name, color: NEW_LABEL_COLOR }];
    }
    return next;
}

const EXCERPT = 60;

function writeName(write: PanelWrite): string {
    switch (write.kind) {
        case 'Comment': {
            const text = (write.value ?? '').trim();
            return `Comment: ${text.length > EXCERPT ? `${text.slice(0, EXCERPT)}...` : text}`;
        }
        case 'Close':
            return 'Close issue';
        case 'Reopen':
            return 'Reopen issue';
        case 'AddLabel':
            return `Add label ${write.value ?? ''}`;
        case 'RemoveLabel':
            return `Remove label ${write.value ?? ''}`;
    }
}

const sameText = (a: string, b: string | null) => a.replace(/\r\n/g, '\n').trim() === (b ?? '').replace(/\r\n/g, '\n').trim();

const selectClass = 'rounded-lg border border-gray-300 bg-white px-2.5 py-2 text-sm text-gray-900 disabled:bg-gray-100';
const badgeClass = 'rounded-full bg-gray-100 px-2 text-xs text-gray-700';

type Pending = 'comment' | 'state' | null;

/** The issue beside the inbox, where the owner plans it and acts on it on GitHub. */
export function IssuePanel({ issueId, signInHref, githubSignInNeeded, onGitHubSignInNeeded, onClose, onChanged, ref, leaveRef }: IssuePanelProps) {
    const [detail, setDetail] = useState<IssueDetail | null>(null);
    const [loadError, setLoadError] = useState<string | null>(null);
    const [columns, setColumns] = useState<BoardColumn[] | null>(null);
    const [columnsError, setColumnsError] = useState<string | null>(null);
    const [column, setColumn] = useState<number | null>(null);
    const [priority, setPriority] = useState<Priority>(DEFAULT_PRIORITY);
    const [note, setNote] = useState('');
    const [savedNote, setSavedNote] = useState('');
    const [planError, setPlanError] = useState<string | null>(null);
    const [reply, setReply] = useState(() => (typeof window === 'undefined' ? '' : readDraft(issueId)));
    const [replyError, setReplyError] = useState<string | undefined>();
    const [pending, setPending] = useState<Pending>(null);
    const [actionError, setActionError] = useState<string | null>(null);
    const [notice, setNotice] = useState<string | null>(null);
    const [writes, setWrites] = useState<PanelWrite[]>([]);
    const openWrites = useRef<PanelWrite[]>([]);
    const seenDone = useRef(new Set<number>());
    const noteHelpId = useId();
    const signInId = useId();
    const replyRef = useRef<HTMLDivElement>(null);
    const noteBoxRef = useRef<HTMLDivElement>(null);
    // The note and reply as typed and the note as saved, for the handlers that run outside a render.
    const noteText = useRef('');
    const savedNoteText = useRef('');
    const replyText = useRef(reply);
    const pendingSaves = useRef(0);
    // Set when a close found the note unsaved, and by Close without saving, which lets the panel go.
    const [leaveFailed, setLeaveFailed] = useState(false);
    const letGo = useRef(false);

    /** Shows the typed note and keeps it in storage until it is saved. */
    const showNote = (text: string) => {
        noteText.current = text;
        setNote(text);
        writeNoteDraft(issueId, text === savedNoteText.current ? null : text);
    };
    const markSaved = (text: string) => {
        savedNoteText.current = text;
        setSavedNote(text);
        if (noteText.current === text) writeNoteDraft(issueId, null);
    };
    const columnsErrorId = useId();

    // The plan as the owner last set it here, and as the server last confirmed it.
    const localPlan = useRef<PanelPlan>(NO_PLAN);
    const confirmedPlan = useRef<PanelPlan>(NO_PLAN);
    const planQueue = useRef<Promise<void>>(Promise.resolve());
    const planTicket = useRef(0);

    const inboxId = columns?.find((c) => c.role === 'Inbox')?.id ?? null;

    const showPlan = (plan: PanelPlan) => {
        confirmedPlan.current = plan;
        localPlan.current = { ...plan, note: localPlan.current.note };
        setColumn(plan.columnId);
        setPriority(plan.priority);
    };

    const showDetail = (next: IssueDetail) => {
        setDetail(next);
        showPlan(planOf(next.plan));
    };

    useEffect(() => {
        let active = true;
        getIssue(issueId).then(
            (loaded) => {
                if (!active) return;
                setDetail(loaded);
                localPlan.current = planOf(loaded.plan);
                confirmedPlan.current = planOf(loaded.plan);
                setColumn(loaded.plan?.columnId ?? null);
                setPriority(loaded.plan?.priority ?? DEFAULT_PRIORITY);
                // A note typed before a reload or a closed panel comes back until it is saved.
                const server = loaded.plan?.note ?? '';
                const typed = readNoteDraft(issueId) ?? server;
                savedNoteText.current = server;
                noteText.current = typed;
                setSavedNote(server);
                setNote(typed);
                if (typed === server) writeNoteDraft(issueId, null);
            },
            (err: unknown) => active && setLoadError(actionErrorText(err, 'Could not load the issue.')),
        );
        return () => {
            active = false;
        };
    }, [issueId]);

    useEffect(() => {
        let active = true;
        getColumns().then(
            (loaded) => active && setColumns(loaded),
            (err: unknown) => active && setColumnsError(actionErrorText(err, 'Could not load the columns.')),
        );
        return () => {
            active = false;
        };
    }, []);

    const applyPlan = (saved: Plan) => {
        setDetail((d) => (d ? { ...d, plan: saved } : d));
        showPlan(planOf(saved));
        markSaved(saved.note ?? '');
    };

    /**
     * Saves one plan change. Saves run one at a time, each sends the latest local plan, and only the
     * last answer shows, so a note saved on blur and a column changed right after both stick. A first
     * save that raced with the sync gets a conflict, so it reloads the issue and saves once more.
     */
    const queuePlan = (change: Partial<PanelPlan>) => {
        localPlan.current = { ...localPlan.current, ...change };
        setColumn(localPlan.current.columnId);
        setPriority(localPlan.current.priority);
        // A shown error stays until this save answers, so nothing below it moves under the pointer.
        const ticket = ++planTicket.current;
        pendingSaves.current++;
        const attempt = async () => {
            // A later change is queued and sends this one with it.
            if (ticket !== planTicket.current) return;
            const send = (): PlanRequest | null => {
                const columnId = localPlan.current.columnId ?? inboxId;
                return columnId === null ? null : { ...localPlan.current, columnId };
            };
            // The plan controls stay disabled until the columns have loaded, so the column is known by now.
            const first = send();
            if (!first) return;
            try {
                let saved: Plan;
                try {
                    saved = await savePlan(issueId, first);
                } catch (err) {
                    if (errorCode(err) !== PLAN_CONFLICT) throw err;
                    const fresh = await getIssue(issueId);
                    setDetail((d) => (d ? { ...fresh, comments: d.comments } : fresh));
                    saved = await savePlan(issueId, send() ?? first);
                }
                // The server holds this plan now, so a later failure falls back to it.
                confirmedPlan.current = planOf(saved);
                if (ticket === planTicket.current) {
                    applyPlan(saved);
                    setPlanError(null);
                }
                onChanged?.();
            } catch (err) {
                if (ticket !== planTicket.current) return;
                const kept = confirmedPlan.current;
                const noteFailed = localPlan.current.note !== kept.note;
                localPlan.current = { ...kept, note: localPlan.current.note };
                setColumn(kept.columnId);
                setPriority(kept.priority);
                setPlanError(
                    noteFailed ? codeText(errorCode(err), 'Could not save the note.') : actionErrorText(err, 'Could not save the plan.'),
                );
            }
        };
        const save = async () => {
            try {
                await attempt();
            } finally {
                pendingSaves.current--;
            }
        };
        // The rejection handler keeps one failure from blocking every later save.
        planQueue.current = planQueue.current.then(save, save);
    };

    /**
     * Saves a typed note before the panel closes or switches issue. Without the columns the note cannot save, and it
     * waits in storage instead, so the panel still closes.
     */
    const leave: PanelLeave = () => {
        if (letGo.current || columns === null) return true;
        if (pendingSaves.current === 0 && noteText.current === savedNoteText.current) return true;
        // Waits for every save, also one queued while it waits, so the note's own save or a later one that sends it has run.
        const settle = async () => {
            while (pendingSaves.current > 0) await planQueue.current;
        };
        return (async () => {
            await settle();
            if (noteText.current !== savedNoteText.current) {
                queuePlan({ note: noteText.current || null });
                await settle();
            }
            const saved = noteText.current === savedNoteText.current;
            setLeaveFailed(!saved);
            if (!saved) noteBoxRef.current?.querySelector('textarea')?.focus();
            return saved;
        })();
    };
    const closeWithoutSaving = () => {
        letGo.current = true;
        onClose();
    };
    const leaveNow = useRef(leave);
    useEffect(() => {
        leaveNow.current = leave;
        if (leaveRef) leaveRef.current = leave;
    });
    useEffect(
        () => () => {
            if (leaveRef) leaveRef.current = null;
            // A route change closes the panel without asking. The note still tries to save, and stays in storage if it fails.
            void leaveNow.current();
        },
        [leaveRef],
    );

    // Leaving the page with text not yet saved or sent asks first.
    useEffect(() => {
        const onUnload = (e: BeforeUnloadEvent) => {
            if (noteText.current === savedNoteText.current && replyText.current.trim() === '') return;
            e.preventDefault();
            e.returnValue = '';
        };
        window.addEventListener('beforeunload', onUnload);
        return () => window.removeEventListener('beforeunload', onUnload);
    }, []);

    const failed = (err: unknown, fallback: string) => {
        if (errorCode(err) === GITHUB_SIGN_IN_NEEDED) onGitHubSignInNeeded();
        else setActionError(actionErrorText(err, fallback));
    };

    const clearReply = () => {
        setReply('');
        replyText.current = '';
        writeDraft(issueId, '');
    };

    /**
     * Loads the panel's changes on the way to GitHub. One listed as done, or one that was on the way and is no longer
     * listed, reached GitHub, so the issue loads again, and a comment's draft goes once it is the text that went out.
     */
    const loadWrites = async () => {
        let listed: PanelWrite[];
        try {
            listed = await getPanelWrites(issueId);
        } catch {
            return;
        }
        const next = listed.filter((w) => w.status !== 'done');
        const done = listed.filter((w) => w.status === 'done' && !seenDone.current.has(w.id));
        for (const w of done) seenDone.current.add(w.id);
        const landed = [...done, ...openWrites.current.filter((w) => !listed.some((n) => n.id === w.id))];
        openWrites.current = next.filter((w) => w.status !== 'failed');
        setWrites(next);
        if (landed.length === 0) return;
        if (landed.some((w) => w.kind === 'Comment' && sameText(replyText.current, w.value))) clearReply();
        getIssue(issueId).then((fresh) => {
            showDetail(fresh);
            onChanged?.();
        }, () => {});
    };
    const loadWritesNow = useRef(loadWrites);
    useEffect(() => {
        loadWritesNow.current = loadWrites;
    });

    useEffect(() => {
        void loadWritesNow.current();
    }, [issueId]);

    // While a change is on the way the panel looks again, less often after a minute, and not while the tab is hidden.
    const onTheWay = writes.some((w) => w.status !== 'failed');
    useEffect(() => {
        if (!onTheWay) return;
        const started = Date.now();
        let timer: ReturnType<typeof setTimeout>;
        const next = () => {
            timer = setTimeout(
                () => {
                    if (document.visibilityState !== 'hidden') void loadWritesNow.current();
                    next();
                },
                Date.now() - started > SLOW_AFTER_MS ? WRITES_SLOW_POLL_MS : WRITES_POLL_MS,
            );
        };
        next();
        const onVisible = () => {
            if (document.visibilityState === 'visible') void loadWritesNow.current();
        };
        document.addEventListener('visibilitychange', onVisible);
        return () => {
            clearTimeout(timer);
            document.removeEventListener('visibilitychange', onVisible);
        };
    }, [onTheWay]);

    const startAction = () => {
        setActionError(null);
        setNotice(null);
    };

    /**
     * Shows how a change ended. Returns true when it reached GitHub. A change that waits goes out later by itself, so
     * the panel keeps what it shows and says so.
     */
    const answered = (answer: IssueAction): boolean => {
        switch (answer.status) {
            case 'done':
                showDetail(answer.issue);
                return true;
            case 'alreadyPosted':
                showDetail(answer.issue);
                setNotice(ALREADY_POSTED);
                return true;
            case 'posted':
                setDetail((d) => (d ? { ...d, comments: [...d.comments, answer.comment] } : d));
                return true;
            case 'sent':
                // The change went out, but the stored issue does not show it yet.
                getIssue(issueId).then(showDetail, () => {});
                return true;
            case 'waitingForSignIn':
                onGitHubSignInNeeded();
                void loadWrites();
                return false;
            case 'queued':
                void loadWrites();
                return false;
        }
    };

    const comment = async () => {
        if (!reply.trim()) {
            setReplyError('Write a comment first.');
            return;
        }
        setPending('comment');
        startAction();
        try {
            // A comment that waits keeps its draft until it reaches GitHub. Sending it again posts it once.
            if (answered(await postComment(issueId, reply))) clearReply();
        } catch (err) {
            failed(err, 'Could not post the comment.');
        } finally {
            setPending(null);
        }
    };

    const insertSavedReply = (body: string) => {
        const next = reply.trim() === '' ? body : `${reply}\n\n${body}`;
        setReply(next);
        replyText.current = next;
        writeDraft(issueId, next);
        setReplyError(undefined);
        // The text area keeps its own ref inside app-kit, so find it by its marker.
        replyRef.current?.querySelector<HTMLTextAreaElement>('[data-reply-box]')?.focus();
    };

    const toggleState = async () => {
        if (!detail) return;
        setPending('state');
        startAction();
        try {
            if (answered(await setIssueState(issueId, detail.state === 'Open' ? 'Closed' : 'Open'))) onChanged?.();
        } catch (err) {
            failed(err, 'Could not change the issue.');
        } finally {
            setPending(null);
        }
    };

    /** Sends a failed change again, as the control that made it would. */
    const retry = async (write: PanelWrite) => {
        if (!detail) return;
        startAction();
        try {
            let answer: IssueAction;
            if (write.kind === 'Comment') answer = await postComment(issueId, write.value ?? '');
            else if (write.kind === 'Close' || write.kind === 'Reopen') answer = await setIssueState(issueId, write.kind === 'Close' ? 'Closed' : 'Open');
            else {
                const name = write.value ?? '';
                answer = await changeIssueLabels(issueId, write.kind === 'AddLabel' ? [name] : [], write.kind === 'RemoveLabel' ? [name] : []);
            }
            if (answered(answer)) void loadWrites();
        } catch (err) {
            failed(err, 'Could not send the change again.');
        }
    };

    /** A comment that may have posted is not sent again for a while, so its text goes back in the reply box to check and edit. */
    const putBack = (write: PanelWrite) => {
        const text = write.value ?? '';
        setReply(text);
        replyText.current = text;
        writeDraft(issueId, text);
        replyRef.current?.querySelector<HTMLTextAreaElement>('[data-reply-box]')?.focus();
    };

    /** Sends only the labels the owner turned on or off, against the labels as they will be. */
    const saveLabels = async (labels: string[]) => {
        const shown = labelsToBe(detail?.labels ?? [], writes).map((l) => l.name);
        const add = labels.filter((l) => !shown.some((s) => sameLabel(s, l)));
        const remove = shown.filter((s) => !labels.some((l) => sameLabel(l, s)));
        if (add.length === 0 && remove.length === 0) return true;
        startAction();
        try {
            if (answered(await changeIssueLabels(issueId, add, remove))) onChanged?.();
            return true;
        } catch (err) {
            failed(err, 'Could not save the labels.');
            return false;
        }
    };

    const label = detail ? `Issue ${detail.repoName} #${detail.number}` : 'Issue';
    const githubBlocked = githubSignInNeeded || pending !== null;
    const blockedBy = githubSignInNeeded ? signInId : undefined;
    const planDisabled = columns === null;
    const planBlockedBy = columnsError ? columnsErrorId : undefined;

    return (
        <section
            ref={ref}
            aria-label={label}
            className="box-border flex min-w-0 flex-[1_1_420px] flex-col gap-5 self-stretch border-t border-gray-200 bg-white p-7 min-[1140px]:sticky min-[1140px]:top-0 min-[1140px]:h-dvh min-[1140px]:self-start min-[1140px]:overflow-y-auto min-[1140px]:border-t-0 min-[1140px]:border-l"
        >
            <div className="flex items-center justify-between gap-3">
                <div className="text-[13px] text-gray-600">{detail ? `${detail.repoName} #${detail.number}` : ''}</div>
                <div className="flex items-center gap-2">
                    {detail && (
                        <a href={detail.htmlUrl} target="_blank" rel="noopener noreferrer" className="text-[13px] text-blue-700 hover:text-blue-900">
                            Open on GitHub
                        </a>
                    )}
                    <button
                        type="button"
                        aria-label="Close panel"
                        onClick={onClose}
                        className="flex size-8 items-center justify-center rounded-lg border border-gray-200 bg-white hover:bg-gray-50"
                    >
                        <svg width="14" height="14" viewBox="0 0 14 14" fill="none" stroke="#374151" strokeWidth="1.8" strokeLinecap="round" aria-hidden="true">
                            <path d="M2 2l10 10M12 2L2 12" />
                        </svg>
                    </button>
                </div>
            </div>

            {loadError && <Alert variant="error">{loadError}</Alert>}
            {!detail && !loadError && <p className="text-sm text-gray-600">Loading...</p>}

            {detail && (
                <>
                    <h2 className="text-[22px] leading-[1.3] font-bold wrap-anywhere">{detail.title}</h2>
                    <div className="flex flex-wrap items-center gap-2 text-[13px] text-gray-600">
                        <span
                            className={`rounded-full px-2.5 py-0.5 font-semibold ${detail.state === 'Open' ? 'bg-green-100 text-green-800' : 'bg-purple-100 text-purple-800'}`}
                        >
                            {detail.state}
                        </span>
                        {detail.authorLogin} opened {ageAgo(detail.createdAt)}
                        {detail.authorIsBot && <span className={badgeClass}>bot</span>}
                    </div>

                    <div className="grid grid-cols-2 gap-3">
                        <label className="flex flex-col gap-1 text-[13px] text-gray-700">
                            Column
                            <select
                                className={selectClass}
                                value={column ?? inboxId ?? ''}
                                disabled={planDisabled}
                                aria-describedby={planBlockedBy}
                                onChange={(e) => queuePlan({ columnId: Number(e.target.value) })}
                            >
                                {columns?.map((c) => (
                                    <option key={c.id} value={c.id}>
                                        {c.name}
                                    </option>
                                ))}
                            </select>
                        </label>
                        <label className="flex flex-col gap-1 text-[13px] text-gray-700">
                            Priority
                            <select
                                className={selectClass}
                                value={priority}
                                disabled={planDisabled}
                                aria-describedby={planBlockedBy}
                                onChange={(e) => queuePlan({ priority: e.target.value as Priority })}
                            >
                                {PRIORITIES.map((p) => (
                                    <option key={p}>{p}</option>
                                ))}
                            </select>
                        </label>
                    </div>
                    {columnsError && (
                        <Alert variant="error">
                            <span id={columnsErrorId}>{columnsError}</span>
                        </Alert>
                    )}
                    {planError && <Alert variant="error">{planError}</Alert>}
                    {leaveFailed && note !== savedNote && (
                        <div className="flex flex-wrap items-center gap-x-3 gap-y-1.5 text-[13px] text-gray-700">
                            <button
                                type="button"
                                onClick={closeWithoutSaving}
                                className="rounded-lg border border-gray-300 bg-white px-3 py-1.5 text-gray-900 hover:bg-gray-50"
                            >
                                Close without saving
                            </button>
                            <span>The note is kept in this tab and comes back when you open the issue again.</span>
                        </div>
                    )}

                    <LabelEditor
                        repoId={detail.repositoryId}
                        current={labelsToBe(detail.labels, writes)}
                        disabled={githubBlocked}
                        describedBy={blockedBy}
                        onSave={saveLabels}
                    />

                    <LinkedPullRequests pullRequests={detail.linkedPullRequests} />

                    <div className="rounded-[10px] border border-gray-200 px-4 py-3.5 text-sm text-gray-800">
                        {detail.body ? (
                            <div className="space-y-3">
                                <Markdown externalLinks>{detail.body}</Markdown>
                            </div>
                        ) : (
                            <p className="text-gray-600">No description.</p>
                        )}
                    </div>

                    {detail.comments.length > 0 && (
                        <ol aria-label="Comments" className="flex flex-col gap-3">
                            {detail.comments.map((c) => (
                                <li key={c.id} className="rounded-[10px] border border-gray-200 px-4 py-3 text-sm text-gray-800">
                                    <div className="mb-2 flex flex-wrap items-center gap-2 text-xs text-gray-600">
                                        <span className="font-semibold text-gray-900">{c.authorLogin}</span>
                                        {c.authorIsBot && <span className={badgeClass}>bot</span>}
                                        <span>{ageAgo(c.createdAt)}</span>
                                    </div>
                                    <div className="space-y-3">
                                        <Markdown externalLinks>{c.body}</Markdown>
                                    </div>
                                </li>
                            ))}
                        </ol>
                    )}

                    <div ref={noteBoxRef} className="flex flex-col gap-1.5 rounded-lg border border-amber-300 bg-amber-50 p-3">
                        <TextArea
                            label="Private note"
                            rows={2}
                            maxLength={NOTE_MAX}
                            value={note}
                            disabled={planDisabled}
                            aria-describedby={planBlockedBy ? `${noteHelpId} ${planBlockedBy}` : noteHelpId}
                            onChange={(e) => showNote(e.target.value)}
                            onBlur={() => {
                                if (note !== savedNote) queuePlan({ note: note || null });
                            }}
                        />
                        <span id={noteHelpId} className="text-xs text-gray-600">
                            Only you see this. It never goes to GitHub.
                        </span>
                    </div>

                    <div ref={replyRef} className="flex flex-col gap-2 border-t border-gray-200 pt-4">
                        {githubSignInNeeded && (
                            <Alert variant="warning">
                                <span id={signInId}>Sign in again to act on GitHub</span>{' '}
                                <Link href={signInHref} className="font-semibold underline">
                                    Sign in
                                </Link>
                            </Alert>
                        )}
                        {actionError && <Alert variant="error">{actionError}</Alert>}
                        {notice && (
                            <Alert variant="info" role="status">
                                {notice}
                            </Alert>
                        )}
                        {writes.length > 0 && (
                            <ul aria-label="Recent changes to GitHub" className="flex flex-col gap-2">
                                {writes.map((w) => (
                                    <li
                                        key={w.id}
                                        className={`flex flex-wrap items-center gap-x-3 gap-y-1 rounded-lg border px-3 py-2 text-[13px] ${w.status === 'failed' ? 'border-red-200 bg-red-50 text-red-900' : 'border-gray-200 bg-gray-50 text-gray-700'}`}
                                    >
                                        <span className="font-semibold wrap-anywhere">{writeName(w)}</span>
                                        <span>
                                            {w.status === 'failed'
                                                ? codeText(w.code, 'It did not reach GitHub.')
                                                : w.status === 'waitingForSignIn'
                                                  ? WAITING_FOR_SIGN_IN
                                                  : WAITING}
                                        </span>
                                        {w.status === 'failed' && w.code === MAY_HAVE_POSTED && (
                                            <button type="button" onClick={() => putBack(w)} className="font-semibold underline">
                                                Put back in the reply box
                                            </button>
                                        )}
                                        {w.status === 'failed' && w.code !== MAY_HAVE_POSTED && (
                                            <button
                                                type="button"
                                                disabled={githubBlocked}
                                                aria-describedby={blockedBy}
                                                onClick={() => void retry(w)}
                                                className="font-semibold underline disabled:cursor-not-allowed disabled:text-gray-500"
                                            >
                                                Try again
                                            </button>
                                        )}
                                    </li>
                                ))}
                            </ul>
                        )}
                        <TextArea
                            label="Reply on GitHub"
                            rows={4}
                            placeholder="Write a comment"
                            value={reply}
                            error={replyError}
                            data-reply-box=""
                            onChange={(e) => {
                                setReply(e.target.value);
                                replyText.current = e.target.value;
                                writeDraft(issueId, e.target.value);
                                setReplyError(undefined);
                            }}
                        />
                        <div className="flex flex-wrap items-center gap-2">
                            <SavedReplyPicker disabled={pending === 'comment'} onPick={insertSavedReply} />
                            <button
                                type="button"
                                disabled={githubBlocked}
                                aria-describedby={blockedBy}
                                onClick={() => void toggleState()}
                                className="ml-auto rounded-lg border border-gray-300 bg-white px-3.5 py-2 text-sm text-gray-700 hover:bg-gray-50 disabled:cursor-not-allowed disabled:text-gray-500"
                            >
                                {pending === 'state'
                                    ? detail.state === 'Open'
                                        ? 'Closing...'
                                        : 'Reopening...'
                                    : detail.state === 'Open'
                                      ? 'Close issue'
                                      : 'Reopen issue'}
                            </button>
                            <button
                                type="button"
                                disabled={githubBlocked}
                                aria-describedby={blockedBy}
                                onClick={() => void comment()}
                                className="rounded-lg bg-blue-700 px-4 py-2 text-sm font-semibold text-white hover:bg-blue-900 disabled:cursor-not-allowed disabled:bg-gray-300 disabled:text-gray-600"
                            >
                                {pending === 'comment' ? 'Posting...' : 'Comment'}
                            </button>
                        </div>
                    </div>
                </>
            )}
        </section>
    );
}
