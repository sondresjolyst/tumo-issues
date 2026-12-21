// Only used to resolve a path, never visited.
const BASE = 'https://issues.invalid';

/**
 * A path on this site to come back to after sign-in, or undefined. It must start with a single "/",
 * hold no control characters or backslashes, and still be a path on this site once a browser has
 * resolved it, so "//host", "/\host" and "/.//host" are refused.
 */
export function safeReturnTo(value: string | null | undefined): string | undefined {
    if (!value || !value.startsWith('/') || value.startsWith('//')) return undefined;
    if (/[\u0000-\u001f\\]/.test(value)) return undefined;
    let resolved: URL;
    try {
        resolved = new URL(value, BASE);
    } catch {
        return undefined;
    }
    if (resolved.origin !== BASE || resolved.pathname.startsWith('//')) return undefined;
    return value;
}

/** The sign-in page with a way back to `path`. */
export function signInHref(path: string): string {
    return `/login?returnTo=${encodeURIComponent(path)}`;
}
