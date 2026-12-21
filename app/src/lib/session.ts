import { defineSessionConfig } from '@sjolystinnovation/app-kit';

export const sessionConfig = defineSessionConfig({
    jwtSecretEnvVar: 'TUMO_ISSUES_API_JWT_SECRET',
    loginRoute: '/login',
    draftStoragePrefix: 'tumo-issues',
});
