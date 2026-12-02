# Tenant Function App (OS server side)

The functions of one tenant run as one Node app in pods (repo `blocks-functions`). OS keeps the source (a git-like
workspace in Mongo), hands the pods tenant-scoped logins, stores monitor data and relays deploy/control calls to the
`blocks-functions` service. Code: `server/src/DomainServices/Functions.DomainService/TenantApp/`.

## The only runtime

- Since 2026-12-02 every tenant runs on the Function App (user decision: hard switch, no sandbox). The old runner
  (`sandbox/`), its OS run path and the old functions console are removed. There is no per-tenant switch and no
  rollback to the old path; an old `Runtime` field in `FunctionAppTenants` is ignored.
- Actions always go to the tenant inbox `fn:{<tenantId>}:in` (nothing deployed = dropped, logged).
- `/api/fn/*` is served only by the cluster Gateway; OS has no `/api/fn` route any more.
- The tenant logins (Redis ACL user, DB user) are issued on the first deploy or rollback (or by the move below).
- The workflow "function" step fails with a clear reason: the Function App has no workflow step yet.

### One-time move of old functions

1. `POST /api/logic/functionapp/settings/migrate { "dryRun": true }` — read the report (files, merged packages,
   version conflicts, CommonJS warnings).
2. `POST .../migrate { "dryRun": false }` — first commit of the workspace (only on an empty workspace);
   `"switchRuntime": true` also issues the tenant logins.
3. Fix the code (old code builds with `// @ts-nocheck`; change `module.exports` to `export default`), commit.
4. `POST /api/logic/functionapp/deploys { "commitId": "..." }` — the service builds and rolls out; its Gateway
   route (`/api/fn` + `x-blocks-key`) takes the tenant's traffic from then on.

## Ingress

- `/api/fn/*` with `x-blocks-key`: the tenant cluster Gateway (`HTTPRoute` rendered by the service) routes to `fn-app`
  (or the waker).
- OS must be reachable by the pods and the service on these paths (outside `/api`, no `x-blocks-key`):
  `/fn/runtime/*` (pods, `FN_OS_URL` = OS host), `/fn/monitor/service-batches` (`FN_OS_MONITOR_URL`),
  `/fn/service/deploys/callback` (`FN_OS_CALLBACK_URL`), `/fn/.well-known/jwks.json` (`FN_OS_JWKS_URL`).

## Settings (`Functions:App`, logic area view)

Names only; values come from the environment or the vault.

| Key | Meaning |
|---|---|
| `Runtime:ClusterIssuer` / `Runtime:ClusterJwksUrl` | OIDC issuer / JWKS of the tenant cluster (start tokens). Empty issuer = bootstrap 503 |
| `Runtime:Audience` / `Runtime:ServiceAccountName` | `blocks-os` / `fn-app` |
| `Runtime:SessionMinutes`, `BootstrapPerMinute`, `CallsPerMinute`, `MonitorBatchesPerMinute` | session life, rate limits (per OS instance) |
| `Redis:Url` | Redis URL the pods use (must be the OS Redis: OS applies the ACL users there) |
| `Mongo:Url` / `Mongo:DatabaseFormat` | DB URL for the pods (no user) / `fn_{0}` (tenant id lower case). Empty URL = no ctx.db |
| `Blocks:BaseUrl` / `Blocks:Endpoints` | ctx.blocks allow list |
| `Service:BaseUrl`, `Service:Issuer`, `Service:Audience` | blocks-functions service and the JWT OS signs for it |
| `Service:SigningKeyPem` | RSA private key (secret) |
| `Service:CallbackToken` / `Service:MonitorToken` | bearer tokens the service sends (secrets; monitor defaults to callback) |
| `Npm:RegistryUrl`, `Npm:TimeoutSeconds`, `Npm:CacheMinutes` | package search |

## Stores

Root DB: `FunctionAppTenants`, `FunctionAppDeploys`, `FunctionAppServiceBatches` (batch ids, TTL 2 days).
Tenant DB: `FunctionWorkspaceBlobs`, `FunctionWorkspaceCommits`, `FunctionWorkspaceHeads`, `FunctionWorkingCopies`,
`FunctionAppLockfiles`, and monitor data with TTL on `ReceivedAt`: `FunctionAppRuns` / `FunctionAppRunLogs` (30 d),
`FunctionMinuteStats` (7 d), `FunctionPodEvents` (30 d), `FunctionAppBuilds` (14 d), `FunctionAppAuditEvents` (365 d),
`FunctionAppMonitorBatches` (2 d).
The deploy callback may carry `log` (build log text, last 1 MiB kept) and `sbom` (CycloneDX JSON, max 2 MiB); both are
stored on the build in `FunctionAppBuilds` (14 d) and returned by `GET monitor/builds/{id}` (not by the list).
New workspaces start with the log-only default files `middleware/default.ts`, `lib/index.ts` and `init.ts`
(`WorkspaceDefaults`); `functions/`, `middleware/` and `lib/` take up to 4 sub-folders and ids are file names. Runs, logs, builds and audit use their own names, not the old runner's
collections (`FunctionRuns`, `FunctionRunLogs`, `FunctionBuilds`, `FunctionAuditEvents`, left in place, no longer
written). The move reads only `Functions` and `FunctionEventSettings`. Login passwords: tenant secrets
`fn-app-redis-password`, `fn-app-mongo-password` (type service).
