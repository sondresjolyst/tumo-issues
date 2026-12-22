import { DEFAULT_REPO_SORT, parseRepoSort, repoSortQuery, sortRepos } from '@/lib/repoSort';
import type { RepoRow } from '@/services/types';

const row = (id: number, name: string, over: Partial<RepoRow> = {}): RepoRow => ({
    id,
    name,
    private: false,
    open: 0,
    untriaged: 0,
    noReply: 0,
    oldestOpenNumber: null,
    oldestOpenDays: null,
    lastActivityAt: null,
    ...over,
});

const names = (rows: RepoRow[]) => rows.map((r) => r.name);

describe('parseRepoSort', () => {
    it('reads the column and direction from the URL', () => {
        expect(parseRepoSort(new URLSearchParams('sort=open&dir=desc'))).toEqual({
            key: 'open',
            dir: 'desc',
        });
        expect(parseRepoSort(new URLSearchParams('sort=lastActivity&dir=asc'))).toEqual({ key: 'lastActivity', dir: 'asc' });
    });

    it('falls back to repo name ascending for a missing or unknown value', () => {
        expect(parseRepoSort(new URLSearchParams())).toEqual(DEFAULT_REPO_SORT);
        expect(parseRepoSort(new URLSearchParams('sort=stars&dir=desc'))).toEqual(DEFAULT_REPO_SORT);
        expect(parseRepoSort(new URLSearchParams('sort=open&dir=sideways'))).toEqual({ key: 'open', dir: 'asc' });
    });

    it('round trips through the query and leaves the default out', () => {
        expect(repoSortQuery(DEFAULT_REPO_SORT)).toBe('');
        const sort = { key: 'noReply', dir: 'desc' } as const;
        expect(parseRepoSort(new URLSearchParams(repoSortQuery(sort)))).toEqual(sort);
    });
});

describe('sortRepos', () => {
    const rows = [
        row(1, 'garge-app', {
            open: 6,
            untriaged: 1,
            oldestOpenNumber: 9,
            oldestOpenDays: 41,
            lastActivityAt: '2026-12-21T10:00:00Z',
        }),
        row(2, 'Altinnendata', {
            open: 2,
            untriaged: 1,
            oldestOpenNumber: 3,
            oldestOpenDays: 5,
            lastActivityAt: '2026-12-21T11:00:00Z',
        }),
        row(3, 'nstuning', { open: 6, untriaged: 0 }),
        row(4, 'pyttogpanne', {
            open: 2,
            untriaged: 1,
            oldestOpenNumber: 1,
            oldestOpenDays: 90,
            lastActivityAt: '2026-12-01T00:00:00Z',
        }),
    ];

    it('sorts names without regard to case', () => {
        expect(names(sortRepos(rows, { key: 'name', dir: 'asc' }))).toEqual(['Altinnendata', 'garge-app', 'nstuning', 'pyttogpanne']);
        expect(names(sortRepos(rows, { key: 'name', dir: 'desc' }))).toEqual(['pyttogpanne', 'nstuning', 'garge-app', 'Altinnendata']);
    });

    it('keeps the given order for equal values in both directions', () => {
        expect(names(sortRepos(rows, { key: 'open', dir: 'desc' }))).toEqual(['garge-app', 'nstuning', 'Altinnendata', 'pyttogpanne']);
        expect(names(sortRepos(rows, { key: 'open', dir: 'asc' }))).toEqual(['Altinnendata', 'pyttogpanne', 'garge-app', 'nstuning']);
        expect(names(sortRepos(rows, { key: 'untriaged', dir: 'desc' }))).toEqual(['garge-app', 'Altinnendata', 'pyttogpanne', 'nstuning']);
    });

    it('puts repos with no value last in both directions', () => {
        expect(names(sortRepos(rows, { key: 'oldestOpen', dir: 'desc' }))).toEqual([
            'pyttogpanne',
            'garge-app',
            'Altinnendata',
            'nstuning',
        ]);
        expect(names(sortRepos(rows, { key: 'oldestOpen', dir: 'asc' }))).toEqual(['Altinnendata', 'garge-app', 'pyttogpanne', 'nstuning']);
        expect(names(sortRepos(rows, { key: 'lastActivity', dir: 'desc' }))).toEqual([
            'Altinnendata',
            'garge-app',
            'pyttogpanne',
            'nstuning',
        ]);
        expect(names(sortRepos(rows, { key: 'lastActivity', dir: 'asc' }))).toEqual([
            'pyttogpanne',
            'garge-app',
            'Altinnendata',
            'nstuning',
        ]);
    });

    it('leaves the input untouched', () => {
        const before = names(rows);
        sortRepos(rows, { key: 'open', dir: 'desc' });
        expect(names(rows)).toEqual(before);
    });
});
