import axios from 'axios';
import { request as kitRequest, type StatusMessages } from '@sjolystinnovation/app-kit/api';

/** Answers a proxy gives while the API behind it restarts. */
const OUTAGE_STATUSES = new Set([502, 503, 504]);

/** A call that never got an answer, or got a proxy's answer for an API that is down. */
function outage(err: unknown): boolean {
    if (!axios.isAxiosError(err) || axios.isCancel(err)) return false;
    return err.response ? OUTAGE_STATUSES.has(err.response.status) : true;
}

/**
 * Like the kit's `request`, and a failure because the server could not be reached keeps that on the thrown error, for
 * `isUnreachable`.
 */
export async function request<T>(call: () => Promise<{ data: T }>, fallback: string, statusMessages?: StatusMessages): Promise<T> {
    let unreachable = false;
    try {
        return await kitRequest(
            () =>
                call().catch((err: unknown) => {
                    unreachable = outage(err);
                    throw err;
                }),
            fallback,
            statusMessages,
        );
    } catch (err) {
        throw unreachable && err instanceof Error ? Object.assign(err, { unreachable: true }) : err;
    }
}

/** Whether a failed `request` never reached the API, as during a restart. */
export const isUnreachable = (err: unknown): boolean =>
    err instanceof Error && (err as { unreachable?: unknown }).unreachable === true;
