'use client';

import { useEffect, useRef, useState } from 'react';
import { Alert, ConfirmDialog } from '@sjolystinnovation/app-kit/ui';
import { actionErrorText } from '@/lib/actionErrors';
import { scopeBadge, type ScopeBadge } from '@/lib/mcpScopes';
import { ageAgo } from '@/lib/time';
import { getMcpConnections, getMcpServer, removeMcpConnection } from '@/services/mcp';
import type { McpConnection, McpServer } from '@/services/types';
import { smallButtonClass } from './classes';

const codeClass = 'rounded-lg bg-gray-100 px-3 py-2 font-mono text-sm wrap-anywhere text-gray-900 select-all';
// Grows beside the Copy button in its row. In the column it would take the 240 px basis as its height.
const addressClass = `min-w-0 flex-[1_1_240px] ${codeClass}`;

const clientLabel = (c: McpConnection) => c.clientName || 'Unknown client';

const badgeClass: Record<ScopeBadge['tone'], string> = {
    write: 'border border-amber-300 bg-amber-50 text-amber-800',
    read: 'border border-gray-200 bg-gray-100 text-gray-700',
};

// Two connections of one client differ only in their scopes, so the row name holds the badge text too.
const rowLabel = (c: McpConnection) => [clientLabel(c), scopeBadge(c.scopes)?.label].filter(Boolean).join(', ');

function ScopeChip({ scopes }: { scopes: McpConnection['scopes'] }) {
    const badge = scopeBadge(scopes);
    if (!badge) return null;
    return (
        <>
            {' '}
            {/* The separator wraps with the badge, so no line ends in a lone dot. */}
            <span className="inline-block whitespace-nowrap">
                {'· '}
                <span className={`inline-block rounded-full px-2 text-xs ${badgeClass[badge.tone]}`}>{badge.label}</span>
            </span>
        </>
    );
}

const removeTitle = (c: McpConnection) => {
    const badge = scopeBadge(c.scopes);
    return badge ? `Remove the ${badge.label} connection of ${clientLabel(c)}?` : `Remove ${clientLabel(c)}?`;
};

/** The dialog text. One client can hold several connections, and removing one leaves the others working. */
const removeMessage = (c: McpConnection, all: McpConnection[]) => {
    const others = all.filter((o) => o.id !== c.id && clientLabel(o) === clientLabel(c) && o.clientHost === c.clientHost).length;
    if (others === 0) return 'It loses access at once.';
    return others === 1
        ? `This connection stops working at once. The other connection of ${clientLabel(c)} keeps its access.`
        : `This connection stops working at once. The other connections of ${clientLabel(c)} keep their access.`;
};

/** The address to add to an AI client and the clients that are connected, each with a Remove button. */
export function McpSettings() {
    const [server, setServer] = useState<McpServer | null>(null);
    const [connections, setConnections] = useState<McpConnection[] | null>(null);
    const [error, setError] = useState<string | null>(null);
    const [copied, setCopied] = useState<'done' | 'failed' | null>(null);
    const [removing, setRemoving] = useState<McpConnection | null>(null);
    const [removeBusy, setRemoveBusy] = useState(false);
    const [removeError, setRemoveError] = useState<string | null>(null);

    const copiedTimer = useRef<ReturnType<typeof setTimeout>>(undefined);

    useEffect(() => {
        let active = true;
        const fail = (fallback: string) => (err: unknown) => active && setError(err instanceof Error ? err.message : fallback);
        getMcpServer().then((s) => active && setServer(s), fail('Could not load the AI address.'));
        getMcpConnections().then((list) => active && setConnections(list), fail('Could not load the AI connections.'));
        return () => {
            active = false;
            clearTimeout(copiedTimer.current);
        };
    }, []);

    const copy = async () => {
        try {
            await navigator.clipboard.writeText(server?.resourceUrl ?? '');
            setCopied('done');
        } catch {
            setCopied('failed');
        }
        clearTimeout(copiedTimer.current);
        copiedTimer.current = setTimeout(() => setCopied(null), 2000);
    };

    const confirmRemove = async () => {
        if (!removing) return;
        setRemoveBusy(true);
        setRemoveError(null);
        try {
            await removeMcpConnection(removing.id);
            setConnections((list) => list?.filter((c) => c.id !== removing.id) ?? null);
            setRemoving(null);
        } catch (err) {
            setRemoveError(actionErrorText(err, 'Could not remove the connection.'));
        } finally {
            setRemoveBusy(false);
        }
    };

    return (
        <section aria-labelledby="settings-ai" className="flex flex-col gap-3">
            <h2 id="settings-ai" className="text-lg font-semibold">
                AI connections
            </h2>
            {error && <Alert variant="error">{error}</Alert>}
            {!server && !connections && !error && <p className="text-sm text-gray-600">Loading...</p>}
            {server && (
                <div className="flex flex-col gap-2 rounded-xl border border-gray-200 bg-white px-4 py-3">
                    <p className="text-sm text-gray-700">Add this address to an AI client to let it work with your issues.</p>
                    <div className="flex flex-wrap items-center gap-2">
                        <code className={addressClass}>{server.resourceUrl}</code>
                        <button type="button" className={`${smallButtonClass} min-w-20`} onClick={() => void copy()}>
                            {copied === 'done' ? 'Copied' : 'Copy'}
                        </button>
                    </div>
                    <p aria-live="polite" className="h-4 text-xs text-gray-600">
                        {copied === 'failed' ? 'Could not copy. Select the address instead.' : ''}
                    </p>
                    <p className="text-sm text-gray-700">Claude Code:</p>
                    <code className={codeClass}>{`claude mcp add --transport http tumo-issues ${server.resourceUrl}`}</code>
                </div>
            )}
            {connections && connections.length === 0 && (
                <p className="rounded-xl border border-gray-200 bg-white px-4 py-6 text-sm text-gray-600">No AI clients are connected.</p>
            )}
            {connections && connections.length > 0 && (
                <ul aria-label="AI clients" className="overflow-hidden rounded-xl border border-gray-200 bg-white">
                    {connections.map((c) => (
                        <li key={c.id} aria-label={rowLabel(c)} className="flex flex-wrap items-center gap-x-3 gap-y-2 border-b border-gray-100 px-4 py-3 last:border-b-0">
                            <div className="min-w-0 flex-[1_1_200px] text-sm text-gray-900">
                                {[clientLabel(c), c.clientHost, c.createdAt ? `connected ${ageAgo(c.createdAt)}` : 'connected at an unknown time'].filter(Boolean).join(' · ')} · {c.lastUsedAt ? `last used ${ageAgo(c.lastUsedAt)}` : 'not used yet'}
                                <ScopeChip scopes={c.scopes} />
                            </div>
                            <button type="button" aria-label={`Remove ${rowLabel(c)}`} className={smallButtonClass} onClick={() => setRemoving(c)}>
                                Remove
                            </button>
                        </li>
                    ))}
                </ul>
            )}
            {removing && (
                <ConfirmDialog
                    title={removeTitle(removing)}
                    message={removeMessage(removing, connections ?? [])}
                    confirmLabel="Remove"
                    busy={removeBusy}
                    onConfirm={() => void confirmRemove()}
                    onClose={() => {
                        setRemoving(null);
                        setRemoveError(null);
                    }}
                >
                    {removeError && <Alert variant="error">{removeError}</Alert>}
                </ConfirmDialog>
            )}
        </section>
    );
}
