import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { McpSettings } from '@/components/settings/McpSettings';
import { getMcpConnections, getMcpServer, removeMcpConnection } from '@/services/mcp';
import { stubDialog } from './dialog';

vi.mock('@/services/mcp', () => ({ getMcpServer: vi.fn(), getMcpConnections: vi.fn(), removeMcpConnection: vi.fn() }));

const ago = (ms: number) => new Date(Date.now() - ms - 60_000).toISOString();
const connection = { id: 'c1', clientName: 'Claude', clientHost: 'claude.ai', createdAt: ago(3 * 24 * 3_600_000), lastUsedAt: ago(2 * 3_600_000) };

describe('McpSettings', () => {
    beforeAll(stubDialog);

    beforeEach(() => {
        vi.mocked(getMcpServer).mockReset().mockResolvedValue({ resourceUrl: 'https://issues-api.prod.tumogroup.com/mcp', name: 'Tumo Issues' });
        vi.mocked(getMcpConnections).mockReset().mockResolvedValue([connection]);
        vi.mocked(removeMcpConnection).mockReset();
    });

    it('shows the address and the claude code command', async () => {
        render(<McpSettings />);
        expect(await screen.findByText('https://issues-api.prod.tumogroup.com/mcp')).toBeVisible();
        expect(screen.getByText('claude mcp add --transport http tumo-issues https://issues-api.prod.tumogroup.com/mcp')).toBeVisible();
        expect(screen.getByRole('button', { name: 'Copy' })).toBeEnabled();
    });

    it('lists connections and removes one after confirming', async () => {
        const user = userEvent.setup();
        vi.mocked(removeMcpConnection).mockResolvedValue(undefined);
        render(<McpSettings />);
        const row = await screen.findByRole('listitem', { name: 'Claude' });
        expect(row).toHaveTextContent('Claude · claude.ai · connected 3 days ago · last used 2 h ago');

        await user.click(within(row).getByRole('button', { name: 'Remove' }));
        const dialog = await screen.findByRole('dialog', { name: 'Remove Claude?' });
        expect(within(dialog).getByText('It loses access at once.')).toBeVisible();
        expect(removeMcpConnection).not.toHaveBeenCalled();

        await user.click(within(dialog).getByRole('button', { name: 'Remove' }));
        expect(removeMcpConnection).toHaveBeenCalledWith('c1');
        expect(await screen.findByText('No AI clients are connected.')).toBeVisible();
    });

    it('says so when a remove fails because the connection changed', async () => {
        const user = userEvent.setup();
        vi.mocked(removeMcpConnection).mockRejectedValue(new Error('The connection changed. Try again.'));
        render(<McpSettings />);
        await user.click(within(await screen.findByRole('listitem', { name: 'Claude' })).getByRole('button', { name: 'Remove' }));
        await user.click(within(await screen.findByRole('dialog', { name: 'Remove Claude?' })).getByRole('button', { name: 'Remove' }));
        expect(await screen.findByText('The connection changed. Try again.')).toBeVisible();
        expect(screen.getByRole('listitem', { name: 'Claude' })).toBeVisible();
    });

    it('names a connection with no details', async () => {
        const user = userEvent.setup();
        vi.mocked(getMcpConnections).mockResolvedValue([{ id: 'c2', clientName: null, clientHost: null, createdAt: null, lastUsedAt: null }]);
        render(<McpSettings />);
        const row = await screen.findByRole('listitem', { name: 'Unknown client' });
        expect(row).toHaveTextContent('Unknown client · connected at an unknown time · not used yet');
        await user.click(within(row).getByRole('button', { name: 'Remove' }));
        expect(await screen.findByRole('dialog', { name: 'Remove Unknown client?' })).toBeVisible();
    });

    it('tells connections of one client apart by their scopes', async () => {
        vi.mocked(getMcpConnections).mockResolvedValue([
            { ...connection, id: 'c1', scopes: ['content:read', 'content:write'] },
            { ...connection, id: 'c2', scopes: ['content:read'] },
            { ...connection, id: 'c3', scopes: ['content:read', 'labels:read'] },
        ]);
        render(<McpSettings />);
        const write = await screen.findByRole('listitem', { name: 'Claude, Read and change issues' });
        expect(within(write).getByText('Read and change issues')).toHaveClass('bg-amber-50');
        const read = screen.getByRole('listitem', { name: 'Claude, Read only' });
        expect(within(read).getByText('Read only')).toHaveClass('bg-gray-100');
        expect(within(screen.getByRole('listitem', { name: 'Claude, content:read, labels:read' })).getByText('content:read, labels:read')).toBeVisible();
    });

    it('shows no scope badge when an older api sends no scopes', async () => {
        vi.mocked(getMcpConnections).mockResolvedValue([connection, { ...connection, id: 'c2', clientName: 'Codex', scopes: [] }]);
        render(<McpSettings />);
        // The row holds no badge element at all, not even an empty one.
        expect((await screen.findByRole('listitem', { name: 'Claude' })).querySelector('span')).toBeNull();
        expect(screen.getByRole('listitem', { name: 'Codex' }).querySelector('span')).toBeNull();
    });

    it('says so when the clipboard is not available', async () => {
        const user = userEvent.setup();
        vi.spyOn(navigator, 'clipboard', 'get').mockReturnValue(undefined as unknown as Clipboard);
        render(<McpSettings />);
        await user.click(await screen.findByRole('button', { name: 'Copy' }));
        expect(screen.getByText('Could not copy. Select the address instead.')).toBeVisible();
        vi.restoreAllMocks();
    });

    it('still shows the address when the connections fail to load', async () => {
        vi.mocked(getMcpConnections).mockRejectedValue(new Error('Could not load the AI connections.'));
        render(<McpSettings />);
        expect(await screen.findByText('https://issues-api.prod.tumogroup.com/mcp')).toBeVisible();
        expect(await screen.findByText('Could not load the AI connections.')).toBeVisible();
    });
});
