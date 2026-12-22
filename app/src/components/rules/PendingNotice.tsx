'use client';

import Link from 'next/link';
import { Alert } from '@sjolystinnovation/app-kit/ui';
import { signInHref } from '@/lib/returnTo';

/** Rule actions that wait for a GitHub token, with the way to sign in again. */
export function PendingNotice({ waiting }: { waiting: number }) {
    if (waiting <= 0) return null;
    const text =
        waiting === 1 ? '1 rule action waits for GitHub. Sign in again to run it.' : `${waiting} rule actions wait for GitHub. Sign in again to run them.`;
    return (
        <Alert variant="warning">
            <span>{text}</span>{' '}
            <Link href={signInHref('/rules')} className="font-semibold underline">
                Sign in with GitHub
            </Link>
        </Alert>
    );
}
