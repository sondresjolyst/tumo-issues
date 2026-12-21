import { request } from '@sjolystinnovation/app-kit/api';
import api from '@/services/api';
import type { IssueLabel, RepoList, SyncStatusDto } from '@/services/types';

export const getRepos = (): Promise<RepoList> => request(() => api.get<RepoList>('/repos'), 'Could not load the repos.');

/** The repo's labels from GitHub. Any failure gives one message, the editor has nothing better to offer. */
export const getRepoLabels = (repoId: number): Promise<IssueLabel[]> =>
    api.get<IssueLabel[]>(`/repos/${repoId}/labels`).then(
        (response) => response.data,
        () => {
            throw new Error('Could not load the labels.');
        },
    );

export const getStatus = (): Promise<SyncStatusDto> =>
    request(() => api.get<SyncStatusDto>('/status'), 'Could not load the sync status.');
