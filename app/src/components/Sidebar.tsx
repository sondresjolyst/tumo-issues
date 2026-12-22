'use client';

import { useState } from 'react';
import Link from 'next/link';
import { usePathname, useRouter } from 'next/navigation';
import { formatBulkProgress } from '@/lib/bulkProgress';
import type { BulkRunSummary } from '@/services/types';

export interface SidebarProps {
    untriagedCount: number;
    login: string;
    avatarUrl?: string;
    monitorUrl?: string;
    waitingRuleActions?: number;
    bulkRuns?: BulkRunSummary[];
    onSignOut: () => void;
}

const itemClass = 'flex items-center justify-between rounded-lg px-3 py-2.5 text-sm';
const idleClass = `${itemClass} text-gray-700 hover:bg-gray-50`;
const currentClass = `${itemClass} bg-blue-50 font-semibold text-blue-700`;

/** The GitHub avatar at a fixed size, or the login's initials when there is no avatar or it fails to load. */
function Avatar({ login, avatarUrl }: { login: string; avatarUrl?: string }) {
    const [failedUrl, setFailedUrl] = useState<string>();
    if (avatarUrl && avatarUrl !== failedUrl) {
        return (
            // The avatar comes straight from GitHub at the size it is shown, so next/image adds nothing.
            // eslint-disable-next-line @next/next/no-img-element
            <img
                src={avatarUrl}
                alt=""
                width={32}
                height={32}
                onError={() => setFailedUrl(avatarUrl)}
                className="size-8 shrink-0 rounded-full bg-blue-100"
            />
        );
    }
    return (
        <div
            aria-hidden="true"
            className="flex size-8 shrink-0 items-center justify-center rounded-full bg-blue-100 text-[13px] font-semibold text-blue-900"
        >
            {login.slice(0, 2).toUpperCase()}
        </div>
    );
}

/** A search over every issue, which opens the issue list for the text. */
function IssueSearch() {
    const router = useRouter();
    const [text, setText] = useState('');
    return (
        <form
            role="search"
            aria-label="Search issues"
            onSubmit={(e) => {
                e.preventDefault();
                const q = text.trim();
                router.push(q ? `/issues?${new URLSearchParams({ q }).toString()}` : '/issues');
            }}
        >
            <input
                type="search"
                aria-label="Search text"
                placeholder="Search issues"
                value={text}
                onChange={(e) => setText(e.target.value)}
                className="w-full rounded-lg border border-gray-300 bg-white px-3 py-2 text-sm"
            />
        </form>
    );
}

export function Sidebar({ untriagedCount, login, avatarUrl, monitorUrl, waitingRuleActions = 0, bulkRuns = [], onSignOut }: SidebarProps) {
    const pathname = usePathname();
    const isCurrent = (href: string) => (href === '/' ? pathname === '/' : pathname === href || pathname.startsWith(`${href}/`));
    const linkProps = (href: string) => ({
        href,
        className: isCurrent(href) ? currentClass : idleClass,
        'aria-current': isCurrent(href) ? ('page' as const) : undefined,
    });

    return (
        <nav
            aria-label="Main"
            className="box-border flex w-full flex-col min-[780px]:w-[220px] min-[780px]:shrink-0 gap-6 border-b border-gray-200 min-[780px]:border-b-0 min-[780px]:border-r bg-white px-4 py-6 min-[780px]:sticky min-[780px]:top-0 min-[780px]:h-dvh min-[780px]:self-start min-[780px]:overflow-y-auto"
        >
            <div className="px-2 text-lg font-bold">Tumo Issues</div>
            <IssueSearch />
            <div className="flex flex-col gap-1">
                <Link {...linkProps('/')}>
                    Inbox
                    {untriagedCount > 0 && (
                        <span className="rounded-full bg-blue-700 px-2 py-px text-xs text-white">{untriagedCount}</span>
                    )}
                </Link>
                <Link {...linkProps('/board')}>Board</Link>
                <Link {...linkProps('/repos')}>Repos</Link>
                <Link {...linkProps('/labels')}>Labels</Link>
                <Link {...linkProps('/rules')}>
                    Rules
                    {waitingRuleActions > 0 && (
                        <span className="rounded-full bg-blue-700 px-2 py-px text-xs text-white">
                            <span className="sr-only">{waitingRuleActions} rule actions waiting</span>
                            <span aria-hidden="true">{waitingRuleActions}</span>
                        </span>
                    )}
                </Link>
                <Link {...linkProps('/settings')}>Settings</Link>
            </div>
            {monitorUrl && (
                <div className="flex flex-col gap-1 border-t border-gray-200 pt-4">
                    <div className="px-3 text-xs text-gray-600">Other tools</div>
                    <a href={monitorUrl} className={idleClass}>
                        Tumogroup monitor
                        <svg width="12" height="12" viewBox="0 0 12 12" fill="none" stroke="#4B5563" strokeWidth="1.6" strokeLinecap="round" aria-hidden="true">
                            <path d="M4 2h6v6M10 2L3 9" />
                        </svg>
                    </a>
                </div>
            )}
            <div aria-live="polite" className="mt-auto flex max-h-16 min-h-5 flex-col gap-1 overflow-y-auto px-2 text-xs text-gray-600">
                {bulkRuns.map((run) => (
                    <div key={run.id}>{formatBulkProgress(run)}</div>
                ))}
            </div>
            <div className="flex flex-col gap-1 pl-2 text-sm text-gray-700">
                <div className="flex min-w-0 items-center gap-2">
                    <Avatar login={login} avatarUrl={avatarUrl} />
                    <span className="truncate" title={login}>
                        {login}
                    </span>
                </div>
                <button
                    type="button"
                    onClick={onSignOut}
                    className="-ml-2 self-start rounded-lg px-2 py-1 text-sm whitespace-nowrap text-blue-700 hover:bg-blue-50"
                >
                    Sign out
                </button>
            </div>
        </nav>
    );
}
