/** The filters the Board and the issue lists share. They live in the URL. */
export interface IssueFilters {
    q: string;
    repoIds: number[];
    labels: string[];
    hideBots: boolean;
}

const parseIds = (text: string | null): number[] =>
    (text ?? '')
        .split(',')
        .map((s) => Number(s))
        .filter((n) => Number.isSafeInteger(n) && n > 0);

// Each name is encoded on its own, so a comma inside a label name survives the comma between names.
const parseLabels = (text: string | null): string[] =>
    (text ?? '')
        .split(',')
        .filter((s) => s !== '')
        .map((s) => {
            try {
                return decodeURIComponent(s);
            } catch {
                return s;
            }
        });

/** Reads the filters from the URL. With no hide bots choice in the URL, the stored one holds. */
export function parseIssueFilters(params: URLSearchParams, storedHideBots: boolean): IssueFilters {
    const hideBots = params.get('hideBots');
    return {
        q: params.get('q') ?? '',
        repoIds: parseIds(params.get('repos')),
        labels: parseLabels(params.get('labels')),
        hideBots: hideBots === null ? storedHideBots : hideBots === '1',
    };
}

/** The URL for the filters, keeping every other key of the base, such as the open issue. */
export function issueFiltersToParams(filters: IssueFilters, base: URLSearchParams): URLSearchParams {
    const next = new URLSearchParams(base.toString());
    const put = (key: string, value: string) => (value ? next.set(key, value) : next.delete(key));
    put('q', filters.q.trim());
    put('repos', filters.repoIds.join(','));
    put('labels', filters.labels.map(encodeURIComponent).join(','));
    put('hideBots', filters.hideBots ? '1' : '');
    return next;
}

/** The API query for the filters. Lists repeat their key, one value each, so a comma in a label name stays in it. */
export function issueFiltersToQuery(filters: IssueFilters): URLSearchParams {
    const query = new URLSearchParams();
    for (const id of filters.repoIds) query.append('repoIds', String(id));
    for (const label of filters.labels) query.append('labels', label);
    if (filters.q.trim()) query.set('q', filters.q.trim());
    if (filters.hideBots) query.set('hideBots', 'true');
    return query;
}
