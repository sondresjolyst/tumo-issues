'use client';

import { MultiSelect } from '@/components/MultiSelect';

export interface RepoOption {
    id: number;
    name: string;
}

export interface RepoMultiSelectProps {
    repos: RepoOption[];
    /** True while the repo list loads. */
    loading?: boolean;
    selected: number[];
    onChange: (ids: number[]) => void;
}

/** The Repos filter. Nothing selected means all repos. */
export function RepoMultiSelect({ repos, loading, selected, onChange }: RepoMultiSelectProps) {
    return (
        <MultiSelect
            label="Repos"
            noneText="All repos"
            options={repos.map((r) => ({ value: r.id, label: r.name }))}
            loading={loading}
            selected={selected}
            onChange={onChange}
        />
    );
}
