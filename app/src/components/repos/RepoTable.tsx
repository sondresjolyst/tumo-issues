import { useMemo } from 'react';
import Link from 'next/link';
import { ageAgo } from '@/lib/time';
import { firstDir, sortRepos, type RepoSort, type RepoSortKey } from '@/lib/repoSort';
import type { RepoRow } from '@/services/types';

const th = 'border-b border-gray-200 px-4 py-3 text-xs font-semibold';
const td = 'border-b border-gray-100 px-4 py-3';

const days = (n: number) => `${n} ${n === 1 ? 'day' : 'days'}`;

interface Column {
    key: RepoSortKey;
    label: string;
    numeric?: boolean;
}

const COLUMNS: Column[] = [
    { key: 'name', label: 'Repo' },
    { key: 'open', label: 'Open', numeric: true },
    { key: 'untriaged', label: 'Untriaged', numeric: true },
    { key: 'noReply', label: 'No reply', numeric: true },
    { key: 'oldestOpen', label: 'Oldest open' },
    { key: 'lastActivity', label: 'Last activity' },
];

/** A column header that sorts by its column. The arrow keeps its space when hidden, so nothing moves. */
function SortHeader({ column, sort, onSort }: { column: Column; sort: RepoSort; onSort: (sort: RepoSort) => void }) {
    const active = sort.key === column.key;
    const next: RepoSort = active
        ? { key: column.key, dir: sort.dir === 'asc' ? 'desc' : 'asc' }
        : { key: column.key, dir: firstDir(column.key) };
    const arrow = (
        <svg
            width="10"
            height="10"
            viewBox="0 0 10 10"
            aria-hidden="true"
            className={`shrink-0 ${active ? '' : 'invisible'} ${active && sort.dir === 'desc' ? 'rotate-180' : ''}`}
        >
            <path d="M5 2l4 6H1z" fill="currentColor" />
        </svg>
    );
    return (
        <th
            scope="col"
            aria-sort={active ? (sort.dir === 'asc' ? 'ascending' : 'descending') : undefined}
            className={`${th} ${column.numeric ? 'text-right' : ''}`}
        >
            <button
                type="button"
                onClick={() => onSort(next)}
                className={`-mx-1 inline-flex items-center gap-1 rounded px-1 py-0.5 font-semibold hover:bg-gray-100 hover:text-gray-900 ${active ? 'text-gray-900' : ''}`}
            >
                {column.numeric && arrow}
                {column.label}
                {!column.numeric && arrow}
            </button>
        </th>
    );
}

export function RepoTable({ rows, now, sort, onSort }: { rows: RepoRow[]; now: number; sort: RepoSort; onSort: (sort: RepoSort) => void }) {
    const sorted = useMemo(() => sortRepos(rows, sort), [rows, sort]);
    return (
        <div className="overflow-x-auto rounded-xl border border-gray-200 bg-white">
            <table className="w-full min-w-[760px] border-collapse text-sm">
                <thead>
                    <tr className="text-left text-gray-600">
                        {COLUMNS.map((c) => (
                            <SortHeader key={c.key} column={c} sort={sort} onSort={onSort} />
                        ))}
                    </tr>
                </thead>
                <tbody>
                    {sorted.map((r) => (
                        <tr key={r.id}>
                            <td className={td}>
                                <Link href={`/issues?repos=${r.id}`} className="font-semibold text-blue-700 hover:text-blue-900">
                                    {r.name}
                                </Link>{' '}
                                <span className="text-xs text-gray-600">{r.private ? 'private' : 'public'}</span>
                            </td>
                            <td className={`${td} text-right`}>{r.open}</td>
                            <td className={`${td} text-right ${r.untriaged > 0 ? 'font-semibold text-blue-700' : ''}`}>{r.untriaged}</td>
                            <td className={`${td} text-right ${r.noReply > 0 ? 'font-semibold text-amber-700' : ''}`}>{r.noReply}</td>
                            <td className={`${td} text-gray-700`}>
                                {r.oldestOpenNumber !== null && r.oldestOpenDays !== null
                                    ? `#${r.oldestOpenNumber} · ${days(r.oldestOpenDays)}`
                                    : 'None'}
                            </td>
                            <td className={`${td} text-gray-700`}>{r.lastActivityAt ? ageAgo(r.lastActivityAt, now) : 'None'}</td>
                        </tr>
                    ))}
                </tbody>
            </table>
        </div>
    );
}
