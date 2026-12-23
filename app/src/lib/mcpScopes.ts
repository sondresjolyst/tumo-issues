/** The badge that says what one AI connection may do. */
export interface ScopeBadge {
    tone: 'write' | 'read';
    label: string;
}

/** Picks the badge for the scopes of a connection. Write access wins. An older API sends no scopes, which gives no badge. */
export function scopeBadge(scopes: readonly string[] | undefined): ScopeBadge | null {
    if (scopes?.includes('content:write')) return { tone: 'write', label: 'Read and change issues' };
    if (scopes?.includes('content:read')) return { tone: 'read', label: 'Read only' };
    return null;
}
