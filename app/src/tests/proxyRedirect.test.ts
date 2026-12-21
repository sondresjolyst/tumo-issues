import { NextRequest } from 'next/server';
import proxy from '@/proxy';

vi.mock('next-auth/jwt', () => ({ getToken: vi.fn().mockResolvedValue(null) }));

describe('proxy redirect', () => {
    it('sends a signed-out visitor to login with the path and query to come back to', async () => {
        const response = await proxy(new NextRequest('https://issues.example/repos?repo=a&issue=3'));

        const location = new URL(response.headers.get('location')!);
        expect(location.pathname).toBe('/login');
        expect(location.searchParams.get('returnTo')).toBe('/repos?repo=a&issue=3');
    });
});
