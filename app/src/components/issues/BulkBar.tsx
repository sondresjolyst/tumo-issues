'use client';

import { useEffect, useId, useRef, useState } from 'react';
import Link from 'next/link';
import type { BulkAction } from '@/services/issueList';
import type { BoardColumn } from '@/services/types';

export interface BulkBarProps {
    /** How many issues are selected. */
    selected: number;
    /** True while an action is being sent. */
    running: boolean;
    /** The progress of the page's GitHub run while it is unfinished, such as "Closing: 12 of 44". */
    progress: string | null;
    /** The labels that can be added: every label of the selected issues' repos. */
    addLabels: string[];
    addLabelsLoading: boolean;
    /** The labels that can be removed: the labels on the selected issues. */
    removeLabels: string[];
    columns: BoardColumn[];
    githubSignInNeeded: boolean;
    signInHref: string;
    onRun: (action: BulkAction) => void;
}

const buttonClass =
    'flex items-center gap-2 rounded-lg border border-gray-300 bg-white px-3.5 py-2 text-sm text-gray-900 hover:bg-gray-50 disabled:cursor-not-allowed disabled:border-gray-200 disabled:bg-gray-100 disabled:text-gray-500';

interface PickOption {
    key: string;
    label: string;
}

interface PickMenuProps {
    label: string;
    /** The noun for the search box and the empty text, such as "label". */
    noun: string;
    options: PickOption[];
    loading?: boolean;
    disabled: boolean;
    describedBy: string | undefined;
    onPick: (key: string) => void;
}

/** A button that opens a searchable list, where one click picks an option. */
function PickMenu({ label, noun, options, loading = false, disabled, describedBy, onPick }: PickMenuProps) {
    const [open, setOpen] = useState(false);
    const [query, setQuery] = useState('');
    const rootRef = useRef<HTMLDivElement>(null);
    const buttonRef = useRef<HTMLButtonElement>(null);
    const popoverId = useId();

    const close = () => {
        setOpen(false);
        setQuery('');
    };

    useEffect(() => {
        if (!open) return;
        const onPointer = (e: PointerEvent) => {
            if (!rootRef.current?.contains(e.target as Node)) {
                setOpen(false);
                setQuery('');
            }
        };
        document.addEventListener('pointerdown', onPointer);
        return () => document.removeEventListener('pointerdown', onPointer);
    }, [open]);

    const needle = query.trim().toLowerCase();
    const visible = needle ? options.filter((o) => o.label.toLowerCase().includes(needle)) : options;
    const isOpen = open && !disabled;

    return (
        <div
            ref={rootRef}
            className="relative"
            onBlur={(e) => {
                const to = e.relatedTarget as Node | null;
                if (open && to && !rootRef.current?.contains(to)) close();
            }}
            onKeyDown={(e) => {
                if (e.key === 'Escape' && open) {
                    // The menu takes this Escape, so the issue panel stays open.
                    e.stopPropagation();
                    close();
                    buttonRef.current?.focus();
                }
            }}
        >
            <button
                ref={buttonRef}
                type="button"
                disabled={disabled}
                aria-describedby={describedBy}
                aria-expanded={isOpen}
                aria-controls={isOpen ? popoverId : undefined}
                onClick={() => (open ? close() : setOpen(true))}
                className={buttonClass}
            >
                {label}
                <svg width="12" height="12" viewBox="0 0 12 12" fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" aria-hidden="true">
                    <path d="M3 4.5l3 3 3-3" />
                </svg>
            </button>
            {isOpen && (
                <div
                    id={popoverId}
                    role="group"
                    aria-label={label}
                    className="absolute top-11 left-0 z-10 flex w-[240px] max-w-[calc(100vw-32px)] flex-col gap-0.5 rounded-[10px] border border-gray-200 bg-white p-2 shadow-[0_12px_28px_rgba(17,24,39,.14)]"
                >
                    {options.length > 6 && (
                        <input
                            type="search"
                            aria-label={`Find ${noun}`}
                            placeholder={`Find ${noun}`}
                            autoFocus
                            value={query}
                            onChange={(e) => setQuery(e.target.value)}
                            className="mb-1 rounded-md border border-gray-300 px-2.5 py-[7px] text-[13px]"
                        />
                    )}
                    <div className="flex max-h-72 flex-col gap-0.5 overflow-y-auto">
                        {loading && <p className="px-2 py-[7px] text-[13px] text-gray-600">Loading...</p>}
                        {!loading &&
                            visible.map((o) => (
                                <button
                                    key={o.key}
                                    type="button"
                                    autoFocus={options.length <= 6 && o === visible[0]}
                                    onClick={() => {
                                        close();
                                        onPick(o.key);
                                    }}
                                    className="rounded-md px-2 py-[7px] text-left text-[13px] text-gray-900 hover:bg-gray-50 focus-visible:bg-gray-50"
                                >
                                    {o.label}
                                </button>
                            ))}
                        {!loading && visible.length === 0 && <p className="px-2 py-[7px] text-[13px] text-gray-600">No {noun} to pick.</p>}
                    </div>
                </div>
            )}
        </div>
    );
}

