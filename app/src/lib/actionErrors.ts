import { apiErrorCode } from '@sjolystinnovation/app-kit/api';

export const GITHUB_SIGN_IN_NEEDED = 'githubSignInNeeded';
export const PLAN_CONFLICT = 'planConflict';

const messages: Record<string, string> = {
    githubUnavailable: 'GitHub is not answering. Try again soon.',
    githubForbidden: 'GitHub does not allow this for your account.',
    githubRejected: 'GitHub rejected the change.',
    issueGone: 'This issue is gone.',
    planConflict: 'Could not save the plan. Try again.',
};

export const errorCode = (err: unknown): string | undefined => apiErrorCode(err);

/** A short message for a failed action, by the API's code when it has one. */
export function actionErrorText(err: unknown, fallback: string): string {
    const code = apiErrorCode(err);
    if (code && Object.hasOwn(messages, code)) return messages[code];
    return err instanceof Error && err.message ? err.message : fallback;
}
