const OPEN_PREFIXES = ['/login', '/api/auth', '/_next'];

/** True when the path needs a signed-in session. */
export function isProtectedPath(pathname: string): boolean {
    if (pathname === '/favicon.ico' || /\.[a-z0-9]+$/i.test(pathname)) return false;
    return !OPEN_PREFIXES.some((p) => pathname === p || pathname.startsWith(`${p}/`));
}
