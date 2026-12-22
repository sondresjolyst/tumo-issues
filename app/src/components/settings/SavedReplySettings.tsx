'use client';

import { useEffect, useId, useState, type FormEvent } from 'react';
import { Alert, ConfirmDialog, TextArea, TextInput } from '@sjolystinnovation/app-kit/ui';
import { actionErrorText, errorCode } from '@/lib/actionErrors';
import { getRules, ruleInUse } from '@/services/rules';
import { createSavedReply, deleteSavedReply, getSavedReplies, updateSavedReply } from '@/services/savedReplies';
import type { SavedReply } from '@/services/types';
import { primaryButtonClass, smallButtonClass } from './classes';

const MAX_TITLE = 80;
// The API's comment limit, which a saved reply shares.
const MAX_BODY = 65536;
const TITLE_TAKEN = 'savedReplyTitleTaken';

const byTitle = (a: SavedReply, b: SavedReply) => a.title.localeCompare(b.title, undefined, { sensitivity: 'base' }) || a.id - b.id;
const firstLine = (body: string) => body.trim().split('\n', 1)[0];

interface ReplyFormProps {
    reply: SavedReply | null;
    onSaved: (reply: SavedReply) => void;
    onCancel: () => void;
}

/** The title and body of a new or an existing saved reply. */
function ReplyForm({ reply, onSaved, onCancel }: ReplyFormProps) {
    const [title, setTitle] = useState(reply?.title ?? '');
    const [body, setBody] = useState(reply?.body ?? '');
    const [titleError, setTitleError] = useState<string>();
    const [bodyError, setBodyError] = useState<string>();
    const [error, setError] = useState<string | null>(null);
    const [busy, setBusy] = useState(false);

    const submit = async (e: FormEvent) => {
        e.preventDefault();
        const req = { title: title.trim(), body };
        const missingTitle = req.title ? undefined : 'Give the reply a title.';
        const missingBody = body.trim() ? undefined : 'Write the reply.';
        setTitleError(missingTitle);
        setBodyError(missingBody);
        if (missingTitle || missingBody) return;

        setBusy(true);
        setError(null);
        try {
            onSaved(reply ? await updateSavedReply(reply.id, req) : await createSavedReply(req));
        } catch (err) {
            if (errorCode(err) === TITLE_TAKEN) setTitleError('Another saved reply has that title.');
            else setError(actionErrorText(err, 'Could not save the reply.'));
            setBusy(false);
        }
    };

    return (
        <form
            aria-label={reply ? `Edit ${reply.title}` : 'New saved reply'}
            onSubmit={(e) => void submit(e)}
            className="flex flex-col gap-3 rounded-xl border border-gray-200 bg-white p-4"
        >
            <TextInput
                label="Title"
                maxLength={MAX_TITLE}
                value={title}
                error={titleError}
                autoFocus
                onChange={(e) => {
                    setTitle(e.target.value);
                    setTitleError(undefined);
                }}
            />
            <TextArea
                label="Reply in Markdown"
                rows={4}
                maxLength={MAX_BODY}
                value={body}
                error={bodyError}
                onChange={(e) => {
                    setBody(e.target.value);
                    setBodyError(undefined);
                }}
            />
            {error && <Alert variant="error">{error}</Alert>}
            <div className="flex flex-wrap justify-end gap-2">
                <button type="button" disabled={busy} onClick={onCancel} className={smallButtonClass}>
                    Cancel
                </button>
                <button type="submit" disabled={busy} className={primaryButtonClass}>
                    Save
                </button>
            </div>
        </form>
    );
}

/** The delete of one saved reply, disabled with the reason while a rule posts the reply. */
function DeleteReplyButton({ usedBy, onDelete }: { usedBy: string | undefined; onDelete: () => void }) {
    const reasonId = useId();
    return (
        <>
            <button
                type="button"
                disabled={usedBy !== undefined}
                aria-describedby={usedBy ? reasonId : undefined}
                onClick={onDelete}
                className={`${smallButtonClass} text-red-700`}
            >
                Delete
            </button>
            {usedBy && (
                <span id={reasonId} className="basis-full text-right text-xs text-gray-600">
                    Used by the rule {usedBy}
                </span>
            )}
        </>
    );
}

