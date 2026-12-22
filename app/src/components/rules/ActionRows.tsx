'use client';

import { useId } from 'react';
import type { BoardColumn, RuleActionKind, SavedReply } from '@/services/types';
import { addButtonClass, removeButtonClass, selectClass } from './classes';

export const MAX_ACTIONS = 5;
const MAX_LABEL = 50;

export const ACTION_NAMES: Record<RuleActionKind, string> = {
    AddLabel: 'Add label',
    RemoveLabel: 'Remove label',
    MoveToColumn: 'Move to column',
    Close: 'Close',
    PostSavedReply: 'Post saved reply',
    MarkTriaged: 'Mark triaged',
};

/** One action row being edited. Fields the kind does not use are ignored on save. */
export interface ActionDraft {
    kind: RuleActionKind;
    label: string;
    columnId: number | null;
    savedReplyId: number | null;
}

export const newAction = (): ActionDraft => ({ kind: 'AddLabel', label: '', columnId: null, savedReplyId: null });

interface ActionRowsProps {
    actions: ActionDraft[];
    onChange: (actions: ActionDraft[]) => void;
    labels: string[];
    columns: BoardColumn[];
    replies: SavedReply[];
    /** The id of the reason every control is disabled, or undefined while the rule can be changed. */
    lockedBy: string | undefined;
}

/** The "Then" rows of a rule, each an action and the value it needs. */
export function ActionRows({ actions, onChange, labels, columns, replies, lockedBy }: ActionRowsProps) {
    const fullId = useId();
    const labelListId = useId();
    const locked = lockedBy !== undefined;
    const full = actions.length >= MAX_ACTIONS;

    const update = (index: number, change: Partial<ActionDraft>) => onChange(actions.map((a, i) => (i === index ? { ...a, ...change } : a)));

    const value = (action: ActionDraft, index: number) => {
        switch (action.kind) {
            case 'AddLabel':
            case 'RemoveLabel':
                return (
                    <input
                        type="text"
                        aria-label="Label"
                        list={labelListId}
                        maxLength={MAX_LABEL}
                        value={action.label}
                        disabled={locked}
                        aria-describedby={lockedBy}
                        onChange={(e) => update(index, { label: e.target.value })}
                        className={`${selectClass} min-w-0 flex-[1_1_140px]`}
                    />
                );
            case 'MoveToColumn':
                return (
                    <select
                        aria-label="Column"
                        value={action.columnId ?? ''}
                        disabled={locked}
                        aria-describedby={lockedBy}
                        onChange={(e) => update(index, { columnId: e.target.value ? Number(e.target.value) : null })}
                        className={selectClass}
                    >
                        <option value="">Pick a column</option>
                        {columns.map((c) => (
                            <option key={c.id} value={c.id}>
                                {c.name}
                            </option>
                        ))}
                    </select>
                );
            case 'PostSavedReply':
                return (
                    <select
                        aria-label="Saved reply"
                        value={action.savedReplyId ?? ''}
                        disabled={locked}
                        aria-describedby={lockedBy}
                        onChange={(e) => update(index, { savedReplyId: e.target.value ? Number(e.target.value) : null })}
                        className={`${selectClass} max-w-full min-w-0`}
                    >
                        <option value="">Pick a saved reply</option>
                        {replies.map((r) => (
                            <option key={r.id} value={r.id}>
                                {r.title}
                            </option>
                        ))}
                    </select>
                );
            default:
                return null;
        }
    };

    return (
        <div className="flex flex-col gap-2">
            <datalist id={labelListId}>
                {labels.map((l) => (
                    <option key={l} value={l} />
                ))}
            </datalist>
            {actions.length > 0 && (
                <ul aria-label="Actions" className="flex flex-col gap-2">
                    {actions.map((action, i) => (
                        <li key={i} aria-label={`Action ${i + 1}`} className="flex flex-wrap items-center gap-2 text-sm">
                            <select
                                aria-label="Action"
                                value={action.kind}
                                disabled={locked}
                                aria-describedby={lockedBy}
                                onChange={(e) => update(i, { kind: e.target.value as RuleActionKind })}
                                className={selectClass}
                            >
                                {Object.entries(ACTION_NAMES).map(([kind, name]) => (
                                    <option key={kind} value={kind}>
                                        {name}
                                    </option>
                                ))}
                            </select>
                            {value(action, i)}
                            <button
                                type="button"
                                disabled={locked}
                                aria-describedby={lockedBy}
                                onClick={() => onChange(actions.filter((_, j) => j !== i))}
                                className={removeButtonClass}
                            >
                                Remove
                            </button>
                        </li>
                    ))}
                </ul>
            )}
            <div className="flex flex-wrap items-center gap-2">
                <button
                    type="button"
                    disabled={locked || full}
                    aria-describedby={lockedBy ?? (full ? fullId : undefined)}
                    onClick={() => onChange([...actions, newAction()])}
                    className={addButtonClass}
                >
                    Add action
                </button>
                {full && !locked && (
                    <span id={fullId} className="text-xs text-gray-600">
                        Five actions is the most
                    </span>
                )}
            </div>
        </div>
    );
}
