/** The badge that says what one AI connection may do. */
export interface ScopeBadge {
    tone: 'write' | 'read';
    label: string;
}

/**
 * Picks the badge for the scopes of a connection. Write access wins, content:read alone reads as read only, and any
 * other set shows the raw scopes. An older API sends no scopes, which gives no badge.
 */
export function scopeBadge(scopes: readonly string[] | undefined): ScopeBadge | null {
    if (!scopes || scopes.length === 0) return null;
    if (scopes.includes('content:write')) return { tone: 'write', label: 'Read and change issues' };
    if (scopes.length === 1 && scopes[0] === 'content:read') return { tone: 'read', label: 'Read only' };
    return { tone: 'read', label: scopes.join(', ') };
}
