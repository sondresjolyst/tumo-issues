import nextConfig from '../../next.config';

// The sidebar shows the owner's avatar from GitHub. A Content-Security-Policy that leaves out its host
// blocks the image and the sidebar falls back to initials with no other sign of the fault.
const AVATAR_URL = 'https://avatars.githubusercontent.com/u/1001?s=64';

/** Whether a CSP source list allows a URL, for the host sources and wildcards the app uses. */
function allows(sources: string[], url: string): boolean {
    const { protocol, host } = new URL(url);
    return sources.some((source) => {
        const match = /^(https?:)\/\/(\*\.)?([^/]+)$/.exec(source);
        if (!match || match[1] !== protocol) return false;
        return match[2] ? host.endsWith(`.${match[3]}`) : host === match[3];
    });
}

describe('Content-Security-Policy', () => {
    it('lets the sidebar load the GitHub avatar', async () => {
        const rules = (await nextConfig.headers!()) ?? [];
        const csp = rules.flatMap((r) => r.headers).find((h) => h.key === 'Content-Security-Policy')?.value ?? '';
        const imgSrc = csp
            .split(';')
            .map((d) => d.trim().split(/\s+/))
            .find(([name]) => name === 'img-src');
        expect(imgSrc).toBeDefined();
        expect(allows(imgSrc!.slice(1), AVATAR_URL)).toBe(true);
    });
});
