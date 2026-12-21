import { isProtectedPath } from '@/lib/protectedPaths';

describe('isProtectedPath', () => {
    it('protects the app pages', () => {
        expect(isProtectedPath('/')).toBe(true);
        expect(isProtectedPath('/repos')).toBe(true);
        expect(isProtectedPath('/repos/tumo/api')).toBe(true);
    });

    it('lets sign-in, auth, assets and the favicon through', () => {
        for (const path of ['/login', '/login/callback', '/api/auth/session', '/_next/static/a.js', '/favicon.ico', '/logo.png']) {
            expect(isProtectedPath(path)).toBe(false);
        }
    });

    it('does not open paths that only start with the same letters', () => {
        expect(isProtectedPath('/login-help')).toBe(true);
        expect(isProtectedPath('/api/authors')).toBe(true);
    });
});
