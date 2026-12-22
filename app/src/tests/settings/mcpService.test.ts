import { AxiosError, type AxiosResponse } from 'axios';
import api from '@/services/api';
import { removeMcpConnection } from '@/services/mcp';

vi.mock('@/services/api', () => ({ default: { get: vi.fn(), delete: vi.fn() } }));

describe('removeMcpConnection', () => {
    it('a 409 says the connection changed', async () => {
        const response = { status: 409, data: null, statusText: 'Conflict', headers: {}, config: {} } as AxiosResponse;
        vi.mocked(api.delete).mockRejectedValue(new AxiosError('Request failed', 'ERR_BAD_REQUEST', undefined, undefined, response));
        await expect(removeMcpConnection('c1')).rejects.toThrow('The connection changed. Try again.');
    });
});
