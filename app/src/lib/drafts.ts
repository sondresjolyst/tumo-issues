// Unsent replies and unsaved notes survive a sign-in round trip, a reload or a closed panel in sessionStorage.
// Storage can throw, then a draft is not kept.
const key = (issueId: number) => `tumo-issues.draft.${issueId}`;
const noteKey = (issueId: number) => `tumo-issues.note.${issueId}`;

export function readDraft(issueId: number): string {
    try {
        return sessionStorage.getItem(key(issueId)) ?? '';
    } catch {
        return '';
    }
}

export function writeDraft(issueId: number, text: string): void {
    try {
        if (text) sessionStorage.setItem(key(issueId), text);
        else sessionStorage.removeItem(key(issueId));
    } catch {
        // Not kept.
    }
}

/** The note as last typed and not yet saved, or null when there is none. An empty note is a removal not yet saved. */
export function readNoteDraft(issueId: number): string | null {
    try {
        return sessionStorage.getItem(noteKey(issueId));
    } catch {
        return null;
    }
}

/** Keeps the typed note, or forgets it with null once it is saved. */
export function writeNoteDraft(issueId: number, text: string | null): void {
    try {
        if (text === null) sessionStorage.removeItem(noteKey(issueId));
        else sessionStorage.setItem(noteKey(issueId), text);
    } catch {
        // Not kept.
    }
}
