'use client';

import { useEffect, useState } from 'react';
import { getMe, type Me } from '@/services/me';

/** The signed-in user's GitHub login and avatar, empty until they have loaded. */
export function useGitHubLogin(enabled: boolean): Me {
    const [me, setMe] = useState<Me>({ login: '', avatarUrl: '' });

    useEffect(() => {
        if (!enabled) return;
        let active = true;
        getMe()
            .then((loaded) => active && setMe(loaded))
            .catch(() => {});
        return () => {
            active = false;
        };
    }, [enabled]);

    return me;
}
