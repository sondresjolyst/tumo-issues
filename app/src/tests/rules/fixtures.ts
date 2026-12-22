import type { Rule } from '@/services/types';
import { columns } from '../inbox/fixtures';

export const builtIn: Rule = {
    id: 1,
    name: 'Close when all linked PRs merge',
    enabled: true,
    isBuiltIn: true,
    trigger: 'PullRequestMerged',
    triggerLabel: null,
    conditions: { repositoryIds: [], author: null, labels: [], text: null },
    actions: [],
    runsLast7Days: 2,
};

export const customerRule: Rule = {
    id: 2,
    name: 'Label customer issues',
    enabled: true,
    isBuiltIn: false,
    trigger: 'IssueOpened',
    triggerLabel: null,
    conditions: { repositoryIds: [501], author: 'Person', labels: [], text: null },
    actions: [
        { kind: 'AddLabel', label: 'customer', columnId: null, savedReplyId: null },
        { kind: 'MoveToColumn', label: null, columnId: 1, savedReplyId: null },
    ],
    runsLast7Days: 5,
};

export const options = {
    repos: [
        { value: 501, label: 'alpha' },
        { value: 502, label: 'beta' },
    ],
    labels: ['bug', 'customer'],
    columns,
    replies: [{ id: 7, title: 'Thanks', body: 'Thanks for the report.', updatedAt: '2026-12-01T00:00:00Z' }],
};
