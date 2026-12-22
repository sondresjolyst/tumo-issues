'use client';

import { useEffect, useId, useRef, useState, type FormEvent } from 'react';
import { Alert, ConfirmDialog } from '@sjolystinnovation/app-kit/ui';
import { actionErrorText, errorCode } from '@/lib/actionErrors';
import { createColumn, deleteColumn, getColumns, renameColumn, reorderColumns } from '@/services/board';
import { getRules, ruleInUse } from '@/services/rules';
import type { BoardColumn } from '@/services/types';
import { fieldClass, primaryButtonClass, smallButtonClass } from './classes';

const MAX_COLUMNS = 12;
const MAX_NAME = 40;

const messages: Record<string, string> = {
    columnNameTaken: 'Another column has that name.',
    columnLimit: 'Twelve columns is the most.',
    boardConflict: 'A card changed while the column was being deleted. Delete it again.',
    columnInRule: 'A rule moves cards to this column. Change the rule first.',
};

const failureText = (err: unknown, fallback: string) => {
    const code = errorCode(err);
    return code && Object.hasOwn(messages, code) ? messages[code] : actionErrorText(err, fallback);
};

const lockReason: Partial<Record<BoardColumn['role'], string>> = {
    Inbox: 'New issues land here',
    Done: 'Closed issues land here',
};

interface ColumnRowProps {
    column: BoardColumn;
    first: boolean;
    last: boolean;
    busy: boolean;
    onRename: (id: number, name: string) => Promise<string | null>;
    onMove: (id: number, by: -1 | 1) => void;
    onDelete: (column: BoardColumn) => void;
    /** The rule that moves cards to this column, which keeps it from being deleted. */
    usedBy: string | undefined;
}

function ColumnRow({ column, first, last, busy, onRename, onMove, onDelete, usedBy }: ColumnRowProps) {
    const [draft, setDraft] = useState(column.name);
    const [error, setError] = useState<string | null>(null);
    const errorId = useId();
    const reasonId = useId();
    const reason = lockReason[column.role] ?? (usedBy ? `Used by the rule ${usedBy}` : undefined);

    // A saved rename, from here or a reload, becomes the field's text.
    const [savedName, setSavedName] = useState(column.name);
    if (savedName !== column.name) {
        setSavedName(column.name);
        setDraft(column.name);
    }

    const save = async () => {
        const name = draft.trim();
        if (name === column.name) {
            setDraft(column.name);
            setError(null);
            return;
        }
        if (!name) {
            setError('A column needs a name.');
            return;
        }
        setError(await onRename(column.id, name));
    };

    return (
        <li aria-label={column.name} data-column-id={column.id} className="flex flex-wrap items-start gap-x-3 gap-y-2 border-b border-gray-100 px-4 py-3 last:border-b-0">
            <div className="flex min-w-0 flex-[1_1_200px] flex-col gap-1">
                <input
                    type="text"
                    aria-label={`Name of ${column.name}`}
                    aria-invalid={error ? true : undefined}
                    aria-describedby={error ? errorId : undefined}
                    maxLength={MAX_NAME}
                    value={draft}
                    onChange={(e) => {
                        setDraft(e.target.value);
                        setError(null);
                    }}
                    onKeyDown={(e) => {
                        if (e.key === 'Enter') e.currentTarget.blur();
                        if (e.key === 'Escape') {
                            setDraft(column.name);
                            setError(null);
                        }
                    }}
                    onBlur={() => void save()}
                    className={`${fieldClass} ${error ? 'border-red-600' : 'border-gray-300'}`}
                />
                {error && (
                    <p id={errorId} className="text-xs text-red-700">
                        {error}
                    </p>
                )}
                <span className="text-xs text-gray-600">
                    {column.cardCount} {column.cardCount === 1 ? 'card' : 'cards'}
                    {reason && (
                        <>
                            {' · '}
                            <span id={reasonId}>{reason}</span>
                        </>
                    )}
                </span>
            </div>
            <div className="flex flex-wrap items-center gap-2">
                <button type="button" data-move="up" disabled={busy || first} onClick={() => onMove(column.id, -1)} className={smallButtonClass}>
                    Move up
                </button>
                <button type="button" data-move="down" disabled={busy || last} onClick={() => onMove(column.id, 1)} className={smallButtonClass}>
                    Move down
                </button>
                <button
                    type="button"
                    disabled={busy || reason !== undefined}
                    aria-describedby={reason ? reasonId : undefined}
                    onClick={() => onDelete(column)}
                    className={`${smallButtonClass} text-red-700`}
                >
                    Delete
                </button>
            </div>
        </li>
    );
}

