import { issueFiltersToParams, parseIssueFilters } from '@/lib/issueFilters';

describe('issue filters', () => {
    it('filters round trip through the url', () => {
        const filters = { q: 'offline sensor', repoIds: [3, 1], labels: ['good first issue', 'a,b', 'bug'], hideBots: true };
        const params = issueFiltersToParams(filters, new URLSearchParams('issue=11&q=old'));
        // Through the address bar and back.
        const back = new URLSearchParams(params.toString());
        expect(parseIssueFilters(back, false)).toEqual(filters);
        // Other keys stay, such as the open issue.
        expect(back.get('issue')).toBe('11');

        const cleared = issueFiltersToParams({ q: '', repoIds: [], labels: [], hideBots: false }, back);
        expect(cleared.toString()).toBe('issue=11');

        // With no choice in the URL, the stored one holds. A choice in the URL beats it.
        expect(parseIssueFilters(new URLSearchParams(), true).hideBots).toBe(true);
        expect(parseIssueFilters(new URLSearchParams('hideBots=0'), true).hideBots).toBe(false);
        expect(parseIssueFilters(new URLSearchParams('hideBots=1'), false).hideBots).toBe(true);
    });
});
