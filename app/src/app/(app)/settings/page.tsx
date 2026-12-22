import { BotSettings } from '@/components/settings/BotSettings';
import { ColumnSettings } from '@/components/settings/ColumnSettings';
import { McpSettings } from '@/components/settings/McpSettings';
import { SavedReplySettings } from '@/components/settings/SavedReplySettings';

export default function SettingsPage() {
    return (
        <div className="flex max-w-3xl flex-col gap-8">
            <h1 className="text-[28px] font-bold">Settings</h1>
            <ColumnSettings />
            <SavedReplySettings />
            <BotSettings />
            <McpSettings />
        </div>
    );
}