interface DeleteDialogProps {
    column: BoardColumn;
    others: BoardColumn[];
    defaultTarget: number;
    onDeleted: () => void;
    onClose: () => void;
    onInRule: (rule: string) => void;
}

function DeleteDialog({ column, others, defaultTarget, onDeleted, onClose, onInRule }: DeleteDialogProps) {
    const [target, setTarget] = useState(defaultTarget);
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState<string | null>(null);

    const confirm = async () => {
        setBusy(true);
        setError(null);
        try {
            await deleteColumn(column.id, target);
            onDeleted();
        } catch (err) {
            const rule = ruleInUse(err);
            if (errorCode(err) === 'columnInRule' && rule) {
                // The row says why from now on.
                onInRule(rule);
                onClose();
                return;
            }
            setError(failureText(err, 'Could not delete the column.'));
            setBusy(false);
        }
    };

    return (
        <ConfirmDialog
            title={`Delete the ${column.name} column`}
            message="Every card in it moves to the column you pick, including cards by bots you hid."
            confirmLabel="Delete column"
            busy={busy}
            onConfirm={() => void confirm()}
            onClose={onClose}
        >
            <label className="flex flex-col gap-1.5 text-sm text-gray-700">
                Move its cards to
                <select value={target} onChange={(e) => setTarget(Number(e.target.value))} className={`${fieldClass} border-gray-300`}>
                    {others.map((c) => (
                        <option key={c.id} value={c.id}>
                            {c.name}
                        </option>
                    ))}
                </select>
            </label>
            {error && <Alert variant="error">{error}</Alert>}
        </ConfirmDialog>
    );
}

