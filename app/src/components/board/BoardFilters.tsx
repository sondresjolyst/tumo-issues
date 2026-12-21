'use client';

import { useEffect, useRef, useState, type ReactNode } from 'react';
import { Toggle } from '@sjolystinnovation/app-kit/ui';
import { MultiSelect, type MultiSelectOption } from '@/components/MultiSelect';
import type { IssueFilters } from '@/lib/issueFilters';

/** How long the text box waits after the last key before it filters. */
export const SEARCH_DELAY_MS = 300;

export interface BoardFiltersProps {
    filters: IssueFilters;
    onChange: (filters: IssueFilters) => void;
    repos: MultiSelectOption<number>[];
    reposLoading: boolean;
    labels: MultiSelectOption<string>[];
    labelsLoading: boolean;
    /** More controls at the end of the row, such as the issue lists' State select. */
    children?: ReactNode;
}

export function BoardFilters({ filters, onChange, repos, reposLoading, labels, labelsLoading, children }: BoardFiltersProps) {
    const [text, setText] = useState(filters.q);
    // A q in the URL that the box did not type, as after Back, replaces the text.
    const [seenQ, setSeenQ] = useState(filters.q);
    if (filters.q !== seenQ) {
        setSeenQ(filters.q);
        if (text.trim() !== filters.q) setText(filters.q);
    }

    const latest = useRef({ filters, onChange });
    useEffect(() => {
        latest.current = { filters, onChange };
    });

    useEffect(() => {
        if (text.trim() === filters.q) return;
        const timer = setTimeout(() => latest.current.onChange({ ...latest.current.filters, q: text.trim() }), SEARCH_DELAY_MS);
        return () => clearTimeout(timer);
    }, [text, filters.q]);

    return (
        <div className="flex flex-wrap items-center gap-3">
            <MultiSelect
                label="Repos"
                noneText="All repos"
                options={repos}
                loading={reposLoading}
                selected={filters.repoIds}
                onChange={(repoIds) => onChange({ ...filters, repoIds })}
            />
            <MultiSelect
                label="Labels"
                noneText="Any label"
                options={labels}
                loading={labelsLoading}
                selected={filters.labels}
                onChange={(next) => onChange({ ...filters, labels: next })}
            />
            <input
                type="search"
                aria-label="Search issues"
                placeholder="Search title or #number"
                value={text}
                onChange={(e) => setText(e.target.value)}
                className="max-w-80 min-w-0 flex-[1_1_220px] rounded-lg border border-gray-300 bg-white px-3 py-2 text-sm"
            />
            <Toggle
                label="Hide bots"
                checked={filters.hideBots}
                onChange={(hideBots) => onChange({ ...filters, hideBots })}
                className="text-sm font-normal text-gray-700"
            />
            {children}
        </div>
    );
}
