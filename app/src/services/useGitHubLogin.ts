'use client';

import { useEffect, useState } from 'react';
import { getMe } from '@/services/me';

/** The signed-in user's GitHub login, empty until it has loaded. */
export function useGitHubLogin(enabled: boolean): string {
    const [login, setLogin] = useState('');

    useEffect(() => {
        if (!enabled) return;
        let active = true;
        getMe()
            .then((me) => active && setLogin(me.login))
            .catch(() => {});
        return () => {
            active = false;
        };
    }, [enabled]);

    return login;
}