/** The board's columns: rename, reorder, add and delete. */
export function ColumnSettings() {
    const [columns, setColumns] = useState<BoardColumn[] | null>(null);
    const [error, setError] = useState<string | null>(null);
    const [busy, setBusy] = useState(false);
    const [deleting, setDeleting] = useState<BoardColumn | null>(null);
    // Column id to the name of a rule that moves cards there.
    const [inRule, setInRule] = useState<ReadonlyMap<number, string>>(new Map());
    // The rows wait for the rules too, so a reason never appears under a row already on screen.
    const [rulesSettled, setRulesSettled] = useState(false);
    const [newName, setNewName] = useState('');
    const [addError, setAddError] = useState<string | null>(null);
    const listRef = useRef<HTMLUListElement>(null);
    const focusAfterMove = useRef<{ id: number; move: 'up' | 'down' } | null>(null);
    const addErrorId = useId();
    const limitId = useId();

    const reload = async () => {
        try {
            setColumns(await getColumns());
            setError(null);
        } catch (err) {
            setError(err instanceof Error ? err.message : 'Could not load the columns.');
        }
    };

    useEffect(() => {
        let active = true;
        getColumns().then(
            (list) => active && setColumns(list),
            (err: unknown) => active && setError(err instanceof Error ? err.message : 'Could not load the columns.'),
        );
        // Without the rules the delete stays open, and the API still refuses a column a rule uses.
        getRules().then(
            (rules) => {
                if (!active) return;
                const used = new Map<number, string>();
                for (const rule of [...rules].sort((a, b) => a.id - b.id))
                    for (const action of rule.actions)
                        if (action.kind === 'MoveToColumn' && action.columnId !== null && !used.has(action.columnId)) used.set(action.columnId, rule.name);
                setInRule(used);
                setRulesSettled(true);
            },
            () => active && setRulesSettled(true),
        );
        return () => {
            active = false;
        };
    }, []);

    // Moving a row in the DOM drops its focus, so the button that moved it gets it back, or its partner at the end of the list.
    useEffect(() => {
        const pending = focusAfterMove.current;
        if (!pending) return;
        focusAfterMove.current = null;
        const row = listRef.current?.querySelector(`[data-column-id="${pending.id}"]`);
        const own = row?.querySelector<HTMLButtonElement>(`[data-move="${pending.move}"]`);
        const other = row?.querySelector<HTMLButtonElement>(`[data-move="${pending.move === 'up' ? 'down' : 'up'}"]`);
        (own && !own.disabled ? own : other)?.focus();
    }, [columns]);

    const rename = async (id: number, name: string): Promise<string | null> => {
        try {
            const saved = await renameColumn(id, name);
            setColumns((list) => list?.map((c) => (c.id === id ? saved : c)) ?? null);
            return null;
        } catch (err) {
            return failureText(err, 'Could not rename the column.');
        }
    };

    const move = async (id: number, by: -1 | 1) => {
        if (!columns) return;
        const ids = columns.map((c) => c.id);
        const from = ids.indexOf(id);
        [ids[from], ids[from + by]] = [ids[from + by], ids[from]];
        setBusy(true);
        try {
            focusAfterMove.current = { id, move: by === -1 ? 'up' : 'down' };
            setColumns(await reorderColumns(ids));
            setError(null);
        } catch (err) {
            focusAfterMove.current = null;
            setError(failureText(err, 'Could not reorder the columns.'));
        } finally {
            setBusy(false);
        }
    };

    const add = async (e: FormEvent) => {
        e.preventDefault();
        const name = newName.trim();
        if (!name) {
            setAddError('A column needs a name.');
            return;
        }
        setBusy(true);
        try {
            await createColumn(name);
            setNewName('');
            setAddError(null);
            await reload();
        } catch (err) {
            setAddError(failureText(err, 'Could not add the column.'));
            if (errorCode(err) === 'columnLimit') await reload();
        } finally {
            setBusy(false);
        }
    };

    const full = (columns?.length ?? 0) >= MAX_COLUMNS;
    const others = deleting ? (columns ?? []).filter((c) => c.id !== deleting.id) : [];
    const deletingIndex = deleting ? (columns ?? []).findIndex((c) => c.id === deleting.id) : -1;
    const neighbour = deleting && columns ? (columns[deletingIndex - 1] ?? columns[deletingIndex + 1]) : undefined;

    return (
        <section aria-labelledby="settings-columns" className="flex flex-col gap-3">
            <h2 id="settings-columns" className="text-lg font-semibold">
                Board columns
            </h2>
            {error && <Alert variant="error">{error}</Alert>}
            {(!columns || !rulesSettled) && !error && <p className="text-sm text-gray-600">Loading...</p>}
            {columns && rulesSettled && (
                <>
                    <ul ref={listRef} aria-label="Columns" className="overflow-hidden rounded-xl border border-gray-200 bg-white">
                        {columns.map((c, i) => (
                            <ColumnRow
                                key={c.id}
                                column={c}
                                first={i === 0}
                                last={i === columns.length - 1}
                                busy={busy}
                                onRename={rename}
                                onMove={(id, by) => void move(id, by)}
                                onDelete={setDeleting}
                                usedBy={inRule.get(c.id)}
                            />
                        ))}
                    </ul>
                    <form onSubmit={(e) => void add(e)} className="flex flex-wrap items-start gap-2">
                        <div className="flex min-w-0 flex-[1_1_200px] flex-col gap-1">
                            <input
                                type="text"
                                aria-label="New column name"
                                placeholder="New column name"
                                maxLength={MAX_NAME}
                                disabled={full}
                                aria-invalid={addError ? true : undefined}
                                aria-describedby={addError ? addErrorId : full ? limitId : undefined}
                                value={newName}
                                onChange={(e) => {
                                    setNewName(e.target.value);
                                    setAddError(null);
                                }}
                                className={`${fieldClass} ${addError ? 'border-red-600' : 'border-gray-300'} disabled:bg-gray-100`}
                            />
                            {addError && (
                                <p id={addErrorId} className="text-xs text-red-700">
                                    {addError}
                                </p>
                            )}
                        </div>
                        <button
                            type="submit"
                            disabled={busy || full}
                            aria-describedby={full ? limitId : undefined}
                            className={primaryButtonClass}
                        >
                            Add column
                        </button>
                        {full && (
                            <span id={limitId} className="self-center text-xs text-gray-600">
                                Twelve columns is the most
                            </span>
                        )}
                    </form>
                </>
            )}
            {deleting && neighbour && (
                <DeleteDialog
                    column={deleting}
                    others={others}
                    defaultTarget={neighbour.id}
                    onClose={() => setDeleting(null)}
                    onInRule={(rule) => setInRule((m) => new Map(m).set(deleting.id, rule))}
                    onDeleted={() => {
                        setDeleting(null);
                        void reload();
                    }}
                />
            )}
        </section>
    );
}
