import type { RepoRow } from '@/services/types';

export const REPO_SORT_KEYS = ['name', 'open', 'untriaged', 'noReply', 'oldestOpen', 'lastActivity'] as const;
export type RepoSortKey = (typeof REPO_SORT_KEYS)[number];
export type SortDir = 'asc' | 'desc';
export interface RepoSort {
    key: RepoSortKey;
    dir: SortDir;
}

/** Repo name A to Z, the order the API gives. */
export const DEFAULT_REPO_SORT: RepoSort = { key: 'name', dir: 'asc' };

/** The direction a column starts in: names A to Z, counts and ages largest first. */
export const firstDir = (key: RepoSortKey): SortDir => (key === 'name' ? 'asc' : 'desc');

const isKey = (value: string | null): value is RepoSortKey => REPO_SORT_KEYS.includes(value as RepoSortKey);

export function parseRepoSort(params: URLSearchParams): RepoSort {
    const key = params.get('sort');
    if (!isKey(key)) return DEFAULT_REPO_SORT;
    return { key, dir: params.get('dir') === 'desc' ? 'desc' : 'asc' };
}

/** The sort as URL query text, empty for the default sort. */
export function repoSortQuery(sort: RepoSort): string {
    if (sort.key === DEFAULT_REPO_SORT.key && sort.dir === DEFAULT_REPO_SORT.dir) return '';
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

/** A sorted copy. Equal values keep their given order, and repos with no value come last in both directions. */
export function sortRepos(rows: readonly RepoRow[], sort: RepoSort): RepoRow[] {
    const sign = sort.dir === 'asc' ? 1 : -1;
    return [...rows].sort((a, b) => {
        const x = valueOf(a, sort.key);
        const y = valueOf(b, sort.key);
        if (x === null || y === null) return x === y ? 0 : x === null ? 1 : -1;
        const order =
            typeof x === 'string' && typeof y === 'string'
                ? x.localeCompare(y, 'en', { sensitivity: 'base', numeric: true })
                : (x as number) - (y as number);
        return sign * order;
    });
}
