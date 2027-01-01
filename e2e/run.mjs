// Runs the end-to-end suites against the production builds: the API on port 5970 against Postgres in Docker,
// the app on port 4470 on the Node version in app/.node-version, and a fake GitHub on a free port. The MCP endpoint
// and its sign-in pages are reached on https://localhost:5971 through a small https proxy, as Traefik fronts the API
// in production.
// Every secret is made for this run and lives only in the environment of the processes it starts, apart from
// the certificates, which openssl makes in the run's output folder. Arguments after `node e2e/run.mjs` go to Playwright.
import { spawn, spawnSync } from 'node:child_process';
import { cpSync, createWriteStream, existsSync, mkdirSync, readdirSync, readFileSync, rmSync, statSync } from 'node:fs';
import { request as httpRequest } from 'node:http';
import { createServer as createHttpsServer } from 'node:https';
import { createRequire } from 'node:module';
import { createServer } from 'node:net';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { randomBytes } from 'node:crypto';
import { fileURLToPath } from 'node:url';
import { appId, clientId, owner, startFakeGitHub } from './fake-github.ts';

const root = fileURLToPath(new URL('..', import.meta.url));
const appDir = join(root, 'app');
const apiProject = join(root, 'api', 'TumoIssues.Api');
const API_PORT = 5970;
const APP_PORT = 4470;
const MCP_PORT = 5971;
const apiUrl = `http://127.0.0.1:${API_PORT}`;
const mcpOrigin = `https://localhost:${MCP_PORT}`;
const appUrl = `http://127.0.0.1:${APP_PORT}`;
const WAIT_CAP_MS = 60_000;
const BUILD_CAP_MS = 180_000;
const BUDGET_MS = 5 * 60_000;

const outputDir = process.env.E2E_OUTPUT_DIR ?? join(tmpdir(), 'tumo-issues-e2e');
const screenshotDir = process.env.E2E_SCREENSHOT_DIR ?? join(outputDir, 'shots');
const logDir = join(outputDir, 'logs');
const secret = (bytes = 32) => randomBytes(bytes).toString('hex');
const pg = createRequire(join(appDir, 'package.json'))('pg');
const appNodeVersion = readFileSync(join(appDir, '.node-version'), 'utf8').trim();

const startedAt = Date.now();
const phases = [];
const children = [];
let fake = null;
let proxy = null;
let container = null;
// The docker run that may still be starting the container, so cleanup can wait for it before removing it.
let containerStart = null;
const stateFile = join(outputDir, 'state.json');
const certDir = join(outputDir, 'certs');
// The files fixtures.ts writes, such as inbox-390.png. Only these are cleared from the screenshot folder.
const SHOT_FILE = /^[a-z0-9-]+-(390|768|1280)\.png$/;
let stopping = false;

const seconds = (ms) => `${(ms / 1000).toFixed(1)} s`;
const log = (text) => console.log(`[e2e ${seconds(Date.now() - startedAt)}] ${text}`);

async function phase(name, work) {
    const from = Date.now();
    try {
        return await work();
    } finally {
        phases.push([name, Date.now() - from]);
    }
}

function tail(file, lines = 30) {
    try {
        return readFileSync(file, 'utf8').split(/\r?\n/).slice(-lines).join('\n');
    } catch {
        return '';
    }
}

/** Starts a long-running process with its output in a log file. */
function start(name, command, args, options = {}) {
    const file = join(logDir, `${name}.log`);
    const out = createWriteStream(file);
    const child = spawn(command, args, { ...options, stdio: ['ignore', 'pipe', 'pipe'], windowsHide: true });
    child.stdout.pipe(out);
    child.stderr.pipe(out);
    child.logFile = file;
    child.label = name;
    child.ended = null;
    child.on('exit', (code) => {
        child.ended = code ?? 1;
    });
    children.push(child);
    return child;
}

/** Runs a command to its end within the cap, and fails with the end of its log when it does not succeed. */
function run(name, command, args, options = {}, cap = BUILD_CAP_MS) {
    const child = start(name, command, args, options);
    return new Promise((resolve, reject) => {
        const timer = setTimeout(() => {
            stopTree(child);
            reject(new Error(`${name} took longer than ${seconds(cap)}.\n${tail(child.logFile)}`));
        }, cap);
        child.on('exit', (code) => {
            clearTimeout(timer);
            if (code === 0) resolve();
            else reject(new Error(`${name} failed with exit code ${code}.\n${tail(child.logFile)}`));
        });
    });
}

