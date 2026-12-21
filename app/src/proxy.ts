import { NextRequest, NextResponse } from 'next/server';
import { getToken } from 'next-auth/jwt';
import { isTerminalSessionError } from '@sjolystinnovation/app-kit/session';
import { isProtectedPath } from '@/lib/protectedPaths';

export default async function proxy(req: NextRequest) {
    if (!isProtectedPath(req.nextUrl.pathname)) return NextResponse.next();

    // getToken only reads the cookie, it never refreshes the session.
    const token = await getToken({ req });
    if (token && !isTerminalSessionError(token.error)) return NextResponse.next();

    const url = req.nextUrl.clone();
    url.pathname = '/login';
    url.search = '';
    url.searchParams.set('returnTo', `${req.nextUrl.pathname}${req.nextUrl.search}`);
    return NextResponse.redirect(url);
}

// Broad on purpose. isProtectedPath decides which paths need a session.
export const config = {
    matcher: ['/:path*'],
};
