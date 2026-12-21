import Link from 'next/link';
import { ageAgo } from '@/lib/time';
import type { RepoRow } from '@/services/types';

const th = 'border-b border-gray-200 px-4 py-3 text-xs font-semibold';
const td = 'border-b border-gray-100 px-4 py-3';

const days = (n: number) => `${n} ${n === 1 ? 'day' : 'days'}`;

export function RepoTable({ rows, now }: { rows: RepoRow[]; now: number }) {
    return (
        <div className="overflow-x-auto rounded-xl border border-gray-200 bg-white">
            <table className="w-full min-w-[760px] border-collapse text-sm">
                <thead>
                    <tr className="text-left text-gray-600">
                        <th scope="col" className={th}>
                            Repo
                        </th>
                        <th scope="col" className={`${th} text-right`}>
                            Open
                        </th>
                        <th scope="col" className={`${th} text-right`}>
                            Untriaged
                        </th>
                        <th scope="col" className={`${th} text-right`}>
                            No reply
                        </th>
                        <th scope="col" className={th}>
                            Oldest open
                        </th>
                        <th scope="col" className={th}>
                            Last activity
                        </th>
                    </tr>
                </thead>
                <tbody>
                    {rows.map((r) => (
                        <tr key={r.id}>
                            <td className={td}>
                                <Link href={`/issues?repos=${r.id}`} className="font-semibold text-blue-700 hover:text-blue-900">
                                    {r.name}
                                </Link>{' '}
                                <span className="text-xs text-gray-600">{r.private ? 'private' : 'public'}</span>
                            </td>
                            <td className={`${td} text-right`}>{r.open}</td>
                            <td className={`${td} text-right ${r.untriaged > 0 ? 'font-semibold text-blue-700' : ''}`}>{r.untriaged}</td>
                            <td className={`${td} text-right ${r.noReply > 0 ? 'font-semibold text-amber-700' : ''}`}>{r.noReply}</td>
                            <td className={`${td} text-gray-700`}>
                                {r.oldestOpenNumber !== null && r.oldestOpenDays !== null
                                    ? `#${r.oldestOpenNumber} · ${days(r.oldestOpenDays)}`
                                    : 'None'}
                            </td>
                            <td className={`${td} text-gray-700`}>{r.lastActivityAt ? ageAgo(r.lastActivityAt, now) : 'None'}</td>
                        </tr>
                    ))}
                </tbody>
            </table>
        </div>
    );
}
