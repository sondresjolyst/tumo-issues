'use client';

import type { ReactNode } from 'react';
import { Toggle } from '@sjolystinnovation/app-kit/ui';
import type { InboxShow } from '@/services/types';
import { RepoMultiSelect, type RepoOption } from './RepoMultiSelect';

export interface InboxFiltersProps {
    repos: RepoOption[];
    reposLoading?: boolean;
    repoIds: number[];
    onRepoIds: (ids: number[]) => void;
    show: InboxShow;
    onShow: (show: InboxShow) => void;
    hideBots: boolean;
    onHideBots: (hide: boolean) => void;
    showTriaged: boolean;
    onShowTriaged: (show: boolean) => void;
    /** The bulk actions at the end of the row. */
    actions: ReactNode;
}

const SHOW_OPTIONS: { value: InboxShow; label: string }[] = [
    { value: 'all', label: 'Issues and comments' },
    { value: 'issues', label: 'Issues' },
    { value: 'comments', label: 'Comments' },
];

export function InboxFilters({
    repos,
    reposLoading,
    repoIds,
    onRepoIds,
    show,
    onShow,
    hideBots,
    onHideBots,
    showTriaged,
    onShowTriaged,
    actions,
}: InboxFiltersProps) {
    return (
        <div className="flex flex-wrap items-center gap-3">
            <RepoMultiSelect repos={repos} loading={reposLoading} selected={repoIds} onChange={onRepoIds} />
            <label className="flex items-center gap-2 text-sm text-gray-700">
                Show
                <select
                    value={show}
                    onChange={(e) => onShow(e.target.value as InboxShow)}
                    className="rounded-lg border border-gray-300 bg-white px-2.5 py-2 text-sm text-gray-900"
                >
                    {SHOW_OPTIONS.map((o) => (
                        <option key={o.value} value={o.value}>
                            {o.label}
                        </option>
                    ))}
                </select>
            </label>
            <Toggle label="Hide bots" checked={hideBots} onChange={onHideBots} className="text-sm font-normal text-gray-700" />
            <Toggle label="Show triaged" checked={showTriaged} onChange={onShowTriaged} className="text-sm font-normal text-gray-700" />
            <div className="ml-auto flex items-center gap-2">{actions}</div>
        </div>
    );
}
