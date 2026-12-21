'use client';

import { useEffect, useId, useRef, useState } from 'react';

export interface RepoOption {
    id: number;
    name: string;
}

export interface RepoMultiSelectProps {
    repos: RepoOption[];
    /** True while the repo list loads. */
    loading?: boolean;
    selected: number[];
    onChange: (ids: number[]) => void;
}

/** A button that opens a searchable list of repos with checkboxes. Nothing selected means all repos. */
export function RepoMultiSelect({ repos, loading = false, selected: selectedProp, onChange }: RepoMultiSelectProps) {
    // The choice shows at once. The URL behind it updates in a later transition, and a box that waits for it flips back first.
    const propKey = selectedProp.join(',');
    const [choice, setChoice] = useState({ key: propKey, ids: selectedProp });
    const selected = choice.key === propKey ? choice.ids : selectedProp;
    const change = (ids: number[]) => {
        setChoice({ key: propKey, ids });
        onChange(ids);
    };
    const [open, setOpen] = useState(false);
    const [query, setQuery] = useState('');
    const labelId = useId();
    const buttonId = useId();
    const popoverId = useId();
    const rootRef = useRef<HTMLDivElement>(null);
    const buttonRef = useRef<HTMLButtonElement>(null);

    const chosen = repos.filter((r) => selected.includes(r.id));
    const shown = chosen.slice(0, 2).map((r) => r.name);
    // IDs from the URL that match no listed repo still count, so a filter never reads as all repos.
    const more = shown.length > 0 ? selected.length - shown.length : 0;
    const summary = loading
        ? 'Loading'
        : shown.length > 0
          ? shown.join(', ')
          : selected.length > 0
            ? `${selected.length} ${selected.length === 1 ? 'repo' : 'repos'}`
            : 'All repos';
    const needle = query.trim().toLowerCase();
    const visible = needle ? repos.filter((r) => r.name.toLowerCase().includes(needle)) : repos;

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

    const toggle = (id: number) => change(selected.includes(id) ? selected.filter((s) => s !== id) : [...selected, id]);
    const selectAll = () => change([...selected, ...visible.map((r) => r.id).filter((id) => !selected.includes(id))]);

    return (
        <div
            ref={rootRef}
            className="relative flex items-center gap-2 text-sm text-gray-700"
            onBlur={(e) => {
                // Focus moving outside closes it. A click on a non-focusable spot inside gives no target and keeps it open.
                const to = e.relatedTarget as Node | null;
                if (open && to && !rootRef.current?.contains(to)) close();
            }}
            onKeyDown={(e) => {
                if (e.key === 'Escape' && open) {
                    // The popover takes this Escape, so the issue panel stays open.
                    e.stopPropagation();
                    close();
                    buttonRef.current?.focus();
                }
            }}
        >
            <span id={labelId}>Repos</span>
            <button
                ref={buttonRef}
                id={buttonId}
                type="button"
                aria-labelledby={`${labelId} ${buttonId}`}
                aria-expanded={open}
                aria-controls={open ? popoverId : undefined}
                onClick={() => (open ? close() : setOpen(true))}
                className={`flex items-center gap-2 rounded-lg border bg-white px-2.5 py-[7px] text-sm text-gray-900 ${open ? 'border-blue-700' : 'border-gray-300'}`}
            >
                {summary}
                {!loading && more > 0 && (
                    <>
                        {' '}
                        <span className="rounded-full bg-blue-50 px-2 text-xs font-semibold text-blue-700">+{more}</span>
                    </>
                )}
                <svg width="12" height="12" viewBox="0 0 12 12" fill="none" stroke="#374151" strokeWidth="1.6" strokeLinecap="round" aria-hidden="true">
                    <path d="M3 4.5l3 3 3-3" />
                </svg>
            </button>
            {open && (
                <div
                    id={popoverId}
                    role="group"
                    aria-label="Repos"
                    className="absolute top-11 left-12 z-10 flex w-[260px] max-w-[calc(100vw-32px)] flex-col gap-0.5 rounded-[10px] border border-gray-200 bg-white p-2 shadow-[0_12px_28px_rgba(17,24,39,.14)]"
                >
                    <input
                        type="search"
                        aria-label="Find repo"
                        placeholder="Find repo"
                        autoFocus
                        value={query}
                        onChange={(e) => setQuery(e.target.value)}
                        className="mb-1 rounded-md border border-gray-300 px-2.5 py-[7px] text-[13px]"
                    />
                    <div className="flex max-h-72 flex-col gap-0.5 overflow-y-auto">
                        {visible.map((r) => {
                            const checked = selected.includes(r.id);
                            return (
                                <label
                                    key={r.id}
                                    className={`flex cursor-pointer items-center gap-2 rounded-md px-2 py-[7px] text-[13px] ${checked ? 'bg-gray-50' : ''}`}
                                >
                                    <input type="checkbox" checked={checked} onChange={() => toggle(r.id)} className="size-4" />
                                    {r.name}
                                </label>
                            );
                        })}
                        {visible.length === 0 && <p className="px-2 py-[7px] text-[13px] text-gray-600">No repo matches.</p>}
                    </div>
                    <div className="mt-1 flex justify-between border-t border-gray-200 px-1 pt-2 pb-0.5 text-[13px]">
                        <button type="button" onClick={selectAll} className="text-blue-700 hover:text-blue-900">
                            Select all
                        </button>
                        <button type="button" onClick={() => change([])} className="text-blue-700 hover:text-blue-900">
                            Clear
                        </button>
                    </div>
                </div>
            )}
        </div>
    );
}
