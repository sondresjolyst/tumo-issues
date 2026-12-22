'use client';

import { useEffect, useId, useRef, useState } from 'react';
import { MultiSelect, type MultiSelectOption } from '@/components/MultiSelect';
import { useEscapeClose } from '@/lib/useEscapeClose';
import type { AuthorKind } from '@/services/types';
import { addButtonClass, removeButtonClass, selectClass } from './classes';

export type ConditionKind = 'author' | 'repo' | 'label' | 'text';

export const CONDITION_KINDS: readonly ConditionKind[] = ['author', 'repo', 'label', 'text'];
const MAX_TEXT = 200;

const kindName: Record<ConditionKind, string> = { author: 'Author', repo: 'Repo', label: 'Label', text: 'Text' };
const kindVerb: Record<ConditionKind, string> = { author: 'is', repo: 'is one of', label: 'is one of', text: 'contains' };

export const AUTHOR_OPTIONS: readonly [AuthorKind, string][] = [
    ['Owner', 'The owner'],
    ['Person', 'Another person'],
    ['Bot', 'A bot'],
];

/** The condition rows being edited, in the order they were added. Values of kinds not shown are left out on save. */
export interface ConditionDraft {
    shown: ConditionKind[];
    author: AuthorKind;
    repositoryIds: number[];
    labels: string[];
    text: string;
}

interface ConditionRowsProps {
    draft: ConditionDraft;
    onChange: (draft: ConditionDraft) => void;
    repos: MultiSelectOption<number>[];
    labels: string[];
    /** The id of the reason every control is disabled, or undefined while the rule can be changed. */
    lockedBy: string | undefined;
}

/** The "If all of these match" rows of a rule, one per condition kind. */
export function ConditionRows({ draft, onChange, repos, labels, lockedBy }: ConditionRowsProps) {
    const [menuOpen, setMenuOpen] = useState(false);
    const menuRef = useRef<HTMLDivElement>(null);
    const fullId = useId();
    const menuId = useId();
    const locked = lockedBy !== undefined;
    const unused = CONDITION_KINDS.filter((k) => !draft.shown.includes(k));
    const full = unused.length === 0;
    const labelOptions = labels.map((l) => ({ value: l, label: l }));

    useEscapeClose(menuOpen, () => setMenuOpen(false));
    useEffect(() => {
        if (!menuOpen) return;
        const onPointer = (e: PointerEvent) => {
            if (!menuRef.current?.contains(e.target as Node)) setMenuOpen(false);
        };
        document.addEventListener('pointerdown', onPointer);
        return () => document.removeEventListener('pointerdown', onPointer);
    }, [menuOpen]);

    const replace = (from: ConditionKind, to: ConditionKind) => onChange({ ...draft, shown: draft.shown.map((k) => (k === from ? to : k)) });
    const remove = (kind: ConditionKind) => onChange({ ...draft, shown: draft.shown.filter((k) => k !== kind) });
    const add = (kind: ConditionKind) => {
        onChange({ ...draft, shown: [...draft.shown, kind] });
        setMenuOpen(false);
    };

    const value = (kind: ConditionKind) => {
        switch (kind) {
            case 'author':
                return (
                    <select
                        aria-label="Author kind"
                        value={draft.author}
                        disabled={locked}
                        aria-describedby={lockedBy}
                        onChange={(e) => onChange({ ...draft, author: e.target.value as AuthorKind })}
                        className={selectClass}
                    >
                        {AUTHOR_OPTIONS.map(([v, text]) => (
                            <option key={v} value={v}>
                                {text}
                            </option>
                        ))}
                    </select>
                );
            case 'repo':
                return (
                    <MultiSelect
                        label="Repos"
                        hideLabel
                        disabled={locked}
                        describedBy={lockedBy}
                        options={repos}
                        selected={draft.repositoryIds}
                        onChange={(ids) => onChange({ ...draft, repositoryIds: ids })}
                        noneText="Pick repos"
                    />
                );
            case 'label':
                return (
                    <MultiSelect
                        label="Labels"
                        hideLabel
                        disabled={locked}
                        describedBy={lockedBy}
                        options={labelOptions}
                        selected={draft.labels}
                        onChange={(names) => onChange({ ...draft, labels: names })}
                        noneText="Pick labels"
                    />
                );
            case 'text':
                return (
                    <input
                        type="text"
                        aria-label="Text"
                        maxLength={MAX_TEXT}
                        value={draft.text}
                        disabled={locked}
                        aria-describedby={lockedBy}
                        onChange={(e) => onChange({ ...draft, text: e.target.value })}
                        className={`${selectClass} min-w-0 flex-[1_1_160px]`}
                    />
                );
        }
    };

    return (
        <div className="flex flex-col gap-2">
            {draft.shown.length > 0 && (
                <ul aria-label="Conditions" className="flex flex-col gap-2">
                    {draft.shown.map((kind) => (
                        <li key={kind} aria-label={kindName[kind]} className="flex flex-wrap items-center gap-2 text-sm">
                            <select
                                aria-label="Condition"
                                value={kind}
                                disabled={locked}
                                aria-describedby={lockedBy}
                                onChange={(e) => replace(kind, e.target.value as ConditionKind)}
                                className={selectClass}
                            >
                                {[kind, ...unused].map((k) => (
                                    <option key={k} value={k}>
                                        {kindName[k]}
                                    </option>
                                ))}
                            </select>
                            <span className="text-gray-600">{kindVerb[kind]}</span>
                            {value(kind)}
                            <button type="button" disabled={locked} aria-describedby={lockedBy} onClick={() => remove(kind)} className={removeButtonClass}>
                                Remove
                            </button>
                        </li>
                    ))}
                </ul>
            )}
            <div ref={menuRef} className="relative flex flex-wrap items-center gap-2">
                <button
                    type="button"
                    disabled={locked || full}
                    aria-describedby={lockedBy ?? (full ? fullId : undefined)}
                    aria-expanded={menuOpen}
                    aria-controls={menuOpen ? menuId : undefined}
                    onClick={() => setMenuOpen((o) => !o)}
                    className={addButtonClass}
                >
                    Add condition
                </button>
                {full && !locked && (
                    <span id={fullId} className="text-xs text-gray-600">
                        Every condition is in use
                    </span>
                )}
                {menuOpen && (
                    <div
                        id={menuId}
                        role="group"
                        aria-label="Add condition"
                        className="absolute top-10 left-0 z-10 flex w-44 flex-col gap-0.5 rounded-[10px] border border-gray-200 bg-white p-1.5 shadow-[0_12px_28px_rgba(17,24,39,.14)]"
                    >
                        {unused.map((k) => (
                            <button key={k} type="button" onClick={() => add(k)} className="rounded-md px-2 py-[7px] text-left text-[13px] hover:bg-gray-50">
                                {kindName[k]}
                            </button>
                        ))}
                    </div>
                )}
            </div>
        </div>
    );
}