function stopTree(child) {
    if (!child.pid || child.ended !== null) return;
    if (process.platform === 'win32') spawnSync('taskkill', ['/pid', String(child.pid), '/T', '/F'], { stdio: 'ignore' });
    else child.kill('SIGTERM');
}

/** Polls until the check passes. It fails after 60 s, or at once when a process it depends on has exited. */
async function waitFor(what, check, dependsOn = []) {
    const deadline = Date.now() + WAIT_CAP_MS;
    for (;;) {
        for (const child of dependsOn) {
            if (child.ended !== null) throw new Error(`${child.label} exited with code ${child.ended} while waiting for ${what}.\n${tail(child.logFile)}`);
        }
        try {
            if (await check()) return;
        } catch {
            // Not ready yet.
        }
        if (Date.now() > deadline) throw new Error(`${what} was not ready within ${seconds(WAIT_CAP_MS)}.`);
        await new Promise((resolve) => setTimeout(resolve, 250));
    }
}

/** Runs a short command without blocking the fake GitHub, which shares this process. It is stopped after 60 s. */
function capture(command, args, options = {}) {
    return new Promise((resolve) => {
        const child = spawn(command, args, { ...options, windowsHide: true });
        child.ended = null;
        let stdout = '';
        let stderr = '';
        child.stdout.on('data', (d) => (stdout += d));
        child.stderr.on('data', (d) => (stderr += d));
        const timer = setTimeout(() => stopTree(child), WAIT_CAP_MS);
        child.on('error', (error) => {
            clearTimeout(timer);
            resolve({ status: 1, stdout, stderr: error.message });
        });
        child.on('close', (status) => {
            child.ended = status ?? 1;
            clearTimeout(timer);
            resolve({ status: status ?? 1, stdout, stderr });
        });
    });
}

const docker = (...args) => capture('docker', args);

function portFree(port) {
    return new Promise((resolve) => {
        const server = createServer();
        server.once('error', () => resolve(false));
        server.listen(port, '127.0.0.1', () => server.close(() => resolve(true)));
    });
}

function findServer(dir) {
    const direct = join(dir, 'server.js');
    if (existsSync(direct)) return direct;
    for (const entry of readdirSync(dir)) {
        const sub = join(dir, entry);
        if (entry !== 'node_modules' && statSync(sub).isDirectory()) {
            const found = findServer(sub);
            if (found) return found;
        }
    }
    return null;
}

/** Runs openssl to its end, and fails with its output when it does not succeed. */
async function openssl(...args) {
    // MSYS builds of openssl would turn an argument like /CN=localhost into a Windows path without this.
    const result = await capture('openssl', args, { cwd: certDir, env: { ...process.env, MSYS2_ARG_CONV_EXCL: '*' } });
    if (result.status !== 0) throw new Error(`openssl ${args[0]} failed. Is openssl on PATH?
${result.stderr}`);
}

/**
 * Makes the run's certificates: a TLS certificate for localhost, which the proxy serves and Node and the browser
 * trust, and the two RSA PFX files without a password that sign and encrypt the MCP tokens, as base64.
 */
async function makeCertificates() {
    rmSync(certDir, { recursive: true, force: true });
    mkdirSync(certDir, { recursive: true });
    await openssl('req', '-x509', '-newkey', 'rsa:2048', '-nodes', '-days', '2', '-subj', '/CN=localhost',
        '-addext', 'subjectAltName=DNS:localhost', '-keyout', 'tls.key', '-out', 'tls.crt');
    const pfx = async (name) => {
        await openssl('req', '-x509', '-newkey', 'rsa:2048', '-nodes', '-days', '2', '-subj', `/CN=mcp-${name}`, '-keyout', `${name}.key`, '-out', `${name}.crt`);
        await openssl('pkcs12', '-export', '-inkey', `${name}.key`, '-in', `${name}.crt`, '-out', `${name}.pfx`, '-passout', 'pass:');
        return readFileSync(join(certDir, `${name}.pfx`)).toString('base64');
    };
    const [signing, encryption] = await Promise.all([pfx('signing'), pfx('encryption')]);
    return { tlsKey: join(certDir, 'tls.key'), tlsCert: join(certDir, 'tls.crt'), signing, encryption };
}

