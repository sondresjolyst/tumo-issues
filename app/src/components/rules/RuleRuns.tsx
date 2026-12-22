'use client';

import { useEffect, useId, useState } from 'react';
import { Alert } from '@sjolystinnovation/app-kit/ui';
import { codeText } from '@/lib/actionErrors';
import { ageAgo } from '@/lib/time';
import { getRuleRuns } from '@/services/rules';
import type { RuleRun, RuleRunStep } from '@/services/types';
import { sectionHeadingClass } from './classes';

const COMMENT_SHOWN = 60;

const quoted = (text: string) => `"${text.length > COMMENT_SHOWN ? `${text.slice(0, COMMENT_SHOWN).trimEnd()}...` : text}"`;

/** What the step did, as "added customer", or what it will do, as "add customer". */
function stepWords(step: RuleRunStep, done: boolean): string {
    const value = step.value ?? '';
    switch (step.kind) {
        case 'AddLabel':
            return `${done ? 'added' : 'add'} ${value}`;
        case 'RemoveLabel':
            return `${done ? 'removed' : 'remove'} ${value}`;
        case 'MoveToColumn':
            return `${done ? 'moved' : 'move'} to ${value}`;
        case 'Close':
            return done ? 'closed' : 'close';
        case 'PostSavedReply':
            if (step.valueIsComment) return `${done ? 'commented' : 'comment'} ${quoted(value)}`;
            return `${done ? 'replied' : 'reply'} with ${value}`;
        case 'MarkTriaged':
            return done ? 'marked triaged' : 'mark triaged';
    }
}

export function stepText(step: RuleRunStep): string {
    switch (step.status) {
        case 'Done':
        case 'Unchanged':
            return stepWords(step, true);
        case 'Waiting':
            return `${stepWords(step, false)} waits for sign-in`;
        case 'Failed':
        case 'NotAttempted':
            return `${stepWords(step, false)} failed: ${codeText(step.code, 'Something went wrong.')}`;
        default:
            return `${stepWords(step, false)} is queued`;
    }
}

/** The rule's latest runs, newest first. */
export function RuleRuns({ ruleId }: { ruleId: number }) {
    const [runs, setRuns] = useState<RuleRun[] | null>(null);
    const [error, setError] = useState<string | null>(null);
    const headingId = useId();

    useEffect(() => {
        let active = true;
        getRuleRuns(ruleId).then(
            (list) => active && setRuns(list),
            (err: unknown) => active && setError(err instanceof Error ? err.message : 'Could not load the runs.'),
        );
        return () => {
            active = false;
        };
    }, [ruleId]);

    return (
        <section aria-labelledby={headingId} className="flex flex-col gap-2">
            <h2 id={headingId} className={sectionHeadingClass}>
                Recent runs
            </h2>
            {error && <Alert variant="error">{error}</Alert>}
            {!runs && !error && <p className="text-[13px] text-gray-600">Loading...</p>}
            {runs && runs.length === 0 && <p className="text-[13px] text-gray-600">No runs yet.</p>}
            {runs && runs.length > 0 && (
                <ul aria-label="Recent runs" className="flex flex-col gap-1.5 text-[13px] text-gray-700">
                    {runs.map((run) => (
                        <li key={run.id} className="flex justify-between gap-3">
                            <span className="min-w-0 wrap-anywhere">
                                {run.repoName} #{run.number} · {run.steps.map(stepText).join(', ')}
                            </span>
                            <span className="whitespace-nowrap text-gray-600">{ageAgo(run.firedAt)}</span>
                        </li>
                    ))}
                </ul>
            )}
        </section>
    );
}
