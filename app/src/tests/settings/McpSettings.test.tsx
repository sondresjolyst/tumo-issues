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

        await user.click(within(row).getByRole('button', { name: 'Remove Claude' }));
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
        await user.click(within(await screen.findByRole('listitem', { name: 'Claude' })).getByRole('button', { name: 'Remove Claude' }));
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
        await user.click(within(row).getByRole('button', { name: 'Remove Unknown client' }));
        expect(await screen.findByRole('dialog', { name: 'Remove Unknown client?' })).toBeVisible();
    });

    it('tells connections of one client apart by their scopes', async () => {
        vi.mocked(getMcpConnections).mockResolvedValue([
            { ...connection, id: 'c1', scopes: ['content:read', 'content:write'] },
            { ...connection, id: 'c2', scopes: ['content:read'] },
        ]);
        render(<McpSettings />);
        const write = await screen.findByRole('listitem', { name: 'Claude, Read and change issues' });
        expect(write).toHaveTextContent(/last used 2 h ago · Read and change issues/);
        expect(screen.getByRole('listitem', { name: 'Claude, Read only' })).toHaveTextContent(/last used 2 h ago · Read only/);
    });

    it('names the connection in the remove dialog and says the other one keeps its access', async () => {
        const user = userEvent.setup();
        vi.mocked(getMcpConnections).mockResolvedValue([
            { ...connection, id: 'c1', scopes: ['content:read', 'content:write'] },
            { ...connection, id: 'c2', scopes: ['content:read'] },
        ]);
        render(<McpSettings />);
        await user.click(await screen.findByRole('button', { name: 'Remove Claude, Read only' }));
        const dialog = await screen.findByRole('dialog', { name: 'Remove the Read only connection of Claude?' });
        expect(within(dialog).getByText('This connection stops working at once. The other connection of Claude keeps its access.')).toBeVisible();
    });

    it('keeps the plain remove text for the only connection of a client', async () => {
        const user = userEvent.setup();
        vi.mocked(getMcpConnections).mockResolvedValue([
            { ...connection, id: 'c1', scopes: ['content:read', 'content:write'] },
            { ...connection, id: 'c2', clientName: 'Codex', scopes: ['content:read'] },
        ]);
        render(<McpSettings />);
        await user.click(await screen.findByRole('button', { name: 'Remove Claude, Read and change issues' }));
        const dialog = await screen.findByRole('dialog', { name: 'Remove the Read and change issues connection of Claude?' });
        expect(within(dialog).getByText('It loses access at once.')).toBeVisible();
    });

    it('shows no scope badge when an older api sends no scopes', async () => {
        vi.mocked(getMcpConnections).mockResolvedValue([connection, { ...connection, id: 'c2', clientName: 'Codex', scopes: [] }]);
        render(<McpSettings />);
        // The row name is the client alone, and the row text ends at the last use, right before the Remove button.
        expect(await screen.findByRole('listitem', { name: 'Claude' })).toHaveTextContent(/^Claude · claude\.ai · connected 3 days ago · last used 2 h agoRemove$/);
        expect(screen.getByRole('listitem', { name: 'Codex' })).toHaveTextContent(/^Codex · claude\.ai · connected 3 days ago · last used 2 h agoRemove$/);
        expect(screen.queryByText(/Read only|Read and change issues/)).toBeNull();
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
