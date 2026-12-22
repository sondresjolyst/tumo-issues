'use client';

import { useEffect, useId, useRef, useState } from 'react';
import { getRepoLabels } from '@/services/repos';
import type { IssueLabel } from '@/services/types';
import { LabelChip } from './LabelChip';

export interface LabelEditorProps {
    repoId: number;
    current: IssueLabel[];
    /** Disables the editor while GitHub cannot be reached for the owner. */
    disabled: boolean;
    describedBy?: string;
    /** Saves the labels on GitHub. A rejection keeps the editor open. */
    onSave: (labels: string[]) => Promise<boolean>;
}

/** The issue's labels with an editor that lists the repo's labels from GitHub. */
export function LabelEditor({ repoId, current, disabled, describedBy, onSave }: LabelEditorProps) {
    const [open, setOpen] = useState(false);
    const [choices, setChoices] = useState<IssueLabel[] | null>(null);
    const [loadError, setLoadError] = useState<string | null>(null);
    const [picked, setPicked] = useState<string[]>([]);
    const [saving, setSaving] = useState(false);
    const buttonRef = useRef<HTMLButtonElement>(null);
    const groupId = useId();
    const [shownRepoId, setShownRepoId] = useState(repoId);

    // A labels error belongs to the repo it came from.
    if (shownRepoId !== repoId) {
        setShownRepoId(repoId);
        setLoadError(null);
        setChoices(null);
    }

    useEffect(() => {
        if (!open) return;
        let active = true;
        getRepoLabels(repoId).then(
            (labels) => active && setChoices(labels),
            () => active && setLoadError('Could not load the labels.'),
        );
        return () => {
            active = false;
        };
    }, [open, repoId]);

    const start = () => {
        setPicked(current.map((l) => l.name));
        setChoices(null);
        setLoadError(null);
        setOpen(true);
    };
    const close = () => {
        setOpen(false);
        buttonRef.current?.focus();
    };
    const save = async () => {
        setSaving(true);
        const ok = await onSave(picked);
        setSaving(false);
        if (ok) close();
    };

    // Labels on the issue that the repo no longer has stay choosable, so saving never drops them by surprise.
    const options = choices ? [...choices, ...current.filter((c) => !choices.some((l) => l.name === c.name))] : [];

    return (
        <div className="flex flex-col gap-2">
            <div className="flex flex-wrap items-center gap-1.5 text-xs">
                {current.map((l) => (
                    <LabelChip key={l.name} label={l} size="md" />
                ))}
                <button
                    ref={buttonRef}
                    type="button"
                    disabled={disabled}
                    aria-describedby={describedBy}
                    aria-expanded={open}
                    aria-controls={open ? groupId : undefined}
                    onClick={() => (open ? close() : start())}
                    className="rounded-full border border-dashed border-gray-400 bg-white px-2.5 py-0.5 text-xs text-gray-700 hover:bg-gray-50 disabled:cursor-not-allowed disabled:text-gray-500"
                >
                    Edit labels
                </button>
            </div>
            {open && (
                <div
                    id={groupId}
                    role="group"
                    aria-label="Labels"
                    className="flex flex-col gap-1 rounded-[10px] border border-gray-200 bg-white p-2 shadow-[0_12px_28px_rgba(17,24,39,.14)]"
                    onKeyDown={(e) => {
                        if (e.key === 'Escape') {
                            e.stopPropagation();
                            close();
                        }
                    }}
                >
                    {loadError && <p className="px-2 py-1 text-[13px] text-red-700">{loadError}</p>}
                    {!loadError && !choices && <p className="px-2 py-1 text-[13px] text-gray-600">Loading labels...</p>}
                    {choices && options.length === 0 && <p className="px-2 py-1 text-[13px] text-gray-600">This repo has no labels.</p>}
                    <div className="flex max-h-64 flex-col gap-0.5 overflow-y-auto">
                        {options.map((l) => (
                            <label key={l.name} className="flex cursor-pointer items-center gap-2 rounded-md px-2 py-1.5 text-[13px]">
                                <input
                                    type="checkbox"
                                    className="size-4"
                                    checked={picked.includes(l.name)}
                                    disabled={saving}
                                    onChange={(e) =>
                                        setPicked((p) => (e.target.checked ? [...p, l.name] : p.filter((n) => n !== l.name)))
                                    }
                                />
                                <span aria-hidden="true" className="size-3 rounded-full" style={{ backgroundColor: `#${l.color}` }} />
                                {l.name}
                            </label>
                        ))}
                    </div>
                    <div className="flex justify-end gap-2 border-t border-gray-200 pt-2">
                        <button type="button" onClick={close} disabled={saving} className="rounded-lg px-3 py-1.5 text-[13px] text-gray-700 hover:bg-gray-50">
                            Cancel
                        </button>
                        <button
                            type="button"
                            onClick={() => void save()}
                            disabled={saving || !choices || disabled}
                            aria-describedby={describedBy}
                            className="rounded-lg bg-blue-700 px-3 py-1.5 text-[13px] font-semibold text-white disabled:bg-gray-300 disabled:text-gray-600"
                        >
                            {saving ? 'Saving...' : 'Save labels'}
                        </button>
                    </div>
                </div>
            )}
        </div>
    );
}
