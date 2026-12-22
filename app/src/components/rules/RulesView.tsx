'use client';

import { useEffect, useRef, useState } from 'react';
import { ConfirmDialog } from '@sjolystinnovation/app-kit/ui';
import { Alert } from '@sjolystinnovation/app-kit/ui';
import { primaryButtonClass } from '@/components/settings/classes';
import { actionErrorText } from '@/lib/actionErrors';
import { getColumns } from '@/services/board';
import { getLabels } from '@/services/labels';
import { getRepos } from '@/services/repos';
import { getRules, setRuleEnabled } from '@/services/rules';
import { useRunnerStatus } from '@/services/runnerStatus';
import { getSavedReplies } from '@/services/savedReplies';
import type { Rule } from '@/services/types';
import { PendingNotice } from './PendingNotice';
import { RuleEditor, type RuleOptions } from './RuleEditor';
import { RuleList } from './RuleList';
import { RuleRuns } from './RuleRuns';

// The API's order: built-in rules first, then by name.
const byOrder = (a: Rule, b: Rule) =>
    Number(b.isBuiltIn) - Number(a.isBuiltIn) || a.name.localeCompare(b.name, undefined, { sensitivity: 'base' }) || a.id - b.id;

const noOptions: RuleOptions = { repos: [], labels: [], columns: [], replies: [] };

/** The owner's rules: the list with switches, and the editor with recent runs for the picked rule. */
export function RulesView() {
    const [rules, setRules] = useState<Rule[] | null>(null);
    const [error, setError] = useState<string | null>(null);
    const [toggleError, setToggleError] = useState<string | null>(null);
    const [selected, setSelected] = useState<number | 'new' | null>(null);
    const [options, setOptions] = useState<RuleOptions>(noOptions);
    // Bumped by Cancel, so the editor starts over from the saved rule.
    const [resets, setResets] = useState(0);
    const [dirty, setDirty] = useState(false);
    // The rule or new form to open once unsaved changes are discarded.
    const [asking, setAsking] = useState<number | 'new' | null>(null);
    // Rules whose switch is being saved, so a second click cannot overtake the first.
    const [switching, setSwitching] = useState<ReadonlySet<number>>(new Set());
    const editorRef = useRef<HTMLElement>(null);
    const listRef = useRef<HTMLElement>(null);
    const { status } = useRunnerStatus();

    useEffect(() => {
        let active = true;
        getRules().then(
            (list) => {
                if (!active) return;
                setRules(list);
                setSelected((s) => s ?? list[0]?.id ?? null);
            },
            (err: unknown) => active && setError(err instanceof Error ? err.message : 'Could not load the rules.'),
        );
        // The editor's choices. A list that fails to load leaves its field empty, and saving still checks on the API.
        const settle = <T,>(p: Promise<T>, fallback: T) => p.catch(() => fallback);
        void Promise.all([
            settle(getRepos().then((r) => r.rows.map((row) => ({ value: row.id, label: row.name }))), []),
            settle(getLabels().then((groups) => groups.map((g) => g.name)), []),
            settle(getColumns(), []),
            settle(getSavedReplies(), []),
        ]).then(([repos, labels, columns, replies]) => active && setOptions({ repos, labels, columns, replies }));
        return () => {
            active = false;
        };
    }, []);

    const open = (next: number | 'new') => {
        setSelected(next);
        setDirty(false);
        // On a narrow screen the editor sits below the list, so it scrolls into view.
        requestAnimationFrame(() => {
            const editor = editorRef.current;
            const list = listRef.current;
            if (editor && list && editor.getBoundingClientRect().top >= list.getBoundingClientRect().bottom) editor.scrollIntoView?.({ block: 'start' });
        });
    };

    const pick = (next: number | 'new') => {
        if (next === selected) return;
        if (dirty) setAsking(next);
        else open(next);
    };

    const toggle = async (rule: Rule, enabled: boolean) => {
        if (switching.has(rule.id)) return;
        const flip = (on: boolean) => setRules((list) => list?.map((r) => (r.id === rule.id ? { ...r, enabled: on } : r)) ?? null);
        flip(enabled);
        setToggleError(null);
        setSwitching((s) => new Set(s).add(rule.id));
        try {
            await setRuleEnabled(rule.id, enabled);
        } catch (err) {
            flip(!enabled);
            setToggleError(actionErrorText(err, 'Could not switch the rule.'));
        } finally {
            setSwitching((s) => {
                const rest = new Set(s);
                rest.delete(rule.id);
                return rest;
            });
        }
    };

    const saved = (rule: Rule) => {
        setRules((list) => [...(list ?? []).filter((r) => r.id !== rule.id), rule].sort(byOrder));
        setSelected(rule.id);
    };

    const deleted = (id: number) => {
        const rest = (rules ?? []).filter((r) => r.id !== id);
        setRules(rest);
        setSelected(rest[0]?.id ?? null);
        setDirty(false);
    };

    const current = typeof selected === 'number' ? (rules?.find((r) => r.id === selected) ?? null) : null;
    const editing = selected === 'new' || current !== null;

    return (
        <div className="flex flex-wrap items-start gap-6">
            <section ref={listRef} aria-label="Rule list" className="flex min-w-0 flex-[1_1_340px] flex-col gap-4">
                <div className="flex items-center justify-between gap-3">
                    <h1 className="text-[28px] font-bold">Rules</h1>
                    <button type="button" onClick={() => pick('new')} className={primaryButtonClass}>
                        New rule
                    </button>
                </div>
                <PendingNotice waiting={status?.waitingForSignIn ?? 0} />
                {error && <Alert variant="error">{error}</Alert>}
                {toggleError && <Alert variant="error">{toggleError}</Alert>}
                {!rules && !error && <p className="text-sm text-gray-600">Loading...</p>}
                {rules && rules.length === 0 && (
                    <p className="rounded-xl border border-gray-200 bg-white px-4 py-6 text-sm text-gray-600">No rules yet.</p>
                )}
                {rules && rules.length > 0 && (
                    <RuleList rules={rules} selectedId={typeof selected === 'number' ? selected : null} onSelect={pick} onToggle={(r, on) => void toggle(r, on)}
                        switching={switching}
                    />
                )}
            </section>
            {editing && (
                <section
                    ref={editorRef}
                    aria-label={selected === 'new' ? 'New rule' : 'Edit rule'}
                    className="flex min-w-0 flex-[2_1_480px] scroll-mt-4 flex-col gap-6 rounded-xl border border-gray-200 bg-white p-6 max-[779px]:p-4"
                >
                    <RuleEditor
                        key={`${selected}-${resets}`}
                        rule={current}
                        options={options}
                        onSaved={saved}
                        onDeleted={deleted}
                        onCancel={() => {
                            setSelected(current?.id ?? rules?.[0]?.id ?? null);
                            setResets((n) => n + 1);
                        }}
                        onDirtyChange={setDirty}
                    />
                    {current && <RuleRuns key={current.id} ruleId={current.id} />}
                </section>
            )}
            {asking !== null && (
                <ConfirmDialog
                    title="Discard changes?"
                    message="The changes to this rule are not saved."
                    confirmLabel="Discard changes"
                    onConfirm={() => {
                        open(asking);
                        setAsking(null);
                    }}
                    onClose={() => setAsking(null)}
                />
            )}
        </div>
    );
}
