import { ageAgo } from '@/lib/time';
import type { SyncStatusDto } from '@/services/types';

const HOUR = 3_600_000;
const DAY = 24 * HOUR;

/** The webhook state as words, so the dot never carries the meaning alone. */
export function webhookState(lastWebhookAt: string | null, now: number): { live: boolean; text: string } {
    if (!lastWebhookAt) return { live: false, text: 'No webhook yet' };
    const ms = Math.max(0, now - new Date(lastWebhookAt).getTime());
    if (ms < DAY) return { live: true, text: 'Webhooks live' };
    const days = Math.floor(ms / DAY);
    return {
        live: false,
        text: `No webhook for ${days} ${days === 1 ? 'day' : 'days'}`,
    };
}

const catchUpText = (lastCatchUpAt: string | null, now: number): string => {
    if (!lastCatchUpAt) return 'No catch-up sync yet';
    return `last catch-up sync ${ageAgo(lastCatchUpAt, now)}`;
};

export function SyncStatus({ status, now }: { status: SyncStatusDto; now: number }) {
    const webhook = webhookState(status.lastWebhookAt, now);
    return (
        <div className="flex items-center gap-2 text-sm text-gray-600">
            <span aria-hidden="true" className={`inline-block h-2 w-2 rounded-full ${webhook.live ? 'bg-green-700' : 'bg-amber-700'}`} />
            <span>
                {webhook.text} · {catchUpText(status.lastCatchUpAt, now)}
            </span>
        </div>
    );
}
