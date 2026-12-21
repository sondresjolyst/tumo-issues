'use client';

import { useEffect, useId, useState } from 'react';
import Link from 'next/link';
import { actionErrorText } from '@/lib/actionErrors';
import { getSavedReplies } from '@/services/savedReplies';
import type { SavedReply } from '@/services/types';

export interface SavedReplyPickerProps {
    disabled: boolean;
    /** The id of an element that says why the reply box is blocked. */
    describedBy?: string;
    onPick: (body: string) => void;
}

const selectClass = 'rounded-lg border border-gray-300 bg-white px-2.5 py-2 text-sm text-gray-900 disabled:bg-gray-100';

/** Puts a saved reply into the reply box. It loads the replies once, when the panel opens. */
export function SavedReplyPicker({ disabled, describedBy, onPick }: SavedReplyPickerProps) {
    const [replies, setReplies] = useState<SavedReply[] | null>(null);
    const [error, setError] = useState<string | null>(null);
    const hintId = useId();

    useEffect(() => {
        let active = true;
        getSavedReplies().then(
            (loaded) => active && setReplies(loaded),
            (err: unknown) => active && setError(actionErrorText(err, 'Could not load the saved replies.')),
        );
        return () => {
            active = false;
        };
    }, []);

    const empty = replies !== null && replies.length === 0;
    const hint = error ?? (replies === null ? 'Loading saved replies' : empty ? 'Add saved replies in' : null);
    const describedIds = [hint ? hintId : undefined, describedBy].filter(Boolean).join(' ') || undefined;

    return (
        <>
            <select
                aria-label="Saved reply"
                className={selectClass}
                disabled={disabled || !replies?.length}
                aria-describedby={describedIds}
                value=""
                onChange={(e) => {
                    const picked = replies?.find((r) => r.id === Number(e.target.value));
                    if (picked) onPick(picked.body);
                }}
            >
                <option value="">Saved reply</option>
                {replies?.map((r) => (
                    <option key={r.id} value={r.id}>
                        {r.title}
                    </option>
                ))}
            </select>
            {hint && (
                <span id={hintId} className="text-xs text-gray-600">
                    {hint}
                    {empty && (
                        <>
                            {' '}
                            <Link href="/settings" className="font-semibold text-blue-700 underline">
                                Settings
                            </Link>
                        </>
                    )}
                </span>
            )}
        </>
    );
}
