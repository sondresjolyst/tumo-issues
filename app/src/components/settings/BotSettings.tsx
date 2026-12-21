'use client';

import { useEffect, useState } from 'react';
import { Alert, Toggle } from '@sjolystinnovation/app-kit/ui';
import { actionErrorText } from '@/lib/actionErrors';
import { ageAgo } from '@/lib/time';
import { getBots, setBotHidden } from '@/services/bots';
import type { Bot } from '@/services/types';

/** Every bot seen in the owner's repos, each with a switch that hides its issues and comments everywhere. */
export function BotSettings() {
    const [bots, setBots] = useState<Bot[] | null>(null);
    const [error, setError] = useState<string | null>(null);
    const [pending, setPending] = useState<ReadonlySet<number>>(new Set());

    useEffect(() => {
        let active = true;
        getBots().then(
            (list) => active && setBots(list),
            (err: unknown) => active && setError(err instanceof Error ? err.message : 'Could not load the bots.'),
        );
        return () => {
            active = false;
        };
    }, []);

    const setHidden = (id: number, hidden: boolean) =>
        setBots((list) => list?.map((b) => (b.id === id ? { ...b, hidden } : b)) ?? null);

    const flip = async (bot: Bot, hidden: boolean) => {
        setHidden(bot.id, hidden);
        setPending((s) => new Set(s).add(bot.id));
        setError(null);
        try {
            await setBotHidden(bot.id, hidden);
        } catch (err) {
            setHidden(bot.id, !hidden);
            setError(actionErrorText(err, hidden ? 'Could not hide the bot.' : 'Could not show the bot again.'));
        } finally {
            setPending((s) => {
                const next = new Set(s);
                next.delete(bot.id);
                return next;
            });
        }
    };

    return (
        <section aria-labelledby="settings-bots" className="flex flex-col gap-3">
            <h2 id="settings-bots" className="text-lg font-semibold">
                Hidden bots
            </h2>
            {error && <Alert variant="error">{error}</Alert>}
            {!bots && !error && <p className="text-sm text-gray-600">Loading...</p>}
            {bots && bots.length === 0 && (
                <p className="rounded-xl border border-gray-200 bg-white px-4 py-6 text-sm text-gray-600">No bot activity yet.</p>
            )}
            {bots && bots.length > 0 && (
                <ul aria-label="Bots" className="overflow-hidden rounded-xl border border-gray-200 bg-white">
                    {bots.map((b) => (
                        <li key={b.id} aria-label={b.login} className="flex flex-wrap items-center gap-x-3 gap-y-2 border-b border-gray-100 px-4 py-3 last:border-b-0">
                            <div className="min-w-0 flex-[1_1_200px]">
                                <div className="text-sm font-semibold wrap-anywhere text-gray-900">{b.login}</div>
                                <div className="text-xs text-gray-600">Last seen {ageAgo(b.lastSeenAt)}</div>
                            </div>
                            <Toggle
                                label="Hide"
                                checked={b.hidden}
                                disabled={pending.has(b.id)}
                                onChange={(hidden) => void flip(b, hidden)}
                                className="text-sm font-normal text-gray-700"
                            />
                        </li>
                    ))}
                </ul>
            )}
        </section>
    );
}
