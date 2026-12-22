import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { SavedReplySettings } from '@/components/settings/SavedReplySettings';
import { createSavedReply, deleteSavedReply, getSavedReplies, updateSavedReply } from '@/services/savedReplies';
import type { SavedReply } from '@/services/types';
import { coded } from '../inbox/fixtures';
import { stubDialog } from './dialog';

vi.mock('@/services/savedReplies', () => ({
    getSavedReplies: vi.fn(),
    createSavedReply: vi.fn(),
    updateSavedReply: vi.fn(),
    deleteSavedReply: vi.fn(),
}));
vi.mock('@/services/rules', async (original) => ({ ...(await original<typeof import('@/services/rules')>()), getRules: vi.fn().mockResolvedValue([]) }));

const reply = (id: number, title: string, body: string): SavedReply => ({ id, title, body, updatedAt: '2026-12-20T10:00:00Z' });

describe('SavedReplySettings', () => {
    beforeAll(stubDialog);

    beforeEach(() => {
        vi.mocked(getSavedReplies).mockReset().mockResolvedValue([]);
        vi.mocked(createSavedReply).mockReset();
        vi.mocked(updateSavedReply).mockReset();
        vi.mocked(deleteSavedReply).mockReset();
    });

    it('saved reply is created, edited and deleted', async () => {
        const user = userEvent.setup();
        vi.mocked(createSavedReply).mockResolvedValue(reply(7, 'Thanks', 'Hi.\nSoon.'));
        vi.mocked(updateSavedReply).mockResolvedValue(reply(7, 'Thanks a lot', 'Hi.\nSoon.'));
        vi.mocked(deleteSavedReply).mockResolvedValue(undefined);
        render(<SavedReplySettings />);

        await user.click(await screen.findByRole('button', { name: 'New saved reply' }));
        await user.type(screen.getByRole('textbox', { name: 'Title' }), '  Thanks ');
        await user.type(screen.getByRole('textbox', { name: 'Reply in Markdown' }), 'Hi.{Enter}Soon.');
        await user.click(screen.getByRole('button', { name: 'Save' }));
        expect(createSavedReply).toHaveBeenCalledWith({ title: 'Thanks', body: 'Hi.\nSoon.' });

        const created = await screen.findByRole('listitem', { name: 'Thanks' });
        expect(created).toHaveTextContent('Hi.');
        expect(created).not.toHaveTextContent('Soon.');

        await user.click(within(created).getByRole('button', { name: 'Edit' }));
        const title = screen.getByRole('textbox', { name: 'Title' });
        expect(title).toHaveValue('Thanks');
        await user.type(title, ' a lot');
        await user.click(screen.getByRole('button', { name: 'Save' }));
        expect(updateSavedReply).toHaveBeenCalledWith(7, { title: 'Thanks a lot', body: 'Hi.\nSoon.' });

        await user.click(within(await screen.findByRole('listitem', { name: 'Thanks a lot' })).getByRole('button', { name: 'Delete' }));
        const dialog = screen.getByRole('dialog', { name: 'Delete Thanks a lot?' });
        await user.click(within(dialog).getByRole('button', { name: 'Delete' }));
        expect(deleteSavedReply).toHaveBeenCalledWith(7);
        expect(await screen.findByText('No saved replies yet.')).toBeVisible();
    });

    it('a taken title shows the reason under the field', async () => {
        const user = userEvent.setup();
        vi.mocked(createSavedReply).mockRejectedValue(coded('savedReplyTitleTaken'));
        render(<SavedReplySettings />);

        await user.click(await screen.findByRole('button', { name: 'New saved reply' }));
        const title = screen.getByRole('textbox', { name: 'Title' });
        await user.type(title, 'Thanks');
        await user.type(screen.getByRole('textbox', { name: 'Reply in Markdown' }), 'Body');
        await user.click(screen.getByRole('button', { name: 'Save' }));

        expect(await screen.findByText('Another saved reply has that title.')).toBeVisible();
        expect(title).toHaveAccessibleDescription('Another saved reply has that title.');
    });
});
