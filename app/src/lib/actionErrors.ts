import { apiErrorCode } from '@sjolystinnovation/app-kit/api';

export const GITHUB_SIGN_IN_NEEDED = 'githubSignInNeeded';
export const GITHUB_UNAVAILABLE = 'githubUnavailable';
export const PLAN_CONFLICT = 'planConflict';

const messages: Record<string, string> = {
    githubSignInNeeded: 'Sign in to GitHub again.',
    githubUnavailable: 'GitHub is not answering. Try again soon.',
    githubForbidden: 'GitHub does not allow this for your account.',
    githubRejected: 'GitHub rejected the change.',
    issueGone: 'This issue is gone.',
    planConflict: 'Could not save the plan. Try again.',
    ruleBuiltIn: 'Built-in rules cannot be changed.',
    columnGone: 'The column is gone.',
    savedReplyGone: 'The saved reply is gone.',
    interrupted: 'The app restarted while it sent this, so it may have gone through. Check GitHub.',
    localFailure: 'The app could not send it after several tries.',
    commentMayHavePosted: 'The comment may have posted, so check GitHub. The same text can go again in 10 minutes. An edited comment goes now.',
    ruleOff: 'The rule was switched off before it ran.',
    ruleChanged: 'The rule was changed before it ran.',
    closeFailed: 'The close did not go through.',
    ruleBusy: 'The rule is sending a change to GitHub. Try again.',
};

export const errorCode = (err: unknown): string | undefined => apiErrorCode(err);

/** A short message for an API code, or the fallback when the code has no text of its own. */
export function codeText(code: string | null | undefined, fallback: string): string {
    return code && Object.hasOwn(messages, code) ? messages[code] : fallback;
}

/** A short message for a failed action, by the API's code when it has one. */
export function actionErrorText(err: unknown, fallback: string): string {
    return codeText(apiErrorCode(err), err instanceof Error && err.message ? err.message : fallback);
}
