'use client';

import { shortAge } from '@/lib/time';
import type { InboxItem } from '@/services/types';
import { LabelChip } from './LabelChip';

export interface InboxListProps {
    items: InboxItem[];
    selected: ReadonlySet<number>;
    onSelect: (ids: number[], checked: boolean) => void;
    openIssueId: number | null;
    onOpen: (item: InboxItem) => void;
    /** Keeps each row's button so focus can go back to it when the panel closes. */
    rowRef: (entryId: number, button: HTMLButtonElement | null) => void;
}

const badge = 'rounded-full px-2';

function Badges({ item }: { item: InboxItem }) {
    return (
        <>
            {item.actorIsBot && <span className={`${badge} bg-gray-100 text-gray-700`}>bot</span>}
            {item.actorIsFirstTime && !item.actorIsBot && (
                <span className={`${badge} border border-amber-300 bg-amber-50 text-amber-800`}>
                    {item.kind === 'IssueOpened' ? 'first issue' : 'first comment'}
                </span>
            )}
        </>
    );
}

export function InboxList({ items, selected, onSelect, openIssueId, onOpen, rowRef }: InboxListProps) {
    const allSelected = items.length > 0 && items.every((i) => selected.has(i.id));

    return (
        <div className="overflow-hidden rounded-xl border border-gray-200 bg-white">
            <label className="flex items-center gap-3 border-b border-gray-200 px-4 py-2.5 text-[13px] text-gray-600">
                <input
                    type="checkbox"
                    className="size-4"
                    checked={allSelected}
                    onChange={(e) => onSelect(items.map((i) => i.id), e.target.checked)}
                />
                Select all on this page
            </label>
            <ul aria-label="Inbox items">
                {items.map((item) => {
                    const open = item.issueId === openIssueId;
                    const name = `${item.repoName} #${item.number}`;
                    return (
                        <li
                            key={item.id}
                            className={`flex items-start gap-3 border-b border-gray-200 px-4 py-3.5 last:border-b-0 ${open ? 'bg-blue-50 shadow-[inset_3px_0_0_#1D4ED8]' : ''}`}
                        >
                            <input
                                type="checkbox"
                                aria-label={`Select ${name}`}
                                className="mt-[3px] size-4 shrink-0"
                                checked={selected.has(item.id)}
                                onChange={(e) => onSelect([item.id], e.target.checked)}
                            />
                            <button
                                ref={(el) => rowRef(item.id, el)}
                                type="button"
                                aria-current={open ? 'true' : undefined}
                                onClick={() => onOpen(item)}
                                className="flex min-w-0 flex-1 items-start gap-3 text-left"
                            >
                                <span className="flex min-w-0 flex-1 flex-col gap-1">
                                    <span className="text-xs text-gray-600">
                                        {name} · {item.kind === 'IssueOpened' ? 'new issue' : 'new comment'}
                                        {item.triaged && ' · triaged'}
                                    </span>
                                    <span className={`text-[15px] wrap-anywhere ${item.triaged ? 'font-medium text-gray-600' : 'font-semibold text-gray-900'}`}>
                                        {item.title}
                                    </span>
                                    {item.kind === 'CommentCreated' && item.excerpt ? (
                                        <span className="flex min-w-0 items-center gap-1.5 text-[13px] text-gray-700">
                                            <span className="truncate">
                                                {item.actorLogin}: {item.excerpt}
                                            </span>
                                            <span className="flex shrink-0 gap-1.5 text-xs">
                                                <Badges item={item} />
                                            </span>
                                        </span>
                                    ) : (
                                        <span className="flex flex-wrap items-center gap-1.5 text-xs text-gray-600">
                                            {item.actorLogin}
                                            <Badges item={item} />
                                            {item.labels.map((l) => (
                                                <LabelChip key={l.name} label={l} />
                                            ))}
                                        </span>
                                    )}
                                </span>
                                <span className="text-xs whitespace-nowrap text-gray-600">{shortAge(item.occurredAt)}</span>
                            </button>
                        </li>
                    );
                })}
            </ul>
        </div>
    );
}
