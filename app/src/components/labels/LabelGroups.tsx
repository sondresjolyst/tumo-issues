'use client';

import { useEffect, useState } from 'react';
import Link from 'next/link';
import { Alert } from '@sjolystinnovation/app-kit/ui';
import { issueFiltersToParams } from '@/lib/issueFilters';
import { labelStyle } from '@/lib/labelColor';
import { getLabels } from '@/services/labels';
import type { LabelGroup } from '@/services/types';

const listHref = (name: string) =>
    `/issues?${issueFiltersToParams({ q: '', repoIds: [], labels: [name], hideBots: false }, new URLSearchParams()).toString()}`;

/** Every label on open issues, grouped by name across repos. Each row opens the issue list for that label. */
export function LabelGroups() {
    const [groups, setGroups] = useState<LabelGroup[] | null>(null);
    const [error, setError] = useState<string | null>(null);

    useEffect(() => {
        let active = true;
        getLabels().then(
            (list) => active && setGroups(list),
            (err: unknown) => active && setError(err instanceof Error ? err.message : 'Could not load the labels.'),
        );
        return () => {
            active = false;
        };
    }, []);

    return (
        <div className="flex flex-col gap-5">
            <h1 className="text-[28px] font-bold">Labels</h1>
            {error && <Alert variant="error">{error}</Alert>}
            {!groups && !error && <p className="text-sm text-gray-600">Loading...</p>}
            {groups && groups.length === 0 && (
                <p className="rounded-xl border border-gray-200 bg-white px-4 py-6 text-sm text-gray-600">No open issues have labels.</p>
            )}
            {groups && groups.length > 0 && (
                <ul aria-label="Labels" className="overflow-hidden rounded-xl border border-gray-200 bg-white">
                    {groups.map((g) => (
                        <li key={g.name} className="border-b border-gray-100 last:border-b-0">
                            <Link
                                href={listHref(g.name)}
                                className="flex flex-wrap items-center gap-x-4 gap-y-1 px-4 py-3 text-sm hover:bg-gray-50"
                            >
                                <span className="flex min-w-0 flex-[1_1_200px] items-center gap-2.5">
                                    <span aria-hidden="true" style={labelStyle(g.color)} className="size-3.5 shrink-0 rounded-full" />
                                    <span className="font-semibold wrap-anywhere text-gray-900">{g.name}</span>
                                </span>
                                <span className="text-gray-700">{g.open} open</span>
                                <span className="text-gray-600">
                                    in {g.repos} {g.repos === 1 ? 'repo' : 'repos'}
                                </span>
                            </Link>
                        </li>
                    ))}
                </ul>
            )}
        </div>
    );
}
