# Blocks OS

The console and backend of SELISE `<Blocks/>` in one repository: an ASP.NET Core API, two background workers and a React (Vite, TypeScript) console. The console is built into `server/src/Hosts/Api/wwwroot`, so one Kestrel host serves both the UI and the API.

It replaces five separate repositories (the old blocks-os, blocks-data, blocks-logic, blocks-localization and blocks-monitor). Each one is now an area of the same API and console:

| Area | What it covers |
|---|---|
| `os` | Projects, environments, people, identity and access, secrets, integrations, webhooks, logs and traces |
| `data` | Data Gateway (GraphQL and REST), schemas, data access rules, storage |
| `logic` | Workflows, functions, schedules, proxies, mail, notifications |
| `localization` | Languages, modules, translation keys, glossary |
| `monitor` | Uptime monitors, heartbeats, alerts |

## Project structure

```
blocks-os/
├── client/                         # React + Vite + TypeScript console
│   ├── app/
│   │   ├── modules/                # data, localization, logic and monitor areas
│   │   ├── cross-modules/          # Shared feature areas (idp, lmt, storage, secrets, webhooks, …)
│   │   ├── pages/, routes/         # Console pages and route modules
│   │   ├── components/, layouts/   # Shared UI and shell
│   │   ├── hooks/, lib/, services/, providers/
│   │   └── main.tsx, router.tsx
│   ├── vite.config.ts              # Build output → ../server/src/Hosts/Api/wwwroot; `BLOCKS_` env prefix
│   └── .env.example                # Copy to .env (see below)
├── server/
│   ├── Blocks.slnx                 # Solution: hosts, domain services, drivers, shared code, tests
│   ├── Directory.Build.props       # Target framework and analyzer settings
│   ├── Directory.Packages.props    # NuGet versions (central, one version per package)
│   ├── src/
│   │   ├── Hosts/Api/              # Web host: controllers per area, GraphQL, SignalR hub, console
│   │   ├── Hosts/Workers/Worker/   # Background worker for all areas
│   │   ├── Hosts/Workers/Lmt.Worker/  # Log and trace consumers, archive and restore
│   │   ├── DomainServices/         # One project per domain
│   │   ├── Drivers/                # Storage, observability and other drivers
│   │   └── Shared/                 # Hosting, data access, secrets, GraphQL and REST gateway
│   └── tests/                      # xUnit test projects
├── db-scripts/                     # Database setup scripts (see db-scripts/README.md)
├── deploy/                         # Dockerfiles: API, worker, LMT worker
├── docs/                           # Design notes, compatibility and runbooks
├── e2e/                            # Playwright end-to-end tests (see e2e/README.md)
└── .github/workflows/              # CI/CD
```

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Node.js 22](https://nodejs.org/) and npm
- [Docker](https://docs.docker.com/get-docker/) with Docker Compose, for local backing services and for some of the backend tests

### Local infrastructure

The API and workers need MongoDB, Redis and RabbitMQ. Clone [blocks-infra](https://github.com/SELISEdigitalplatforms/blocks-infra) and, in the Bash shell you will run Blocks OS from, start its `infra` profile:

```bash
source ../blocks-infra/run.sh      # starts the containers and exports the BlocksSecret__* connection strings
export BLOCKS_VAULT_TYPE=OnPrem    # read secrets from the environment; the default is Azure Key Vault
```

The API and workers also read one configuration document, `blocks-secret-os-net-react`, from the root database and do not start without it. `db-scripts/seed-root.js` builds it from the five older `blocks-secret-*` documents; see [db-scripts/README.md](db-scripts/README.md).

Signing in needs a reachable Blocks IAM service, set with the `BLOCKS_IAM_*` values below.

## How to run

Run these from the repository root.

### Console and API on one host

```bash
npm --prefix client ci
npm --prefix client run build
ASPNETCORE_ENVIRONMENT=Development dotnet run --project server/src/Hosts/Api/Api.csproj
```

The API listens on `http://localhost:5000` and serves the built console. Set `ASPNETCORE_URLS` to use another address.

### Workers

```bash
DOTNET_ENVIRONMENT=Development dotnet run --project server/src/Hosts/Workers/Worker/Worker.csproj
DOTNET_ENVIRONMENT=Development dotnet run --project server/src/Hosts/Workers/Lmt.Worker/Lmt.Worker.csproj
```

`Worker` handles background work for every area. To run only some of it, set `Worker__Modules` to a comma-separated list of `os`, `data`, `localization`, `logic`, `scheduler`, `mailboxsync` and `monitor`. `Lmt.Worker` consumes logs and traces and runs archive and restore jobs.

### Console with hot reload

The Vite dev server also uses port 5000, so run the API on another port:

```bash
ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS=http://localhost:5080 \
  dotnet run --project server/src/Hosts/Api/Api.csproj
```

Set `BLOCKS_OS_BASE_URL=http://localhost:5080` in `client/.env`, then in a second terminal:

```bash
npm --prefix client run dev
```

Vite proxies `/api` to `BLOCKS_OS_BASE_URL`. It serves HTTPS when `OS_SSL_CERT` and `OS_SSL_KEY` point to a certificate and key file, otherwise HTTP. `npm run dev` listens on all network interfaces, so avoid it on shared networks.

### Client environment (`BLOCKS_*`)

Copy `client/.env.example` to `client/.env` and set what you need:

- `BLOCKS_OS_BASE_URL`: the API that the Vite dev server proxies to. The browser ignores it and uses the origin that serves the console.
- `BLOCKS_IAM_BASE_URL`, `BLOCKS_IAM_CLIENT_ID`, `BLOCKS_IAM_CALLBACK_URL`, `BLOCKS_OIDC_CLIENT_ID`: IAM endpoint and OIDC clients for sign-in.
- `BLOCKS_<SERVICE>_BASE_URL`, `_CALLBACK_URL`, `_CLIENT_ID`: the other Blocks services the console links to.
- `BLOCKS_X_BLOCKS_KEY`, `BLOCKS_GOOGLE_SITE_KEY`, `BLOCKS_CONSTRUCT_URL`, `BLOCKS_GITHUB_SSO_CLIENT_ID`, `BLOCKS_BASE_DOMAIN`: tenant key, captcha site key, Construct URL, GitHub SSO client and base domain.

`client/.env.example` has the full list. Restart the dev server after changing it. For a console served by the API, the API fills these values at startup from its `FrontendRuntime` configuration section, so one build works in every environment.

Never commit `.env` files. Everything in `BLOCKS_*` reaches the browser, so do not put secrets there.

## Build and publish

```bash
dotnet build server/Blocks.slnx
```

NuGet versions are set only in `server/Directory.Packages.props`; projects reference packages without a version. To build against a local [blocks-genesis-net](https://github.com/SELISEdigitalplatforms/blocks-genesis-net) checkout next to this repository, add `-p:UseLocalGenesis=true`.

To publish the API with the console:

```bash
npm --prefix client ci
npm --prefix client run build
dotnet publish server/src/Hosts/Api/Api.csproj -c Release -o ./publish
```

The server does not need Node.js at runtime.

Docker images, built from the repository root (the API image builds the console itself):

```bash
docker build -f deploy/Dockerfile.api -t blocks-os-api .
docker build -f deploy/Dockerfile.worker -t blocks-os-worker .
docker build -f deploy/Dockerfile.lmt-worker -t blocks-os-lmt-worker .
```

## Tests

```bash
# backend (xUnit); some tests start Redis and RabbitMQ containers, so Docker must be running
dotnet test server/Blocks.slnx

# frontend (Vitest)
npm --prefix client test
npm --prefix client run test:coverage

# database scripts; runs mongosh in a MongoDB container
dotnet test db-scripts/tests/DbScripts.Tests

# end-to-end (Playwright); needs a running app, a test account and e2e/.env.e2e
npm --prefix e2e test
```

The end-to-end suites never start the app. See [e2e/README.md](e2e/README.md) for setup and the per-area suites.

## API and routing

- Controllers live in `server/src/Hosts/Api/Controllers/<Area>/` and are served under `/api/<area>/…`, where the area is `os`, `data`, `logic`, `localization` or `monitor`. The prefix comes from the controller's namespace, so route templates leave it out.
- `/api` is reserved for the API. Other unanswered `GET` requests return the console, so keep client routes out of `/api`.
- Paths without an area, such as `/api/Project/Get`, still work: they are sent to the area that serves them. Use the `/api/<area>/…` form in new code.

| Path | What it is |
|---|---|
| `/api/data/gateway` | Data Gateway (GraphQL and REST) |
| `/api/logic/notificationHub` | SignalR notification hub |
| `/swagger` | API documentation, one document per area |
| `/health/live`, `/health/ready`, `/ping` | Health checks |
| `/api/version` | Running API version, for example `{ "version": "1.0.0.0" }`; no sign-in needed |

### Console routes

Project pages are under `/app/:itemId/`, where `:itemId` is the project environment.

| Route | Pages |
|---|---|
| `/app/console` | Project list |
| `/app/project/:tenantGroupId/` | Environments, people, repositories and settings of a project |
| `/app/:itemId/iam/` | Identity and access: users, organizations, roles, permissions, data access, settings |
| `/app/:itemId/lmt/` | Logs, tracing and usage |
| `/app/:itemId/monitor/` | Uptime monitors and alerts |

Older `/app/:itemId/idp/` links redirect to `/app/:itemId/iam/`.

## Environment databases

Each new environment gets its own database. `prod` environments use `DatabaseConnectionString`, `dev` uses `DevDatabaseConnectionString` and all others use `OtherDatabaseConnectionString`. When an optional connection is blank, the main one is used. The chosen connection is stored on the tenant, so changing these settings later does not move existing environments.

With `BLOCKS_VAULT_TYPE=OnPrem`, set them as `BlocksSecret__DevDatabaseConnectionString` and `BlocksSecret__OtherDatabaseConnectionString`; Azure Key Vault names have no prefix. Restart the API and workers after a change.

## CI/CD

| Workflow | Runs on | What it does |
|---|---|---|
| `ci-dev.yml` | Pull requests into `dev`, pushes to `dev` | Backend, frontend and database script tests; SonarQube; image build and deployment on push |
| `ci-stg.yml` | Pushes to `stg` | Image build and deployment |
| `ci_prod.yml` | Pull requests into `main`, pushes to `main` | Image build and deployment on push |

## Contributing and security

- How to contribute: [CONTRIBUTING.md](CONTRIBUTING.md)
- Reporting a vulnerability: [SECURITY.md](SECURITY.md)
- Community standards: [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md)

## License

[MIT](LICENSE)
