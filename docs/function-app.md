# Tenant Function App (OS server side)

The functions of one tenant run as one Node app in pods (repo `blocks-functions`). OS keeps the source (a git-like
workspace in Mongo), hands the pods tenant-scoped logins, stores monitor data and relays deploy/control calls to the
`blocks-functions` service. Code: `server/src/DomainServices/Functions.DomainService/TenantApp/`.

## Runtime switch (per tenant)

- Root collection `FunctionAppTenants`, field `Runtime`: `old` (default, also when there is no document) or `pods`.
- `old`: everything works as before (runner path, `/api/fn/*` on OS, Actions to the runner queue).
- `pods`: Actions go to the tenant inbox `fn:{<tenantId>}:in`; `/api/fn/*` is served by the cluster Gateway;
  the old OS route answers `404 FUNCTION_INVOKE_NOT_HERE` for this tenant.
- **Rollback = set the runtime back to `old`** (`PUT /api/logic/functionapp/settings/runtime { "runtime": "old" }`).
  Pods sessions are refused at once; old functions were never changed by the migration.
- Every OS instance sees a switch within 10 s (cache).

### Switch steps

1. `POST /api/logic/functionapp/settings/migrate { "dryRun": true }` — read the report (files, merged packages,
   version conflicts, CommonJS warnings).
2. `POST .../migrate { "dryRun": false }` — first commit of the workspace (only on an empty workspace).
3. Fix the code (old code builds with `// @ts-nocheck`; change `module.exports` to `export default`), commit.
4. `PUT .../settings/runtime { "runtime": "pods" }` — issues the Redis ACL user and the DB user (rolls back to `old`
   when that fails). Actions now wait in the inbox.
5. `POST /api/logic/functionapp/deploys { "commitId": "..." }` — the service builds and rolls out; its Gateway
   route (`/api/fn` + `x-blocks-key`) takes the tenant's traffic from then on.

## Ingress

- `/api/fn/*` with `x-blocks-key` of a `pods` tenant: the tenant cluster Gateway (`HTTPRoute` rendered by the service)
  routes to `fn-app` (or the waker). The OS route stays for `old` tenants only.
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
collections, because those hold typed documents of the old path. Login passwords: tenant secrets
`fn-app-redis-password`, `fn-app-mongo-password` (type service).
