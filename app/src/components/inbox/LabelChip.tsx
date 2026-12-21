import { labelStyle } from '@/lib/labelColor';
import type { IssueLabel } from '@/services/types';

export function LabelChip({ label, size = 'sm' }: { label: IssueLabel; size?: 'sm' | 'md' }) {
    return (
        <span style={labelStyle(label.color)} className={`rounded-full text-xs ${size === 'md' ? 'px-2.5 py-0.5' : 'px-2'}`}>
            {label.name}
        </span>
    );
}
