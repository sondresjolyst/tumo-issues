import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { defineConfig } from '@playwright/test';

// The suites live in ../e2e and run through e2e/run.mjs, which starts the API, the app and the fake GitHub.
const stateFile = process.env.E2E_STATE_FILE ?? join(tmpdir(), 'tumo-issues-e2e-state.json');

export default defineConfig({
    testDir: '../e2e',
    outputDir: process.env.E2E_OUTPUT_DIR ?? join(tmpdir(), 'tumo-issues-playwright'),
    reporter: 'list',
    workers: 1,
    retries: 0,
    timeout: 60_000,
    globalTimeout: 180_000,
    expect: { timeout: 10_000 },
    use: {
        baseURL: process.env.E2E_BASE_URL,
        viewport: { width: 1280, height: 900 },
        actionTimeout: 10_000,
        trace: 'retain-on-failure',
        navigationTimeout: 30_000,
    },
    // The suites share one database, so they run one after another in this order.
    projects: [
        { name: 'signin', testMatch: /signin\.spec\.ts/ },
        { name: 'repos', testMatch: /repos\.spec\.ts/, dependencies: ['signin'], use: { storageState: stateFile } },
        { name: 'inbox', testMatch: /inbox\.spec\.ts/, dependencies: ['repos'], use: { storageState: stateFile } },
        { name: 'panel', testMatch: /panel\.spec\.ts/, dependencies: ['inbox'], use: { storageState: stateFile } },
        { name: 'board', testMatch: /board\.spec\.ts/, dependencies: ['panel'], use: { storageState: stateFile } },
        { name: 'bulk', testMatch: /bulk\.spec\.ts/, dependencies: ['board'], use: { storageState: stateFile } },
        { name: 'settings', testMatch: /settings\.spec\.ts/, dependencies: ['bulk'], use: { storageState: stateFile } },
        { name: 'rules', testMatch: /rules\.spec\.ts/, dependencies: ['settings'], use: { storageState: stateFile } },
        // The MCP sign-in pages are on the https proxy, whose certificate the run made.
        { name: 'mcp', testMatch: /mcp\.spec\.ts/, dependencies: ['rules'], use: { storageState: stateFile, ignoreHTTPSErrors: true } },
        // Last, since it revokes the owner's GitHub tokens.
        { name: 'pending', testMatch: /pending\.spec\.ts/, dependencies: ['mcp'], use: { storageState: stateFile } },
    ],
});
