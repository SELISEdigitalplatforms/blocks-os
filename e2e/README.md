# Blocks OS — End-to-End Tests (Playwright)

Follows the shared Blocks product e2e template
([`e2e-spec/SPEC-blocks-e2e-suite-template.md`](/home/noor/Office-Projects/e2e-spec/SPEC-blocks-e2e-suite-template.md)),
same shape as `blocks-utilities/e2e` and `blocks-localization/e2e`.

**OS difference:** create, reuse, and delete all happen **natively on Blocks OS**
in suite setup/teardown — no cross-app hop to another product.

## One-time setup

1. **Configure env**: copy the template and fill in your values:

   ```bash
   cd e2e
   cp .env.e2e.example .env.e2e
   ```

   Set `E2E_BASE_URL` (your named domain, e.g. `https://dev-os.blocksdevelopers.com:5000`),
   `E2E_USERNAME`, `E2E_PASSWORD`. `.env.e2e` is gitignored; never commit real
   credentials.

2. **Install** Playwright + the browser:

   ```bash
   cd e2e
   npm install
   npx playwright install chromium
   npm run cli:skills   # optional: agent skill for playwright-cli
   ```

## Playwright CLI (agent browser automation)

[Playwright CLI](https://playwright.dev/agent-cli/introduction) is installed locally for
coding-agent browser automation (token-efficient alternative to MCP). Run from `e2e/`:

```bash
npm run cli -- open $E2E_BASE_URL --headed
npm run cli -- snapshot
npm run cli -- click e12
npm run cli -- close
```

Use a named session when exploring in parallel:

```bash
PLAYWRIGHT_CLI_SESSION=blocks-os npm run cli -- open $E2E_BASE_URL
```

Reinstall the agent skill after upgrading `@playwright/cli`:

```bash
npm run cli:skills
```

### Pre-captured page snapshots (token saver)

Capture accessibility snapshots for every feature route once, then read them locally
instead of opening the browser during agent work:

```bash
npm run snapshots:capture   # runs os-setup if needed, then visits all 25 routes
```

Output lands in `e2e/snapshots/`:

- `{feature-id}.yml` — page URL, title, and accessibility tree per route
- `index.json` — manifest mapping ids → files and URLs

Re-run after UI changes or when the shared project/session is refreshed.

## Run

```bash
cd e2e
npm test              # sidebar order on Development, then env → people → migration
npm run test:features # same ordered runner (subset with E2E_FEATURES=…)
```

Select features:

```bash
E2E_FEATURES=overview,users npm run test:features
E2E_FEATURES=all npm run test:features
```

**These suites need dev-IAM credentials.** Every UI suite here (os, data, localization, logic, monitor) signs in
through the external dev-IAM OIDC login with `E2E_USERNAME` / `E2E_PASSWORD` (`support/login-helper.ts`), and the
"API" specs (`logic/05-api`, `localization/08-uilm-storage`) reuse that signed-in session. None of them can run
against a local stack as written; the two-replica suite below is the one that needs no IAM.

### Two-replica suite (local, no IAM, no credentials)

`playwright.replicas.config.ts` runs against `deploy/compose.replicas.yml`: Api x2 behind a round-robin nginx, each of
the nine workers x2, one Mongo, Redis and RabbitMQ. The compose `seed` job writes the service secret document and a
test tenant; `replicas/global-setup.ts` makes a fresh RSA key and certificate per run, stores the certificate where
Genesis reads the tenant's token-signing certificate (Redis `tetocertpublic::<tenant>`), and the tests mint RS256
tokens with it, as `Api.Tests`' `ApiFactory` does. Genesis's real JwtBearer and grant checks run; grants are
`Permissions` rows the tests add.

```bash
export DOCKER_HOST=unix:///run/user/1000/docker.sock   # rootless Docker, if that is yours
docker build -f deploy/Dockerfile.api -t blocks-os-net-react-api:replicas .
docker build -f deploy/compose.replicas.workers.Dockerfile -t blocks-os-net-react-workers:replicas .
docker compose -f deploy/compose.replicas.yml --env-file deploy/compose.replicas.env.example up -d
cd e2e && npm ci
npx playwright test -c playwright.replicas.config.ts
docker compose -f ../deploy/compose.replicas.yml down -v
```

Projects: `api` (each area's read gives the same answer from api-1, api-2 and the proxy; a write through one replica
is read through the other), `concurrency` (one schedule fire per minute with two scheduler replicas; one "No ping"
incident and one monitor leader with two monitor replicas; about 4 minutes), `limits` (Kestrel's body limits on the
real Api: 100 MiB upload passes, 102 MiB is 413, an action without its own limit keeps the 30,000,000-byte default) and
`console` (the launcher and one page per area load through the proxy with a minted token; IAM's session calls are
stubbed). Set `REPLICAS_CHROMIUM_PATH` to use a Chromium already on the machine instead of the pinned build.
Not covered: MailBoxSync needs a mailbox configuration and Microsoft Graph access through IAM (its lock is covered by
`Workers.Tests` `MailBoxSyncLockTests`).

### Target: a running Api

The suite never starts the app. It targets a live Api (the console is served from its wwwroot) at
`E2E_BASE_URL`. Start the Api yourself, or use a deployed environment, set `E2E_BASE_URL` in
`e2e/.env.e2e` to its origin, then run `npm test`. For a local Api, build the console first
(`cd client && npm run build` writes to `server/src/Hosts/Api/wwwroot`).

### Against remote (prod/dev)

```
E2E_BASE_URL=https://os.seliseblocks.com
```

Reuse an existing project (recommended when console slots are limited):

```
E2E_REUSE_PROJECT_NAME=test
# or
E2E_PROJECT_ID=<uuid>
E2E_KEEP_PROJECT=1
```

### Other run modes

```bash
npm run test:headed
npm run test:ui
npm run report        # from e2e/
```

## Knobs in `.env.e2e`

| Variable | Effect |
|---|---|
| `E2E_BASE_URL` | Blocks **OS** host |
| `E2E_USERNAME` / `E2E_PASSWORD` | OIDC test account |
| `PROJECT_NAME` | Optional create prefix (`${PROJECT_NAME} ${Date.now()}`) |
| `E2E_REUSE_PROJECT_NAME` | Reuse named project instead of creating |
| `E2E_PROJECT_NAME` | Legacy alias for `E2E_REUSE_PROJECT_NAME` |
| `E2E_PROJECT_ID` | Open project by UUID — skips console card search |
| `E2E_KEEP_PROJECT=1` | Never delete shared project after run |
| `E2E_SEED_TIMEOUT_MS` | How long suite setup waits for a new project's default data (templates, roles, languages…) to be copied in by the background worker (default 300000) |
| `E2E_PAUSE_MS` | Hold browser after each test (headed debugging) |
| `E2E_SLOWMO` | Slow motion ms per Playwright action |

## Lifecycle

Playwright projects: **`os-setup` → `os`**, plus a config-level `globalTeardown`
(`global-teardown.ts`) that always runs once per `playwright test` invocation —
unlike a "project", it isn't skipped by a `--project` or file/path filter.

### Previously vs now

**Before:** every feature spec had `beforeEach` → `createProject()` and
`afterEach` → `deleteCreatedProject()` (one project per test).

**Now:** **one shared project** for the whole suite — created (or reused) once in
`os-setup`, used by all feature tests via direct URLs + `os-helpers`, deleted every
run by `globalTeardown` regardless of pass/fail (unless `E2E_KEEP_PROJECT=1`).
Deleting a project means deleting every one of its environments one at a time
(there's no single "delete the whole project" action) — see
`deleteProject()` in `support/create-and-delete-project.ts`.

1. **Suite setup** — OIDC login on OS, reuse or create one shared project **on OS**, write `os-project.json`, save `os-session.json` **after** the dashboard is open.
2. **Features** — sidebar order on Development (`features.mjs`), then add environment → people invite → start migration.
3. **Recovery** — login gate or console bounce → re-auth if needed, one env-chip open to reseed localStorage, persist session (never create a new project).
4. **Global teardown** — delete every environment of the shared project on OS, every run, pass or fail (unless `E2E_KEEP_PROJECT=1`).

## Layout

```
e2e/
  features.mjs / run-e2e.mjs  # npm test (sidebar order)
  tests/
    auth/login.spec.ts
    suite/
      suite.setup.spec.ts
    01-overview/
    02-secrets-and-configs/
    03-email-management/
    04-identity-and-access/
    05-logs-and-traces/
    06-project-settings/      # add env → people invite → migration last
  support/
    os-project.ts
    suite-helpers.ts
    os-helpers.ts
    create-and-delete-project.ts
    run-outcome.ts
    features.ts               # TS mirror of features.mjs
    test-base.ts
  fixtures/                 # gitignored session + project JSON
  playwright.config.ts
  SPEC-multi-env.md
```