/** An https proxy on the MCP port in front of the API. It keeps the Host header and says the request came on https. */
function startHttpsProxy(certs) {
    const server = createHttpsServer({ key: readFileSync(certs.tlsKey), cert: readFileSync(certs.tlsCert) }, (req, res) => {
        const upstream = httpRequest({
            host: '127.0.0.1',
            port: API_PORT,
            method: req.method,
            path: req.url,
            headers: { ...req.headers, 'x-forwarded-proto': 'https', 'x-forwarded-for': req.socket.remoteAddress ?? '127.0.0.1' },
        }, (answer) => {
            res.writeHead(answer.statusCode ?? 502, answer.headers);
            answer.pipe(res);
        });
        upstream.on('error', () => {
            if (!res.headersSent) res.writeHead(502);
            res.end();
        });
        req.pipe(upstream);
    });
    return new Promise((resolve, reject) => {
        server.once('error', reject);
        server.listen(MCP_PORT, '127.0.0.1', () => resolve(server));
    });
}

async function cleanup() {
    if (stopping) return;
    stopping = true;
    for (const child of children.reverse()) stopTree(child);
    if (fake) await fake.close();
    if (proxy) {
        proxy.closeAllConnections();
        await new Promise((resolve) => proxy.close(() => resolve()));
    }
    // The certificate folder holds the private keys of this run.
    rmSync(certDir, { recursive: true, force: true });
    // The state file holds a session cookie of this run.
    rmSync(stateFile, { force: true });
    if (containerStart) await containerStart.catch(() => {});
    if (container) spawnSync('docker', ['rm', '--force', '--volumes', container], { stdio: 'ignore', windowsHide: true });
}

