'use client';

import { Suspense } from 'react';
import { useSearchParams } from 'next/navigation';
import { requireEnv } from '@sjolystinnovation/app-kit';
import { ExternalSignInButton, GITHUB_AUTHORIZE_URL } from '@sjolystinnovation/app-kit/session/react';
import { safeReturnTo } from '@/lib/returnTo';

function SignInButton() {
    const returnTo = safeReturnTo(useSearchParams().get('returnTo'));
    // End-to-end runs point this at a fake GitHub.
    const authorizeUrl = process.env.NEXT_PUBLIC_GITHUB_AUTHORIZE_URL || GITHUB_AUTHORIZE_URL;
    return (
        <ExternalSignInButton
            provider="github"
            authorizeUrl={authorizeUrl}
            clientId={requireEnv('NEXT_PUBLIC_GITHUB_CLIENT_ID', process.env.NEXT_PUBLIC_GITHUB_CLIENT_ID)}
            callbackPath="/login/callback"
            returnTo={returnTo}
            strings={{ signIn: 'Sign in with GitHub' }}
        />
    );
}

export default function LoginPage() {
    return (
        <main className="flex min-h-screen items-center justify-center bg-gray-50 p-4">
            <div className="flex w-full max-w-sm flex-col gap-6 rounded-xl border border-gray-200 bg-white p-8">
                <h1 className="text-2xl font-bold text-gray-900">Tumo Issues</h1>
                <p className="text-sm text-gray-600">Sign in with the GitHub account that owns your repos.</p>
                {/* The way back is read from the URL, which needs a Suspense boundary in a static build. */}
                <Suspense fallback={null}>
                    <SignInButton />
                </Suspense>
            </div>
        </main>
    );
}
