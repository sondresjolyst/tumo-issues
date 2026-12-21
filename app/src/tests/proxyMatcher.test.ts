import { config } from '@/proxy';
import { isProtectedPath } from '@/lib/protectedPaths';

describe('proxy', () => {
    it('runs on every path so the gate cannot fail open', () => {
        expect(config.matcher).toEqual(['/:path*']);
    });

    it('decides protection per path', () => {
        for (const path of ['/', '/repos']) expect(isProtectedPath(path)).toBe(true);
        for (const path of ['/login', '/login/callback', '/api/auth/session', '/_next/static/x.js', '/favicon.ico']) {
            expect(isProtectedPath(path)).toBe(false);
        }
    });
});