async function main() {
    mkdirSync(logDir, { recursive: true });
    // The folder may be one the user named, so only the harness's own screenshots are removed from it.
    mkdirSync(screenshotDir, { recursive: true });
    for (const file of readdirSync(screenshotDir)) {
        if (SHOT_FILE.test(file)) rmSync(join(screenshotDir, file), { force: true });
    }

    const info = await docker('version', '--format', '{{.Server.Version}}');
    if (info.status !== 0) {
        throw new Error('Docker is not running. Start Docker Desktop, then run `node e2e/run.mjs` again.');
    }
    for (const port of [API_PORT, APP_PORT, MCP_PORT]) {
        if (!(await portFree(port))) throw new Error(`Port ${port} is in use. Stop what listens there and run again.`);
    }

    const jwtKey = secret(48);
    const clientSecret = secret();
    const webhookSecret = secret();
    const dbPassword = secret(16);
    const nextAuthSecret = secret();
    const databaseUrlFor = (port) => `postgres://postgres:${dbPassword}@127.0.0.1:${port}/tumo_issues`;

    fake = await startFakeGitHub({ clientSecret, appOrigin: appUrl, apiOrigin: mcpOrigin });
    log(`fake GitHub on ${fake.url}`);
    const certs = await phase('make certificates', makeCertificates);
    proxy = await startHttpsProxy(certs);

    // The app's Node, Postgres, the API build and the app build run side by side.
    const appNode = phase(`find Node ${appNodeVersion}`, async () => {
        const found = await capture(`npx -y node@${appNodeVersion} -p process.execPath`, [], { shell: true });
        const path = found.stdout.trim();
        if (found.status !== 0 || !path || !existsSync(path)) throw new Error(`Could not get Node ${appNodeVersion} through npx.\n${found.stderr}`);
        log(`Node ${appNodeVersion} at ${path}`);
        return path;
    });
    container = `tumo-issues-e2e-${secret(4)}`;
    const database = phase('start Postgres', async () => {
        containerStart = docker('run', '--detach', '--name', container, '--publish', '127.0.0.1::5432',
            '--env', `POSTGRES_PASSWORD=${dbPassword}`, '--env', 'POSTGRES_DB=tumo_issues', 'postgres:17-alpine');
        const started = await containerStart;
        if (started.status !== 0) throw new Error(`Could not start the Postgres container.\n${started.stderr}`);
        const port = Number((await docker('port', container, '5432/tcp')).stdout.trim().split(/\r?\n/)[0].split(':').pop());
        // During its first start Postgres listens on a socket only, so a TCP connection means it is up for good.
        await waitFor('Postgres', async () => {
            const db = new pg.Client({ connectionString: databaseUrlFor(port), connectionTimeoutMillis: 2000 });
            try {
                await db.connect();
                return (await db.query('select 1 as one')).rows[0].one === 1;
            } finally {
                await db.end().catch(() => {});
            }
        });
        return port;
    });
    const apiBuild = phase('build the API', () =>
        run('api-build', 'dotnet', ['build', apiProject, '-c', 'Release', '--nologo', '-v', 'q'], { cwd: root }));
    const appBuild = phase('build the app', async () =>
        run('app-build', await appNode, [join(appDir, 'node_modules', 'next', 'dist', 'bin', 'next'), 'build'], {
            cwd: appDir,
            env: {
                ...process.env,
                NEXT_TELEMETRY_DISABLED: '1',
                NEXT_PUBLIC_API_URL: `${apiUrl}/api`,
                NEXT_PUBLIC_GITHUB_CLIENT_ID: clientId,
                NEXT_PUBLIC_GITHUB_AUTHORIZE_URL: `${fake.url}/login/oauth/authorize`,
                NEXT_PUBLIC_MONITOR_URL: 'https://monitor.example.com',
            },
        }));
    const [dbPort] = await Promise.all([database, apiBuild, appBuild]);
    const databaseUrl = databaseUrlFor(dbPort);

    const api = await phase('start the API', async () => {
        const child = start('api', 'dotnet', ['run', '--project', apiProject, '-c', 'Release', '--no-build', '--no-launch-profile'], {
            cwd: root,
            env: {
                ...process.env,
                ASPNETCORE_ENVIRONMENT: 'Production',
                ASPNETCORE_URLS: apiUrl,
                ConnectionStrings__DefaultConnection: `Host=127.0.0.1;Port=${dbPort};Database=tumo_issues;Username=postgres;Password=${dbPassword}`,
                Jwt__Key: jwtKey,
                GitHub__ClientId: clientId,
                GitHub__ClientSecret: clientSecret,
                GitHub__AllowedUserIds__0: String(owner.id),
                GitHub__AppId: appId,
                GitHub__PrivateKey: fake.privateKey,
                GitHub__WebhookSecret: webhookSecret,
                GitHub__ApiUrl: fake.url,
                GitHub__WebUrl: fake.url,
                Cors__AllowedOrigins__0: appUrl,
                // The https proxy, like Traefik in production. The four networks before it come from appsettings.json.
                TrustedProxies__4: '127.0.0.1/32',
                Mcp__Issuer: mcpOrigin,
                Mcp__ResourceUrl: `${mcpOrigin}/mcp`,
                Mcp__AllowedClientHosts__0: 'claude.ai',
                Mcp__AllowedRedirectUris__0: 'http://localhost/callback',
                Mcp__SigningCertificate: certs.signing,
                Mcp__EncryptionCertificate: certs.encryption,
            },
        });
        await waitFor('the API', async () => (await fetch(`${apiUrl}/health`)).ok, [child]);
        log(`MCP on ${mcpOrigin}/mcp`);
        return child;
    });

    // The first catch-up sync fills the database from the fake GitHub before any suite reads it.
    await phase('first catch-up sync', async () => {
        const db = new pg.Client({ connectionString: databaseUrl });
        await db.connect();
        try {
            await waitFor('the first catch-up sync', async () => {
                const synced = await db.query('SELECT count(*)::int AS n FROM "SyncStates" WHERE "LastSyncedAt" IS NOT NULL');
                return synced.rows[0].n >= 3;
            }, [api]);
        } finally {
            await db.end();
        }
    });

    await phase('start the app', async () => {
        const standalone = join(appDir, '.next', 'standalone');
        const server = findServer(standalone);
        if (!server) throw new Error('The standalone build has no server.js.');
        const serverDir = join(server, '..');
        cpSync(join(appDir, '.next', 'static'), join(serverDir, '.next', 'static'), { recursive: true });
        if (existsSync(join(appDir, 'public'))) cpSync(join(appDir, 'public'), join(serverDir, 'public'), { recursive: true });
        const child = start('app', await appNode, [server], {
            cwd: serverDir,
            env: {
                ...process.env,
                NODE_ENV: 'production',
                PORT: String(APP_PORT),
                HOSTNAME: '127.0.0.1',
                NEXTAUTH_URL: appUrl,
                NEXTAUTH_SECRET: nextAuthSecret,
                TUMO_ISSUES_API_JWT_SECRET: jwtKey,
                NEXT_PUBLIC_API_URL: `${apiUrl}/api`,
            },
        });
        await waitFor('the app', async () => (await fetch(`${appUrl}/login`)).ok, [child, api]);
    });

    const code = await phase('Playwright', () =>
        new Promise((resolve) => {
            const child = spawn(process.execPath, [join(appDir, 'node_modules', '@playwright', 'test', 'cli.js'), 'test', '--config', join(appDir, 'playwright.config.ts'), ...process.argv.slice(2)], {
                cwd: appDir,
                stdio: 'inherit',
                windowsHide: true,
                env: {
                    ...process.env,
                    // The suites in ../e2e find @playwright/test and pg in the app's packages.
                    NODE_PATH: join(appDir, 'node_modules'),
                    E2E_BASE_URL: appUrl,
                    E2E_API_URL: apiUrl,
                    E2E_MCP_URL: mcpOrigin,
                    // The MCP client in the suites calls the https proxy, whose certificate this run made.
                    NODE_EXTRA_CA_CERTS: certs.tlsCert,
                    E2E_FAKE_GITHUB_URL: fake.url,
                    E2E_WEBHOOK_SECRET: webhookSecret,
                    E2E_DATABASE_URL: databaseUrl,
                    E2E_SCREENSHOT_DIR: screenshotDir,
                    E2E_OUTPUT_DIR: join(outputDir, 'playwright'),
                    E2E_STATE_FILE: stateFile,
                },
            });
            child.ended = null;
            child.label = 'Playwright';
            child.on('exit', (exit) => {
                child.ended = exit ?? 1;
                resolve(child.ended);
            });
            children.push(child);
        }));

    const problems = [];
    if (code !== 0) problems.push(`Playwright exited with code ${code}.`);
    if (fake.unhandled.length > 0) problems.push(`The fake GitHub had no route for: ${[...new Set(fake.unhandled)].join(', ')}`);
    // The MCP SDK logs a tool call the token may not make as an error. The MCP suite makes one on purpose.
    const apiLines = readFileSync(api.logFile, 'utf8').split(/\r?\n/);
    const refusedTool = (i) => apiLines[i + 1]?.startsWith('ModelContextProtocol.McpProtocolException: Access forbidden: This tool requires authorization.');
    const apiErrors = apiLines.filter((line, i) => /\b(ERR|FTL)\]/.test(line) && !refusedTool(i));
    if (apiErrors.length > 0) problems.push(`The API logged errors:\n${apiErrors.join('\n')}`);
    return problems;
}

const watchdog = setTimeout(() => {
    console.error(`[e2e] The run went over the budget of ${seconds(BUDGET_MS)}. Stopping everything.`);
    void cleanup().finally(() => process.exit(1));
}, BUDGET_MS);
for (const signal of ['SIGINT', 'SIGTERM']) process.on(signal, () => void cleanup().finally(() => process.exit(130)));

let problems;
try {
    problems = await main();
} catch (error) {
    problems = [error instanceof Error ? error.message : String(error)];
} finally {
    await cleanup();
    clearTimeout(watchdog);
}

console.log('\n[e2e] Summary');
for (const [name, ms] of phases) console.log(`  ${name.padEnd(22)} ${seconds(ms)}`);
const shots = existsSync(screenshotDir) ? readdirSync(screenshotDir).filter((f) => SHOT_FILE.test(f)).length : 0;
console.log(`  screenshots            ${shots} in ${screenshotDir}`);
console.log(`  logs                   ${logDir}`);
console.log(`  total                  ${seconds(Date.now() - startedAt)}`);
if (problems.length > 0) {
    console.error(`\n[e2e] FAILED\n${problems.join('\n')}`);
    process.exit(1);
}
console.log('\n[e2e] PASSED');
