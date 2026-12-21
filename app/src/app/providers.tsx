'use client';

import { Toaster } from 'sonner';
import { AppSessionProvider } from '@sjolystinnovation/app-kit/session/react';

export default function Providers({ children }: { children: React.ReactNode }) {
    return (
        <AppSessionProvider>
            {children}
            <Toaster richColors position="top-center" />
        </AppSessionProvider>
    );
}
