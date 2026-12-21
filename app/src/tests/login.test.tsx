import { render, screen } from '@testing-library/react';
import LoginPage from '@/app/login/page';
import { safeReturnTo } from '@/lib/returnTo';
import { nav } from './inbox/navigation';

vi.mock('next/navigation', async () => (await import('./inbox/navigation')).navigationMock());
vi.mock('@sjolystinnovation/app-kit/session/react', () => ({
    GITHUB_AUTHORIZE_URL: 'https://github.com/login/oauth/authorize',
    ExternalSignInButton: ({ returnTo, authorizeUrl }: { returnTo?: string; authorizeUrl: string }) => (
        <button type="button" data-return-to={returnTo ?? ''} data-authorize-url={authorizeUrl}>
            Sign in with GitHub
        </button>
    ),
}));

process.env.NEXT_PUBLIC_GITHUB_CLIENT_ID = 'client';

const returnToOf = () => screen.getByRole('button', { name: 'Sign in with GitHub' }).getAttribute('data-return-to');
const authorizeUrlOf = () => screen.getByRole('button', { name: 'Sign in with GitHub' }).getAttribute('data-authorize-url');

describe('LoginPage', () => {
    it('passes a path on this site back to the sign-in', async () => {
        nav.set(`returnTo=${encodeURIComponent('/?show=issues&issue=11')}`);
        render(<LoginPage />);
        expect(await screen.findByRole('button', { name: 'Sign in with GitHub' })).toBeInTheDocument();
        expect(returnToOf()).toBe('/?show=issues&issue=11');
    });

    it.each(['//evil.example', '/\\evil.example', 'https://evil.example/', ''])('drops %j', async (value) => {
        nav.set(`returnTo=${encodeURIComponent(value)}`);
        render(<LoginPage />);
        await screen.findByRole('button', { name: 'Sign in with GitHub' });
        expect(returnToOf()).toBe('');
    });
});

describe('LoginPage authorize address', () => {
    afterEach(() => {
        delete process.env.NEXT_PUBLIC_GITHUB_AUTHORIZE_URL;
    });

    it('sends the user to GitHub by default', async () => {
        nav.set('');
        render(<LoginPage />);
        await screen.findByRole('button', { name: 'Sign in with GitHub' });
        expect(authorizeUrlOf()).toBe('https://github.com/login/oauth/authorize');
    });

    it('uses the address from the environment when set', async () => {
        process.env.NEXT_PUBLIC_GITHUB_AUTHORIZE_URL = 'http://127.0.0.1:4999/login/oauth/authorize';
        nav.set('');
        render(<LoginPage />);
        await screen.findByRole('button', { name: 'Sign in with GitHub' });
        expect(authorizeUrlOf()).toBe('http://127.0.0.1:4999/login/oauth/authorize');
    });
});

describe('safeReturnTo', () => {
    it.each([
        ['/?show=issues&issue=11', '/?show=issues&issue=11'],
        ['/repos', '/repos'],
        [decodeURIComponent('/%09/evil.example'), undefined],
        ['/.//evil.example', undefined],
        ['/a\b', undefined],
        ['/\n/evil.example', undefined],
    ])('%j gives %j', (value, expected) => {
        expect(safeReturnTo(value)).toBe(expected);
    });
});
