'use client';

import { Toggle } from '@sjolystinnovation/app-kit/ui';
import type { Rule } from '@/services/types';

const times = (n: number) => `${n} ${n === 1 ? 'time' : 'times'}`;

/** "Built in · ran 2 times this week", "Ran 5 times this week" or "Off". */
export function ruleLine(rule: Rule): string {
    if (!rule.enabled) return rule.isBuiltIn ? 'Built in · off' : 'Off';
    return rule.isBuiltIn ? `Built in · ran ${times(rule.runsLast7Days)} this week` : `Ran ${times(rule.runsLast7Days)} this week`;
}

interface RuleListProps {
    rules: Rule[];
    selectedId: number | null;
    onSelect: (id: number) => void;
    onToggle: (rule: Rule, enabled: boolean) => void;
    /** Rules whose switch is being saved. Their switch waits for the answer. */
    switching: ReadonlySet<number>;
}

/** One row per rule, with its switch. */
export function RuleList({ rules, selectedId, onSelect, onToggle, switching }: RuleListProps) {
    return (
        <ul aria-label="Rules" className="overflow-hidden rounded-xl border border-gray-200 bg-white">
            {rules.map((rule) => {
                const selected = rule.id === selectedId;
                return (
                    <li
                        key={rule.id}
                        className={`flex items-center gap-3 border-b border-gray-200 px-4 py-3.5 last:border-b-0 ${selected ? 'bg-blue-50 shadow-[inset_3px_0_0_#1D4ED8]' : ''}`}
                    >
                        <button type="button" aria-current={selected ? 'true' : undefined} onClick={() => onSelect(rule.id)} className="min-w-0 flex-1 text-left">
                            <span className={`block text-sm font-semibold wrap-anywhere ${rule.enabled ? 'text-gray-900' : 'text-gray-700'}`}>{rule.name}</span>
                            <span className="mt-0.5 block text-xs text-gray-600">{ruleLine(rule)}</span>
                        </button>
                        <Toggle aria-label={rule.name} checked={rule.enabled} disabled={switching.has(rule.id)} onChange={(on) => onToggle(rule, on)} />
                    </li>
                );
            })}
        </ul>
    );
}
