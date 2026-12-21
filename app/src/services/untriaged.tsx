'use client';

import { createContext, useContext } from 'react';

const UntriagedContext = createContext<() => void>(() => {});

export function UntriagedProvider({ refresh, children }: { refresh: () => void; children: React.ReactNode }) {
    return <UntriagedContext.Provider value={refresh}>{children}</UntriagedContext.Provider>;
}

/** Reloads the sidebar badge. Call it after an action that changes the untriaged count. */
export function useRefreshUntriaged(): () => void {
    return useContext(UntriagedContext);
}
