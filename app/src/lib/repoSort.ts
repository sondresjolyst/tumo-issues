import type { RepoRow } from '@/services/types';

export const REPO_SORT_KEYS = ['name', 'open', 'untriaged', 'noReply', 'oldestOpen', 'lastActivity'] as const;
export type RepoSortKey = (typeof REPO_SORT_KEYS)[number];
export type SortDir = 'asc' | 'desc';
export interface RepoSort {
    /** A column, or `attention` for the default order, which no header shows as sorted. */
    key: RepoSortKey | 'attention';
    dir: SortDir;
}

/** Repos that need attention first: most untriaged, then most with no reply, then name. */
export const DEFAULT_REPO_SORT: RepoSort = { key: 'attention', dir: 'desc' };

/** The direction a column starts in: names A to Z, counts and ages largest first. */
export const firstDir = (key: RepoSortKey): SortDir => (key === 'name' ? 'asc' : 'desc');

const isKey = (value: string | null): value is RepoSortKey => REPO_SORT_KEYS.includes(value as RepoSortKey);

export function parseRepoSort(params: URLSearchParams): RepoSort {
    const key = params.get('sort');
    if (!isKey(key)) return DEFAULT_REPO_SORT;
    const dir = params.get('dir');
    return { key, dir: dir === 'asc' || dir === 'desc' ? dir : firstDir(key) };
}

/** The sort as URL query text, empty for the default order. */
export function repoSortQuery(sort: RepoSort): string {
    if (sort.key === 'attention') return '';
    return new URLSearchParams({ sort: sort.key, dir: sort.dir }).toString();
}

const valueOf = (row: RepoRow, key: RepoSortKey): string | number | null => {
    switch (key) {
        case 'name':
            return row.name;
        case 'open':
            return row.open;
        case 'untriaged':
            return row.untriaged;
        case 'noReply':
            return row.noReply;
        case 'oldestOpen':
            return row.oldestOpenDays;
        case 'lastActivity':
            return row.lastActivityAt ? Date.parse(row.lastActivityAt) : null;
    }
};

const byName = (a: RepoRow, b: RepoRow) => a.name.localeCompare(b.name, 'en', { sensitivity: 'base', numeric: true }) || a.id - b.id;

/** A sorted copy. Ties go by repo name A to Z, and repos with no value come last in both directions. */
export function sortRepos(rows: readonly RepoRow[], sort: RepoSort): RepoRow[] {
    if (sort.key === 'attention') {
        return [...rows].sort((a, b) => b.untriaged - a.untriaged || b.noReply - a.noReply || byName(a, b));
    }
    const key = sort.key;
    const sign = sort.dir === 'asc' ? 1 : -1;
    return [...rows].sort((a, b) => {
        if (key === 'name') return sign * byName(a, b);
        const x = valueOf(a, key);
        const y = valueOf(b, key);
        if (x === null || y === null) return x === y ? byName(a, b) : x === null ? 1 : -1;
        return sign * ((x as number) - (y as number)) || byName(a, b);
    });
}