/** The owner's saved replies, to pick from when replying on an issue. */
export function SavedReplySettings() {
    const [replies, setReplies] = useState<SavedReply[] | null>(null);
    const [error, setError] = useState<string | null>(null);
    // 'new' for the new reply form, or the ID of the reply being edited.
    const [editing, setEditing] = useState<'new' | number | null>(null);
    const [deleting, setDeleting] = useState<SavedReply | null>(null);
    const [deleteBusy, setDeleteBusy] = useState(false);
    const [deleteError, setDeleteError] = useState<string | null>(null);
    // Saved reply id to the name of a rule that posts it.
    const [inRule, setInRule] = useState<ReadonlyMap<number, string>>(new Map());
    // The rows wait for the rules too, so a reason never appears under a row already on screen.
    const [rulesSettled, setRulesSettled] = useState(false);
    const openFormId = useId();
    const formOpen = editing !== null;
    const shown = rulesSettled ? replies : null;

    useEffect(() => {
        let active = true;
        getSavedReplies().then(
            (list) => active && setReplies(list),
            (err: unknown) => active && setError(err instanceof Error ? err.message : 'Could not load the saved replies.'),
        );
        // Without the rules the delete stays open, and the API still refuses a reply a rule posts.
        getRules().then(
            (rules) => {
                if (!active) return;
                const used = new Map<number, string>();
                for (const rule of [...rules].sort((a, b) => a.id - b.id))
                    for (const action of rule.actions)
                        if (action.kind === 'PostSavedReply' && action.savedReplyId !== null && !used.has(action.savedReplyId))
                            used.set(action.savedReplyId, rule.name);
                setInRule(used);
                setRulesSettled(true);
            },
            () => active && setRulesSettled(true),
        );
        return () => {
            active = false;
        };
    }, []);

    const saved = (reply: SavedReply) => {
        setReplies((list) => [...(list ?? []).filter((r) => r.id !== reply.id), reply].sort(byTitle));
        setEditing(null);
    };

    const confirmDelete = async () => {
        if (!deleting) return;
        setDeleteBusy(true);
        setDeleteError(null);
        try {
            await deleteSavedReply(deleting.id);
            setReplies((list) => list?.filter((r) => r.id !== deleting.id) ?? null);
            setDeleting(null);
        } catch (err) {
            const rule = ruleInUse(err);
            if (errorCode(err) === 'savedReplyInRule' && rule) {
                setInRule((m) => new Map(m).set(deleting.id, rule));
                setDeleting(null);
                return;
            }
            setDeleteError(actionErrorText(err, 'Could not delete the reply.'));
        } finally {
            setDeleteBusy(false);
        }
    };

    return (
        <section aria-labelledby="settings-replies" className="flex flex-col gap-3">
            <div className="flex flex-col gap-1">
                <div className="flex flex-wrap items-center justify-between gap-3">
                    <h2 id="settings-replies" className="text-lg font-semibold">
                        Saved replies
                    </h2>
                    <button
                        type="button"
                        disabled={formOpen}
                        aria-describedby={formOpen ? openFormId : undefined}
                        onClick={() => setEditing('new')}
                        className={primaryButtonClass}
                    >
                        New saved reply
                    </button>
                </div>
                <p id={openFormId} className="min-h-4 text-xs text-gray-600">
                    {formOpen ? 'Save or cancel the open reply first' : ''}
                </p>
            </div>
            {error && <Alert variant="error">{error}</Alert>}
            {!shown && !error && <p className="text-sm text-gray-600">Loading...</p>}
            {editing === 'new' && <ReplyForm reply={null} onSaved={saved} onCancel={() => setEditing(null)} />}
            {shown && shown.length === 0 && editing !== 'new' && (
                <p className="rounded-xl border border-gray-200 bg-white px-4 py-6 text-sm text-gray-600">No saved replies yet.</p>
            )}
            {shown && shown.length > 0 && (
                <ul aria-label="Saved replies" className="overflow-hidden rounded-xl border border-gray-200 bg-white">
                    {shown.map((r) =>
                        editing === r.id ? (
                            <li key={r.id} aria-label={r.title} className="border-b border-gray-100 last:border-b-0">
                                <ReplyForm reply={r} onSaved={saved} onCancel={() => setEditing(null)} />
                            </li>
                        ) : (
                            <li key={r.id} aria-label={r.title} className="flex flex-wrap items-center gap-x-3 gap-y-2 border-b border-gray-100 px-4 py-3 last:border-b-0">
                                <div className="min-w-0 flex-[1_1_200px]">
                                    <div className="text-sm font-semibold wrap-anywhere text-gray-900">{r.title}</div>
                                    <div className="truncate text-xs text-gray-600">{firstLine(r.body)}</div>
                                </div>
                                <div className="flex flex-wrap justify-end gap-x-2 gap-y-1">
                                    <button
                                        type="button"
                                        disabled={formOpen}
                                        aria-describedby={formOpen ? openFormId : undefined}
                                        onClick={() => setEditing(r.id)}
                                        className={smallButtonClass}
                                    >
                                        Edit
                                    </button>
                                    <DeleteReplyButton usedBy={inRule.get(r.id)} onDelete={() => setDeleting(r)} />
                                </div>
                            </li>
                        ),
                    )}
                </ul>
            )}
            {deleting && (
                <ConfirmDialog
                    title={`Delete ${deleting.title}?`}
                    message="Comments you already posted with it stay on GitHub."
                    confirmLabel="Delete"
                    busy={deleteBusy}
                    onConfirm={() => void confirmDelete()}
                    onClose={() => {
                        setDeleting(null);
                        setDeleteError(null);
                    }}
                >
                    {deleteError && <Alert variant="error">{deleteError}</Alert>}
                </ConfirmDialog>
            )}
        </section>
    );
}
