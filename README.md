# tumo-issues

Private web app for managing GitHub issues across repos.

## Folders

- `api/` holds the ASP.NET Core API.
- `app/` holds the Next.js app.

## Checks

```bash
cd api
dotnet build TumoIssues.slnx -c Release
dotnet test --solution TumoIssues.slnx -c Release

cd app
npm ci
npm run lint
npm run build
```

## End-to-end run

```bash
cd app
npm ci
npx playwright install chromium
cd ..
node e2e/run.mjs
```

The run needs Docker, the .NET SDK and Node 24 or later. It starts Postgres in Docker, builds the API and
runs it on port 5970, builds the app and serves it with the Node version in `app/.node-version` on port 4470,
and starts a fake GitHub on a free port. Then the Playwright suites in `e2e/` sign in through the real login
page and act on the fake GitHub. Everything stops at the end, also when a suite fails. Secrets are made for each run and only live in
the environment of the processes.

Output goes to `$TMPDIR/tumo-issues-e2e`. Set `E2E_OUTPUT_DIR` to move it, and `E2E_SCREENSHOT_DIR` for
the full-page screenshots at 390, 768 and 1280 wide. Arguments after `run.mjs` go to Playwright, such as
`node e2e/run.mjs --project=signin`.
