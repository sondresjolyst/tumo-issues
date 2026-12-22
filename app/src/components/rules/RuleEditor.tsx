'use client';

import { useEffect, useId, useMemo, useState, type FormEvent } from 'react';
import { Alert, ConfirmDialog } from '@sjolystinnovation/app-kit/ui';
import type { MultiSelectOption } from '@/components/MultiSelect';
import { primaryButtonClass, smallButtonClass } from '@/components/settings/classes';
import { actionErrorText, errorCode } from '@/lib/actionErrors';
import { createRule, deleteRule, updateRule } from '@/services/rules';
import type { BoardColumn, Rule, RuleAction, RuleRequest, RuleTrigger, SavedReply } from '@/services/types';
import { ActionRows, newAction, type ActionDraft } from './ActionRows';
import { ConditionRows, type ConditionDraft, type ConditionKind } from './ConditionRows';
import { sectionHeadingClass, selectClass } from './classes';

const MAX_NAME = 80;
const MAX_LABEL = 50;

const TRIGGERS: readonly [RuleTrigger, string][] = [
    ['IssueOpened', 'An issue is opened'],
    ['CommentCreated', 'A comment is added'],
    ['LabelAdded', 'A label is added'],
    ['PullRequestMerged', 'A pull request is merged'],
];

const BUILT_IN_REASON = 'Built-in rules cannot be changed';
const NOT_SAVED_REASON = 'This rule is not saved yet';

export interface RuleOptions {
    repos: MultiSelectOption<number>[];
    labels: string[];
    columns: BoardColumn[];
    replies: SavedReply[];
}

interface Draft {
    name: string;
    trigger: RuleTrigger;
    triggerLabel: string;
    conditions: ConditionDraft;
    actions: ActionDraft[];
}

function toDraft(rule: Rule | null): Draft {
    if (!rule) {
        return {
            name: '',
            trigger: 'IssueOpened',
            triggerLabel: '',
            conditions: { shown: [], author: 'Person', repositoryIds: [], labels: [], text: '' },
            actions: [newAction()],
        };
    }
    const c = rule.conditions;
    const shown: ConditionKind[] = [];
    if (c.author) shown.push('author');
    if (c.repositoryIds.length > 0) shown.push('repo');
    if (c.labels.length > 0) shown.push('label');
    if (c.text) shown.push('text');
    return {
        name: rule.name,
        trigger: rule.trigger,
        triggerLabel: rule.triggerLabel ?? '',
        conditions: { shown, author: c.author ?? 'Person', repositoryIds: c.repositoryIds, labels: c.labels, text: c.text ?? '' },
        actions: rule.actions.map((a) => ({ kind: a.kind, label: a.label ?? '', columnId: a.columnId, savedReplyId: a.savedReplyId })),
    };
}

const toAction = (a: ActionDraft): RuleAction => ({
    kind: a.kind,
    label: a.kind === 'AddLabel' || a.kind === 'RemoveLabel' ? a.label.trim() : null,
    columnId: a.kind === 'MoveToColumn' ? a.columnId : null,
    savedReplyId: a.kind === 'PostSavedReply' ? a.savedReplyId : null,
});

function actionComplete(a: RuleAction): boolean {
    switch (a.kind) {
        case 'AddLabel':
        case 'RemoveLabel':
            return !!a.label;
        case 'MoveToColumn':
            return a.columnId !== null;
        case 'PostSavedReply':
            return a.savedReplyId !== null;
        default:
            return true;
    }
}

function toRequest(draft: Draft, enabled: boolean): RuleRequest {
    const has = (k: ConditionKind) => draft.conditions.shown.includes(k);
    const c = draft.conditions;
    return {
        name: draft.name.trim(),
        enabled,
        trigger: draft.trigger,
        triggerLabel: draft.trigger === 'LabelAdded' && draft.triggerLabel.trim() ? draft.triggerLabel.trim() : null,
        conditions: {
            repositoryIds: has('repo') ? c.repositoryIds : [],
            author: has('author') ? c.author : null,
            labels: has('label') ? c.labels : [],
            text: has('text') && c.text.trim() ? c.text.trim() : null,
        },
        actions: draft.actions.map(toAction),
    };
}