/** The actions for the selected issues. Actions that cannot run stay in place, disabled with the reason. */
export function BulkBar({
    selected,
    running,
    progress,
    addLabels,
    addLabelsLoading,
    removeLabels,
    columns,
    githubSignInNeeded,
    signInHref,
    onRun,
}: BulkBarProps) {
    const noneId = useId();
    const signInId = useId();
    const busyId = useId();
    const none = selected === 0;
    const localDisabled = none || running;
    // One GitHub run at a time from this page. Moves and triage never wait on GitHub.
    const githubDisabled = localDisabled || githubSignInNeeded || progress !== null;
    const localReason = none ? noneId : undefined;
    const githubReason = none ? noneId : githubSignInNeeded ? signInId : progress !== null ? busyId : undefined;
    const labelOptions = (names: string[]) => names.map((name) => ({ key: name, label: name }));
    // "Adding label customer: 12 of 44" splits before ": 12 of 44", the part that never shortens.
    const cut = progress?.lastIndexOf(': ') ?? -1;
    const progressWhat = progress !== null && cut >= 0 ? progress.slice(0, cut) : progress;
    const progressCount = progress !== null && cut >= 0 ? progress.slice(cut) : '';

    return (
        <div className="flex flex-col gap-2">
            {/* On its own single line, so a longer or shorter status never moves the buttons. A long label name shortens, the count stays whole. */}
            <p className="flex min-w-0 text-[13px] whitespace-pre text-gray-600" title={progress ?? undefined}>
                <span id={noneId} className="shrink-0">
                    {none ? 'Select issues to act on them' : `${selected} selected`}
                </span>
                {running && <span className="shrink-0"> · Working...</span>}
                {progress !== null && (
                    <>
                        <span className="shrink-0"> · </span>
                        <span className="min-w-0 truncate">{progressWhat}</span>
                        <span className="shrink-0">{progressCount}</span>
                    </>
                )}
                <span id={busyId} hidden>
                    A bulk action is running
                </span>
            </p>
            <div className="flex flex-wrap items-center gap-2">
                <PickMenu
                    label="Add label"
                    noun="label"
                    options={labelOptions(addLabels)}
                    loading={addLabelsLoading}
                    disabled={githubDisabled}
                    describedBy={githubReason}
                    onPick={(label) => onRun({ kind: 'addLabel', label })}
                />
                <PickMenu
                    label="Remove label"
                    noun="label"
                    options={labelOptions(removeLabels)}
                    disabled={githubDisabled}
                    describedBy={githubReason}
                    onPick={(label) => onRun({ kind: 'removeLabel', label })}
                />
                <button
                    type="button"
                    disabled={githubDisabled}
                    aria-describedby={githubReason}
                    onClick={() => onRun({ kind: 'close' })}
                    className={buttonClass}
                >
                    Close
                </button>
                <PickMenu
                    label="Move to"
                    noun="column"
                    options={columns.map((c) => ({ key: String(c.id), label: c.name }))}
                    disabled={localDisabled}
                    describedBy={localReason}
                    onPick={(id) => onRun({ kind: 'move', columnId: Number(id) })}
                />
                <button
                    type="button"
                    disabled={localDisabled}
                    aria-describedby={localReason}
                    onClick={() => onRun({ kind: 'triage' })}
                    className={buttonClass}
                >
                    Mark triaged
                </button>
            </div>
            {githubSignInNeeded && (
                <p className="text-[13px] text-amber-800">
                    <span id={signInId}>Sign in again to act on GitHub</span>{' '}
                    <Link href={signInHref} className="font-semibold underline">
                        Sign in
                    </Link>
                </p>
            )}
        </div>
    );
}
