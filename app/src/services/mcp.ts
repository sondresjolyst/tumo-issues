import { request } from '@sjolystinnovation/app-kit/api';
import api from '@/services/api';
import type { McpConnection, McpServer } from '@/services/types';

// The API client base URL ends in /api, so this is /api/mcp/connections.
const connections = '/mcp/connections';

export const getMcpServer = (): Promise<McpServer> =>
    request(() => api.get<McpServer>(`${connections}/server`), 'Could not load the AI address.');

export const getMcpConnections = (): Promise<McpConnection[]> =>
    request(() => api.get<McpConnection[]>(connections), 'Could not load the AI connections.');

export const removeMcpConnection = (id: string): Promise<void> =>
    request(() => api.delete(`${connections}/${id}`), 'Could not remove the connection.', {
        409: 'The connection changed. Try again.',
    }).then(() => undefined);
