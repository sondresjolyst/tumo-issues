import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { BotSettings } from '@/components/settings/BotSettings';
import { getBots, setBotHidden } from '@/services/bots';
import { coded } from '../inbox/fixtures';

vi.mock('@/services/bots', () => ({ getBots: vi.fn(), setBotHidden: vi.fn() }));

const twoDaysAgo = () => new Date(Date.now() - 2 * 24 * 3_600_000 - 60_000).toISOString();

describe('BotSettings', () => {
    beforeEach(() => {
        vi.mocked(getBots).mockReset().mockResolvedValue([{ id: 9, login: 'renovate[bot]', hidden: false, lastSeenAt: twoDaysAgo() }]);
        vi.mocked(setBotHidden).mockReset();
    });

    it('hiding a bot calls the api and keeps the switch on', async () => {
        const user = userEvent.setup();
        vi.mocked(setBotHidden).mockResolvedValue(undefined);
        render(<BotSettings />);
        const row = await screen.findByRole('listitem', { name: 'renovate[bot]' });
        expect(row).toHaveTextContent('Last seen 2 days ago');

        const toggle = within(row).getByRole('switch', { name: 'Hide' });
        await user.click(toggle);
        expect(setBotHidden).toHaveBeenCalledWith(9, true);
        expect(toggle).toHaveAttribute('aria-checked', 'true');
        expect(toggle).toBeEnabled();
    });

    it('a failed hide turns the switch back off and says so', async () => {
        const user = userEvent.setup();
        vi.mocked(setBotHidden).mockRejectedValue(coded('unknown', 'Could not hide the bot.'));
        render(<BotSettings />);
        const toggle = within(await screen.findByRole('listitem', { name: 'renovate[bot]' })).getByRole('switch', { name: 'Hide' });
        await user.click(toggle);

        expect(await screen.findByText('Could not hide the bot.')).toBeVisible();
        expect(toggle).toHaveAttribute('aria-checked', 'false');
    });

    it('says so when no bot has been seen', async () => {
        vi.mocked(getBots).mockResolvedValue([]);
        render(<BotSettings />);
        expect(await screen.findByText('No bot activity yet.')).toBeVisible();
    });
});
