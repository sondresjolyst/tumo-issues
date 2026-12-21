// Unsent replies survive a sign-in round trip in sessionStorage. Storage can throw, then a draft is not kept.
const key = (issueId: number) => `tumo-issues.draft.${issueId}`;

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
