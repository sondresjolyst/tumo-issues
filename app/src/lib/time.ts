const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
const DAY = 24 * HOUR;

const dateOnly = (date: Date) => date.toLocaleDateString('en-GB', { day: 'numeric', month: 'short', year: 'numeric' });

/** A short age for a list row: "14 min", "3 h", "Yesterday", "4 days". */
export function shortAge(iso: string, now: number = Date.now()): string {
    const ms = Math.max(0, now - new Date(iso).getTime());
    if (ms < MINUTE) return 'Now';
    if (ms < HOUR) return `${Math.floor(ms / MINUTE)} min`;
    if (ms < DAY) return `${Math.floor(ms / HOUR)} h`;
    const days = Math.floor(ms / DAY);
    if (days === 1) return 'Yesterday';
    if (days < 30) return `${days} days`;
    return dateOnly(new Date(iso));
}

/** An age to follow a verb: "14 min ago", "yesterday", "on 3 Mar 2026". */
export function ageAgo(iso: string, now: number = Date.now()): string {
    const ms = Math.max(0, now - new Date(iso).getTime());
    if (ms < MINUTE) return 'just now';
    if (ms < HOUR) return `${Math.floor(ms / MINUTE)} min ago`;
    if (ms < DAY) return `${Math.floor(ms / HOUR)} h ago`;
    const days = Math.floor(ms / DAY);
    if (days === 1) return 'yesterday';
    if (days < 30) return `${days} days ago`;
    return `on ${dateOnly(new Date(iso))}`;
}
