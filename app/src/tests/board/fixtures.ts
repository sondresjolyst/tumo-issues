import type { Board, BoardCard } from '@/services/types';
import { columns } from '../inbox/fixtures';

export const card = (issueId: number, over: Partial<BoardCard> = {}): BoardCard => ({
    issueId,
    repositoryId: 1,
    repoName: 'garge-app',
    number: issueId + 200,
    title: `Issue ${issueId}`,
    state: 'Open',
    priority: 'Normal',
    labels: [],
    authorLogin: 'kari-n',
    authorIsBot: false,
    rank: `a${issueId}`,
    ...over,
});

/** The default columns, Inbox, Next, Doing and Done, holding the given cards. */
export const board = (lanes: BoardCard[][]): Board => ({
    columns: columns.map((c, i) => ({ id: c.id, name: c.name, role: c.role, total: lanes[i]?.length ?? 0, cards: lanes[i] ?? [] })),
    openCount: lanes.flat().filter((c) => c.state === 'Open').length,
    repoCount: new Set(lanes.flat().map((c) => c.repositoryId)).size,
});
