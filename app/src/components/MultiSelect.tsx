'use client';

import { useEffect, useId, useRef, useState } from 'react';

export interface MultiSelectOption<V extends string | number> {
    value: V;
    label: string;
}

export interface MultiSelectProps<V extends string | number> {
    /** The plural name of what is picked, such as "Repos". */
    label: string;
    options: MultiSelectOption<V>[];
    /** True while the options load. */
    loading?: boolean;
    selected: V[];
    onChange: (values: V[]) => void;
    /** The button text with nothing selected, such as "All repos". */
    noneText: string;
    /** Keeps the label for screen readers only, for a row whose own text already says what is picked. */
    hideLabel?: boolean;
    disabled?: boolean;
    /** The id of text that says more, such as why the field is disabled. */
    describedBy?: string;
}

/** A button that opens a searchable list with checkboxes. */
export function MultiSelect<V extends string | number>({
    label,
    options,
    loading = false,
    selected: selectedProp,
    onChange,
    noneText,
    hideLabel = false,
    disabled = false,
    describedBy,
}: MultiSelectProps<V>) {
    // The choice shows at once. The URL behind it updates in a later transition, and a box that waits for it flips back first.
    const propKey = selectedProp.join(',');
    const [choice, setChoice] = useState({ key: propKey, values: selectedProp });
    const selected = choice.key === propKey ? choice.values : selectedProp;
    const change = (values: V[]) => {
        setChoice({ key: propKey, values });
        onChange(values);
    };
    const [open, setOpen] = useState(false);
    const [query, setQuery] = useState('');
    const labelId = useId();
    const buttonId = useId();
    const popoverId = useId();
    const rootRef = useRef<HTMLDivElement>(null);
    const buttonRef = useRef<HTMLButtonElement>(null);

    const plural = label.toLowerCase();
    const singular = plural.replace(/s$/, '');
    const chosen = options.filter((o) => selected.includes(o.value));
    const shown = chosen.slice(0, 2).map((o) => o.label);
    // Values from the URL that match no listed option still count, so a filter never reads as none.
    const more = shown.length > 0 ? selected.length - shown.length : 0;
    const summary = loading
        ? 'Loading'
        : shown.length > 0
          ? shown.join(', ')
          : selected.length > 0
            ? `${selected.length} ${selected.length === 1 ? singular : plural}`
            : noneText;
    const needle = query.trim().toLowerCase();
    const visible = needle ? options.filter((o) => o.label.toLowerCase().includes(needle)) : options;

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

    const toggle = (value: V) => change(selected.includes(value) ? selected.filter((s) => s !== value) : [...selected, value]);
    const selectAll = () => change([...selected, ...visible.map((o) => o.value).filter((v) => !selected.includes(v))]);

    return (
        <div
            ref={rootRef}
            className="flex items-center gap-2 text-sm text-gray-700"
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
            <span id={labelId} className={hideLabel ? 'sr-only' : undefined}>
                {label}
            </span>
            <div className="relative">
                <button
                    ref={buttonRef}
                    id={buttonId}
                    type="button"
                    aria-labelledby={`${labelId} ${buttonId}`}
                    aria-describedby={describedBy}
                    disabled={disabled}
                    aria-expanded={open}
                    aria-controls={open ? popoverId : undefined}
                    onClick={() => (open ? close() : setOpen(true))}
                    className={`flex items-center gap-2 rounded-lg border bg-white px-2.5 py-[7px] text-sm text-gray-900 disabled:cursor-not-allowed disabled:bg-gray-100 disabled:text-gray-500 ${open ? 'border-blue-700' : 'border-gray-300'}`}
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
                        aria-label={label}
                        className="absolute top-11 left-0 z-10 flex w-[260px] max-w-[calc(100vw-32px)] flex-col gap-0.5 rounded-[10px] border border-gray-200 bg-white p-2 shadow-[0_12px_28px_rgba(17,24,39,.14)]"
                    >
                        <input
                            type="search"
                            aria-label={`Find ${singular}`}
                            placeholder={`Find ${singular}`}
                            autoFocus
                            value={query}
                            onChange={(e) => setQuery(e.target.value)}
                            className="mb-1 rounded-md border border-gray-300 px-2.5 py-[7px] text-[13px]"
                        />
                        <div className="flex max-h-72 flex-col gap-0.5 overflow-y-auto">
                            {visible.map((o) => {
                                const checked = selected.includes(o.value);
                                return (
                                    <label
                                        key={o.value}
                                        className={`flex cursor-pointer items-center gap-2 rounded-md px-2 py-[7px] text-[13px] ${checked ? 'bg-gray-50' : ''}`}
                                    >
                                        <input type="checkbox" checked={checked} onChange={() => toggle(o.value)} className="size-4" />
                                        {o.label}
                                    </label>
                                );
                            })}
                            {visible.length === 0 && <p className="px-2 py-[7px] text-[13px] text-gray-600">No {singular} matches.</p>}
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
        </div>
    );
}
