'use client';

import { LabelChip } from '@/components/inbox/LabelChip';
import { shortAge } from '@/lib/time';
import type { BoardColumn, IssueRow } from '@/services/types';

export interface IssueTableProps {
    rows: IssueRow[];
    columns: BoardColumn[];
    selected: ReadonlySet<number>;
    onSelect: (ids: number[], checked: boolean) => void;
    openIssueId: number | null;
    onOpen: (row: IssueRow) => void;
    /** Keeps each title button so focus can go back to it when the panel closes. */
    titleRef: (issueId: number, button: HTMLButtonElement | null) => void;
}

const th = 'border-b border-gray-200 px-3 py-2.5 text-xs font-semibold';
const td = 'border-b border-gray-100 px-3 py-3 align-top';

export const rowName = (row: IssueRow) => `${row.repoName} #${row.number}`;

export function IssueTable({ rows, columns, selected, onSelect, openIssueId, onOpen, titleRef }: IssueTableProps) {
    const allSelected = rows.length > 0 && rows.every((r) => selected.has(r.id));
    // An issue with no plan sits in the Inbox role column.
    const inbox = columns.find((c) => c.role === 'Inbox');
    const columnName = (id: number | null) => (id === null ? inbox : columns.find((c) => c.id === id))?.name ?? '';

    return (
        <div className="relative overflow-x-auto rounded-xl border border-gray-200 bg-white">
            <table className="w-full min-w-[720px] border-collapse text-sm">
                <thead>
                    <tr className="text-left text-gray-600">
                        <th scope="col" className={`${th} w-10`}>
                            <input
                                type="checkbox"
                                aria-label="Select all on this page"
                                className="size-4 align-middle"
                                checked={allSelected}
                                onChange={(e) => onSelect(rows.map((r) => r.id), e.target.checked)}
                            />
                        </th>
                        <th scope="col" className={th}>
                            Issue
                        </th>
                        <th scope="col" className={th}>
                            Title
                        </th>
                        <th scope="col" className={th}>
                            Labels
                        </th>
                        <th scope="col" className={th}>
                            Column
                        </th>
                        <th scope="col" className={th}>
                            <span className="sr-only">Untriaged</span>
                        </th>
                        <th scope="col" className={th}>
                            Updated
                        </th>
                    </tr>
                </thead>
                <tbody>
                    {rows.map((row) => {
                        const open = row.id === openIssueId;
                        const name = rowName(row);
                        return (
                            // A click anywhere on the row opens the issue, as on the inbox. The title button is the keyboard's way in,
                            // and the checkbox only selects.
                            <tr
                                key={row.id}
                                data-opens-issue=""
                                onClick={(e) => {
                                    if ((e.target as Element).closest('button, input, a, label, [data-select-cell]')) return;
                                    // Releasing a text selection is no click on the row.
                                    if (window.getSelection()?.isCollapsed === false) return;
                                    onOpen(row);
                                }}
                                className={`cursor-pointer ${open ? 'bg-blue-50 shadow-[inset_3px_0_0_#1D4ED8]' : ''}`}
                            >
                                <td className={td} data-select-cell="">
                                    <input
                                        type="checkbox"
                                        aria-label={`Select ${name}`}
                                        className="mt-0.5 size-4"
                                        checked={selected.has(row.id)}
                                        onChange={(e) => onSelect([row.id], e.target.checked)}
                                    />
                                </td>
                                <td className={`${td} whitespace-nowrap text-gray-600`}>
                                    {name}
                                    {row.state === 'Closed' && <span className="ml-1.5 rounded-full bg-gray-100 px-2 text-xs text-gray-700">Closed</span>}
                                </td>
                                <td className={td}>
                                    <button
                                        ref={(el) => titleRef(row.id, el)}
                                        type="button"
                                        aria-current={open ? 'true' : undefined}
                                        onClick={() => onOpen(row)}
                                        className="text-left font-semibold wrap-anywhere text-gray-900 hover:text-blue-700"
                                    >
                                        {row.title}
                                    </button>
                                </td>
                                <td className={td}>
                                    <span className="flex flex-wrap gap-1">
                                        {row.labels.map((l) => (
                                            <LabelChip key={l.name} label={l} />
                                        ))}
                                    </span>
                                </td>
                                <td className={`${td} whitespace-nowrap text-gray-700`}>{columnName(row.columnId)}</td>
                                <td className={td}>
                                    {row.untriaged > 0 && (
                                        <span className="mt-1.5 block size-2 rounded-full bg-blue-700" title="Untriaged">
                                            <span className="sr-only">Untriaged</span>
                                        </span>
                                    )}
                                </td>
                                <td className={`${td} whitespace-nowrap text-gray-600`}>{shortAge(row.updatedAt)}</td>
                            </tr>
                        );
                    })}
                </tbody>
            </table>
        </div>
    );
}