export interface RuleEditorProps {
    /** The rule to edit, or null for a new one. */
    rule: Rule | null;
    options: RuleOptions;
    onSaved: (rule: Rule) => void;
    onDeleted: (id: number) => void;
    onCancel: () => void;
    /** Called when the form starts or stops differing from the saved rule. */
    onDirtyChange?: (dirty: boolean) => void;
}

/** The name, trigger, conditions and actions of one rule. A built-in rule shows them all disabled. */
export function RuleEditor({ rule, options, onSaved, onDeleted, onCancel, onDirtyChange }: RuleEditorProps) {
    const [draft, setDraft] = useState(() => toDraft(rule));
    const [nameError, setNameError] = useState<string>();
    const [actionsError, setActionsError] = useState<string | null>(null);
    const [error, setError] = useState<string | null>(null);
    const [busy, setBusy] = useState(false);
    const [confirming, setConfirming] = useState(false);
    const [deleteError, setDeleteError] = useState<string | null>(null);
    const lockId = useId();
    const unsavedId = useId();
    const labelListId = useId();
    const whenId = useId();
    const nameId = useId();
    const nameErrorId = useId();
    const lockedBy = rule?.isBuiltIn ? lockId : undefined;
    const locked = lockedBy !== undefined;

    // Compared as requests, so a value the save would drop anyway does not count as a change.
    const savedRequest = useMemo(() => JSON.stringify(toRequest(toDraft(rule), true)), [rule]);
    const dirty = !locked && JSON.stringify(toRequest(draft, true)) !== savedRequest;
    useEffect(() => onDirtyChange?.(dirty), [dirty, onDirtyChange]);

    const change = (next: Partial<Draft>) => {
        setDraft((d) => ({ ...d, ...next }));
        setError(null);
    };

    const save = async (e: FormEvent) => {
        e.preventDefault();
        if (locked) return;
        const req = toRequest(draft, rule?.enabled ?? true);
        const missingName = req.name ? undefined : 'Give the rule a name.';
        const actionsProblem =
            req.actions.length === 0 ? 'Add an action.' : req.actions.every(actionComplete) ? null : 'Every action needs its value.';
        setNameError(missingName);
        setActionsError(actionsProblem);
        if (missingName || actionsProblem) return;

        setBusy(true);
        setError(null);
        try {
            onSaved(rule ? await updateRule(rule.id, req) : await createRule(req));
        } catch (err) {
            if (errorCode(err) === 'ruleNameTaken') setNameError('Another rule has that name.');
            else setError(actionErrorText(err, 'Could not save the rule.'));
        } finally {
            setBusy(false);
        }
    };

    const confirmDelete = async () => {
        if (!rule) return;
        setBusy(true);
        setDeleteError(null);
        try {
            await deleteRule(rule.id);
            setConfirming(false);
            onDeleted(rule.id);
        } catch (err) {
            setDeleteError(actionErrorText(err, 'Could not delete the rule.'));
        } finally {
            setBusy(false);
        }
    };

    const deleteReason = locked ? lockId : rule ? undefined : unsavedId;

    return (
        <>
        <form aria-label={rule ? `Rule ${rule.name}` : 'New rule'} onSubmit={(e) => void save(e)} className="flex flex-col gap-5">
            {locked && (
                <p id={lockId} className="rounded-lg bg-gray-50 px-3 py-2 text-[13px] text-gray-700">
                    {BUILT_IN_REASON}
                </p>
            )}
            <div className="flex flex-col gap-1.5">
                <label htmlFor={nameId} className="text-[13px] font-medium text-gray-700">
                    Name
                </label>
                <input
                    id={nameId}
                    type="text"
                    maxLength={MAX_NAME}
                    value={draft.name}
                    disabled={locked}
                    aria-invalid={nameError ? true : undefined}
                    aria-describedby={lockedBy ?? (nameError ? nameErrorId : undefined)}
                    onChange={(e) => {
                        change({ name: e.target.value });
                        setNameError(undefined);
                    }}
                    className={`w-full rounded-lg border bg-white px-3 py-2 text-[15px] text-gray-900 disabled:cursor-not-allowed disabled:bg-gray-100 disabled:text-gray-500 ${nameError ? 'border-red-600' : 'border-gray-300'}`}
                />
                {nameError && (
                    <p id={nameErrorId} className="text-xs text-red-700">
                        {nameError}
                    </p>
                )}
            </div>

            <div role="group" aria-labelledby={whenId} className="flex flex-col gap-2">
                <h2 id={whenId} className={sectionHeadingClass}>
                    When
                </h2>
                <div className="flex flex-wrap items-center gap-2 text-sm">
                    <select
                        aria-label="Trigger"
                        value={draft.trigger}
                        disabled={locked}
                        aria-describedby={lockedBy}
                        onChange={(e) => change({ trigger: e.target.value as RuleTrigger })}
                        className={selectClass}
                    >
                        {TRIGGERS.map(([value, text]) => (
                            <option key={value} value={value}>
                                {text}
                            </option>
                        ))}
                    </select>
                    {draft.trigger === 'LabelAdded' && (
                        <>
                            <datalist id={labelListId}>
                                {options.labels.map((l) => (
                                    <option key={l} value={l} />
                                ))}
                            </datalist>
                            <input
                                type="text"
                                aria-label="Label"
                                placeholder="Any label"
                                list={labelListId}
                                maxLength={MAX_LABEL}
                                value={draft.triggerLabel}
                                disabled={locked}
                                aria-describedby={lockedBy}
                                onChange={(e) => change({ triggerLabel: e.target.value })}
                                className={`${selectClass} min-w-0 flex-[1_1_140px]`}
                            />
                        </>
                    )}
                </div>
            </div>

            <div className="flex flex-col gap-2">
                <h2 className={sectionHeadingClass}>If all of these match</h2>
                <ConditionRows
                    draft={draft.conditions}
                    onChange={(conditions) => change({ conditions })}
                    repos={options.repos}
                    labels={options.labels}
                    lockedBy={lockedBy}
                />
            </div>

            <div className="flex flex-col gap-2">
                <h2 className={sectionHeadingClass}>Then</h2>
                {locked && draft.actions.length === 0 && <p className="text-sm text-gray-700">Comment on the issue and close it</p>}
                <ActionRows
                    actions={draft.actions}
                    onChange={(actions) => {
                        change({ actions });
                        setActionsError(null);
                    }}
                    labels={options.labels}
                    columns={options.columns}
                    replies={options.replies}
                    lockedBy={lockedBy}
                />
                {actionsError && <p className="text-xs text-red-700">{actionsError}</p>}
            </div>

            {error && <Alert variant="error">{error}</Alert>}
            <div className="flex flex-wrap items-center justify-end gap-2 border-t border-gray-200 pt-4">
                <div className="mr-auto flex flex-wrap items-center gap-2">
                    <button
                        type="button"
                        disabled={busy || deleteReason !== undefined}
                        aria-describedby={deleteReason}
                        onClick={() => setConfirming(true)}
                        className={`${smallButtonClass} text-red-700`}
                    >
                        Delete rule
                    </button>
                    {!rule && (
                        <span id={unsavedId} className="text-xs text-gray-600">
                            {NOT_SAVED_REASON}
                        </span>
                    )}
                </div>
                <button type="button" disabled={busy || locked} aria-describedby={lockedBy} onClick={onCancel} className={smallButtonClass}>
                    Cancel
                </button>
                <button type="submit" disabled={busy || locked} aria-describedby={lockedBy} className={primaryButtonClass}>
                    Save
                </button>
            </div>
        </form>
            {confirming && rule && (
                <ConfirmDialog
                    title={`Delete ${rule.name}?`}
                    message="Its run history goes with it. Actions already waiting still run."
                    confirmLabel="Delete rule"
                    busy={busy}
                    onConfirm={() => void confirmDelete()}
                    onClose={() => {
                        setConfirming(false);
                        setDeleteError(null);
                    }}
                >
                    {deleteError && <Alert variant="error">{deleteError}</Alert>}
                </ConfirmDialog>
            )}
        </>
    );
}
