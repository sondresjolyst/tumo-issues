import { useId } from 'react';
import type { LinkedPullRequest } from '@/services/types';

const states = {
    open: { text: 'Open', className: 'border-green-200 bg-green-50 text-green-800' },
    merged: { text: 'Merged', className: 'border-violet-200 bg-violet-50 text-violet-800' },
    closed: { text: 'Closed', className: 'border-gray-200 bg-gray-100 text-gray-700' },
} as const;

/** The pull requests that close the issue. Renders nothing when there are none. */
export function LinkedPullRequests({ pullRequests }: { pullRequests: LinkedPullRequest[] }) {
    const headingId = useId();
    if (pullRequests.length === 0) return null;
    return (
        <section className="flex flex-col gap-2">
            <h3 id={headingId} className="text-[13px] font-semibold text-gray-700">
                Linked pull requests
            </h3>
            <ul aria-labelledby={headingId} className="flex flex-col gap-1.5">
                {pullRequests.map((pr) => {
                    const state = states[pr.state];
                    return (
                        <li key={pr.number} className="flex items-baseline gap-2 text-sm">
                            <span className="text-gray-600">#{pr.number}</span>
                            <a
                                href={pr.htmlUrl}
                                target="_blank"
                                rel="noopener noreferrer"
                                className="min-w-0 flex-1 text-blue-800 wrap-anywhere underline hover:text-blue-900 focus-visible:outline-2 focus-visible:outline-blue-700"
                            >
                                {pr.title}
                            </a>
                            <span className={`shrink-0 rounded-full border px-2 text-xs ${state.className}`}>{state.text}</span>
                        </li>
                    );
                })}
            </ul>
        </section>
    );
}
