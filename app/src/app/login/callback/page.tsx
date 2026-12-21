'use client';

import { ExternalSignInCallback } from '@sjolystinnovation/app-kit/session/react';

export default function LoginCallbackPage() {
    return (
        <main className="flex min-h-screen items-center justify-center bg-gray-50 p-4">
            <ExternalSignInCallback redirectTo="/" loginHref="/login" />
        </main>
    );
}
