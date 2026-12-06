# Tenant Function App (OS server side)

The functions of one tenant run as one Node app in pods (repo `blocks-functions`). OS keeps the source (a git-like
workspace in Mongo), issues the tenant-scoped logins, stores monitor data and relays deploy/control calls to the
`blocks-functions` service. Code: `server/src/DomainServices/Functions.DomainService/TenantApp/`.

**The Function side never calls OS** (user decision 2026-12-03; build 2026-12-06). OS calls the service over HTTP
(`FunctionsServiceClient`, OS-signed JWT). The service and the tenant pods talk back through the Blocks bus and the
Blocks Redis (`CacheConnectionString`), both of which they already hold. See "System traffic" below.

## The only runtime

- Since 2026-12-02 every tenant runs on the Function App (user decision: hard switch, no sandbox). The old runner
  (`sandbox/`), its OS run path and the old functions console are removed. There is no per-tenant switch and no
  rollback to the old path; an old `Runtime` field in `FunctionAppTenants` is ignored.
- Actions always go to the tenant inbox `fn:{<tenantId>}:in` (nothing deployed = dropped, logged).
- `/api/fn/*` is served only by the cluster Gateway; OS has no `/api/fn` route any more.
- The tenant logins (Redis ACL user, DB user) are issued on the first deploy or rollback.
- The workflow "function" step calls the function over HTTP through the Gateway (see "Workflow function step").

### Writing and deploying functions

1. Write the code (`export default`) and commit.
   Use the current ctx names (types: `import type { FnHandler } from "@seliseblocks/client/functions"`):
   `ctx.request`, `ctx.response.setStatus/setHeader/setCookie`, `ctx.throwError`, `ctx.auth.requirePermission`,
   `ctx.secrets.get`, `ctx.cache.get/set/delete/increment/setExpiry/getMany`, `ctx.db.collection/transaction/
   toObjectId/newObjectId`, `ctx.queue.add`, `ctx.schedule.runAt`, `ctx.channels.publish/subscribe`, `ctx.websocket`,
   `ctx.state`, `ctx.log.debug/info/warn/error`, and `ctx.blocks` (a ready Blocks client, called as the caller).
   There is no `ctx.call` and no workflow start; run another function in the background with `ctx.queue.add`.
2. `POST /api/logic/functionapp/deploys { "commitId": "..." }` — the service builds and rolls out; its Gateway
   route (`/api/fn` + `x-blocks-key`) takes the tenant's traffic from then on.

## Ingress

- `/api/fn/*` with `x-blocks-key`: the tenant cluster Gateway (`HTTPRoute` rendered by the service) routes to `fn-app`
  (or the waker).
- OS has no route the pods or the service call. The old `/fn/runtime/*`, `/fn/service/*`, `/fn/monitor/service-batches`
  and `/fn/.well-known/jwks.json` are removed.

## System traffic (service and pods to OS, no HTTP)

Every Redis key starts with `fnsys:`. Tenant pods cannot reach `fnsys:*`: the tenant Redis login only matches
`fn:{<tenantId>}:*` (tenant ids hold no glob characters; test `FnsysIsolationTests`).

| What | How | OS side |
|---|---|---|
| Tenant snapshot | Redis key `fnsys:snapshot:{tenantId}` (JSON: tenant, config, blocks, auth, secretNames; no logins, no private keys; no TTL) | `TenantSnapshotPublisher` writes it with one Lua script, only when `tenant.version` is higher than the stored one (missing or unreadable counts as older). Written on every config, login-rotation and secret change signal (before the signal) and before every deploy or rollback is sent. **Project changes** (disabled, environment, allowed origins and application domains, cookie key, JWT key, root key) reach it too: `TenantUpdateSubscriber` (Worker) listens to the Blocks channel `tenant::updates` (every project change publishes there) and `TenantSnapshotRefresher` composes the snapshot from the announced project; if the content differs from the stored one (version left out) it raises the tenant version, writes the snapshot and sends the change signal. A root project change refreshes every tenant (they carry the root key). `TenantSnapshotBackfillService` does the same for every tenant with a function app record at Worker start (a missing snapshot is written; content that differs gets a raised version, an equal version is never rewritten in place) |
| OS JWKS | Redis key `fnsys:os-jwks` (public keys only) | `OsJwksPublisher` (Api and Worker): at start, then checked every 10 minutes, written again when missing or different. No signing key: nothing written |
| Run grants | request `XADD fnsys:rungrant:req` field `d` = `{ requestId, op token or release, tenantId, runId, functionId, attempt (token), expiresAt }`; reply `RPUSH fnsys:rungrant:rep:{requestId}` `{ status 200/404/409/503/500, token? }`, expiry 30 s | `RunGrantBusConsumer` (Worker): consumer group `os`, polls every 100 ms, takes over entries pending more than 30 s (`XAUTOCLAIM`); `RunGrantBusHandler` skips expired requests (no reply), de-duplicates with `SET fnsys:rungrant:seen:{requestId} NX EX 120` (a request id is served at most once, so an attempt's token is issued once), then runs `RunGrantService`, replies, then acknowledges. 400/429 become 500 |
| Deploy result | bus queue `blocks_logic_function_service_events`, message `FunctionDeployFinished` `{ deployId, tenantId, kind, status, stage, errorCode?, nodeVersion?, build?, lockfileSha256? }` | `FunctionDeployFinishedConsumer` → `DeployFinishedService`: tenant must match the deploy record; the deploy end is recorded once (repeats change nothing); on success with a new `lockfileSha256` it fetches `GET /v1/deploys/{deployId}/lockfile` from the service, checks the SHA-256 and stores it (503 tried 3 times; a hash mismatch is refused). A lockfile that cannot be fetched or checked is kept as pending (`FunctionAppPendingLockfiles`, one per tenant; a newer deploy replaces it) and `PendingLockfileRetryService` (Worker) tries again every minute, giving up after 24 hours with a warning |
| Monitor | same queue: `FunctionServiceMonitor` `{ batchId, podEvents, auditEvents, builds, droppedItems }` and `FunctionTenantMinutes` `{ batchId, tenantId, podName, minutes, droppedItems, forgedEvents }` | `FunctionAppMonitorIntakeService`: batch id de-dup stays; records of unknown tenants are dropped |

- The build report is not stored. `GET monitor/builds/{buildId}` reads it from the service (`GET /v1/deploys/{deployId}`)
  when asked; the build is still shown (without `reportJson`) when the service cannot answer. Build log and SBOM are gone
  (the service never sent them). Builds stored before 2026-12 may still hold a `reportJson`.
- Genesis does not redeliver a message whose consumer threw (it logs the error and completes the message), so the
  consumers retry in the process where it helps (a deploy record that is not stored yet), the lockfile has its pending
  retry, and every handler is safe to run twice.

## Settings (`Functions:App`, logic area view)

Names only; values come from the environment or the vault.

| Key | Meaning |
|---|---|
| `Mongo:Url` / `Mongo:DatabaseFormat` | DB URL for the pods (no user) / `fn_{0}` (tenant id lower case). Empty URL = no ctx.db |
| `Blocks:BaseUrl` | the project's Blocks API for `ctx.blocks` (a ready `@seliseblocks/client`); the snapshot has only `blocks: { baseUrl }`, no endpoint list. Empty = not offered |

The snapshot also carries `auth` (cookie sign-in of browser callers, blocks-functions docs/security.md "Cookie sign-in"):
`thirdPartyCookieKey` = the tenant's `ThirdPartyJwtTokenParameters.CookieKey` (left out and logged when it is not a
valid cookie name) and `allowedOrigins` = the tenant's `Applications[].Domain` (`*` skipped). No `auth` when both are empty.
| `Service:BaseUrl`, `Service:Issuer`, `Service:Audience` | blocks-functions service and the JWT OS signs for it |
| `Service:SigningKeyPem` | RSA private key (secret) |
| `RunGrants:Enabled`, `Minutes`, `MaxPerTenant`, `MaxPerUser` | run grants (see below); `Enabled` true by default |
| `Npm:RegistryUrl`, `Npm:TimeoutSeconds`, `Npm:CacheMinutes` | package search |
| `Gateway:BaseUrl` | the cluster Gateway that serves `/api/fn` (internal DNS, not a secret; default `http://fn-gateway-envoy.envoy-gateway-system.svc`). Empty = the workflow function step fails with "not set up" |

## Workflow function step (node type `function`, v3)

- One HTTP call per input item to `<Gateway:BaseUrl>/api/fn/<id>` (call by id, method of the step, default POST) or
  `/api/fn/<route path>` (a declared route `"METHOD /path"`; `:name` and `*` parts filled from `pathParameters`, each
  value URL-encoded; `.`/`..` refused). Query, extra headers and the body (`inputMode` `item` | `expression` | `none`;
  GET/HEAD send none) take `{{…}}` values.
- `x-blocks-key` is always the workflow's project (set by the engine after the step's headers). The step may not set
  `x-blocks-key`, `Authorization`, cookies, `x-fn-*`, `proxy-*` or framing headers (the step fails, nothing is sent).
- Bearer token = the delegated token of the user who started the run (`IWorkflowAuthService`); runs without a signed-in
  user (schedule, Action, email, anonymous webhook) send none. The token is never logged.
- "Wait up to" `timeoutSeconds`: default 60, 1 to 120 (the runtime answers 504 `FN_TIMEOUT` after 120 s). No answer in
  time, or 504 `FN_TIMEOUT`: "The function did not answer within N s. For longer work, start it in the function with
  ctx.queue.add(...) and answer at once."
- Output per item: `{ status, headers (content-type, content-length, content-language, cache-control, etag,
  last-modified, location, retry-after, x-request-id), body (parsed JSON, else text) }`. A non-2xx answer fails the item
  with the function's `{ code, message, fix }`; 401/403 without a token says the function needs a signed-in caller; 403
  with a token says a role or permission is missing. A step with a failed item fails. No continue-on-error or retry
  setting (no workflow node has one today).
- Steps saved as v1/v2 (`functionId`, `inputMode`, `inputExpression`) run as a POST by id.
- `GET functionapp/functions` (`function::read`) → `{ commitId, functions: [{ id, name, visibility, triggers, routes,
  access, needsSignedInCaller, hasAccessRules, canBeCalledOverHttp }] }` from the live commit's settings (cached per
  commit). The editor warns when a private function (or one with access rules) is used by a workflow that can run
  without a signed-in user.

## Functions editor endpoints (`/api/logic/functionapp/...`)

Reads need `blocks-logic::function::read`, changes `blocks-logic::function::manage`. A working copy (draft) is per
user; every change names the draft version it was made on and a stale version answers 409. Errors answer
`{ code, message }` with the HTTP status (400 `FN_BAD_REQUEST`, 404 `FN_NOT_FOUND`, 409 `FN_CONFLICT` /
`FN_MERGE_CONFLICT`, 413 `FN_TOO_LARGE`).

### Workspace

- `POST workspace/changes` `{ expectedVersion, ops: [{ op: "put"|"delete"|"move", path, content?, to? }] }` →
  `{ version, findings: [{ code, where, message, fix }] }`. All ops or none, one version bump. Each op has the
  same rules as a single save/delete (path layout, 512 KiB per file, settings checks); `move` needs an existing
  `path` and a free `to`. 1 to 200 ops and at most 2 MiB of content (413). A bad op answers 400 with
  `ops[<index>]: <reason>`. Ops run in order on the draft (a later op sees an earlier one).
- `GET workspace/diff?from=&to=&path=` → `[{ path, status, oldContent, newContent }]`. `from`/`to` are commit ids
  or `draft`; both empty = draft against its base; `to` is required when `from` is given. To compare the live
  version with the draft: `from=<deployedCommitId from GET settings>&to=draft`. `path` limits it to one file.
- `GET workspace/diff/summary` (same query) → `[{ path, status }]` (status `added` | `modified` | `deleted`).
- `POST workspace/discard` body optional `{ expectedVersion?, path? }` → `{ version }`.
  With `path`: that file goes back to its base version; with no base commit yet, an added file is removed and a
  default file gets its default content. Without `path`: the whole draft is dropped (version 0); with
  `expectedVersion` only when it still matches (409 otherwise).
- `POST workspace/commit` `{ message?, expectedVersion }`: the message is optional, 0 to 500 characters (none =
  `""`).
- `POST workspace/versions/{commitId}/restore` body optional `{ message? }` → the commit answer
  `{ committed, commit, conflicts, version }`. Makes a new head commit (parent = head) whose files are exactly
  those of `commitId`; default message `Restore version <id8>`. Head move is compare-and-swap, tried 3 times
  (then 409). Other users' drafts are not touched (they show as behind); the caller's draft moves to the new
  commit when it has no changes. 404 unknown commit, 400 when `commitId` is the head.
- `POST workspace/update` `{ expectedVersion }` → `{ version, conflicts }`. Merges the head into the draft
  without committing (same 3-way merge as a commit). Conflicting files keep markers; 409 `FN_MERGE_CONFLICT`
  while the last merge still has open markers.
- `GET workspace/conflicts?path=` → `{ path, baseCommitId, theirsCommitId, base, theirs, yours, merged }`
  (texts; null = file absent on that side). 404 when the path is no conflict. The sides are stored on the draft
  (`ConflictSides`, `ConflictBaseCommitId`) and cleared when the file is saved without markers, deleted,
  discarded or restored, and on commit.

### Early security checks (warn only)

The deploy scan of the blocks-functions service stays the hard gate. These checks only warn; they never block a save,
a version or an add. Both go to the service with the same OS-signed JWT as deploys, 20 s per call.

- `POST scans/packages` `{ packages: [{ name, version }] }` (1 to 50, npm names; `function::read`) →
  `{ status, results: [{ name, version, risk, issueCount, fixedVersion?, license, licenseAllowed, blocked, reason }] }`.
  `risk` is `none`|`low`|`medium`|`high`|`critical`. `status` is `done`, or `unavailable`/`failed` when the service is
  down, slow, not configured or has no scan API yet (then `results` holds only cached verdicts). Each verdict is
  cached 6 h per project and `name@version` (in memory, per OS instance). Service call: `POST /v1/tenants/{id}/scans/packages`.
- Code check of a saved version: after each new commit (`workspace/commit`, `versions/{id}/restore`) OS marks it
  `pending` and queues it (in-process queue, one background reader; best effort, lost on restart). The job sends the
  `.ts` files added or changed against the parent commit (not `.d.ts`, settings or `package.json`; at most 50 files
  and 2 MiB) to `POST /v1/tenants/{id}/scans/code` and stores `{ CommitId, Status, Findings[], CreatedAt, DurationMs }`.
  Status `pending` | `done` | `unavailable` | `failed`; no changed code = `done` without a call.
- `GET scans/commits/{commitId}` (`function::read`) → `{ commitId, status, findings: [{ ruleId, severity, path, line,
  message, fix }], durationMs }`; `none` when no check was asked (or it expired).
- Commit answers and `history` / `commits/{id}` items carry `scanStatus` (null when none was asked).

### Settings files (strict at save)

- `.blocks/functions/<id>.json` takes only: `name` (≤128), `visibility` (`public`|`private`), `triggers`
  (`http`, `action`, `schedule`, `websocket`), `routes` (≤50 × `{ method: GET|POST|PUT|PATCH|DELETE|HEAD, path ≤256 }`),
  `schedules` (≤5 × `{ cron: 5 fields, payload? }`), `tags` (≤20 × ≤64 chars), `skipMiddleware` (≤100 names),
  `bodyLimitBytes` and `rateLimitPerMinute` (positive whole numbers), `schema` (any), `actions` (OS-only, ≤100
  Action names), `actionGrantAttempts` (OS-only, 1–10: Action runs get a run grant of the sender),
  `allowImpersonatedToken` (true|false), `invalidToken` (`refuse`|`anonymous`; `anonymous` only with
  visibility `public`: a malformed, expired or other-project token makes the call anonymous instead of 401/403),
  `access` (private only: `{ roles?, permissions?, roleMatch?, permissionMatch?, combine? }`, or
  `{ resource }` alone: 1–256 characters, not blank; combined with the others it is refused with the build's
  `ACCESS_RESOURCE_EXCLUSIVE` text). Any other key (for example `timeoutMs`) is refused at save.
- `POST functionapp/caller/role-permissions` `{ permissions: [≤50] }` → `{ granted }`: any signed-in user; which of
  the asked permissions the caller's own roles grant in its organization (Permissions collection). Used by migrated
  old functions, whose permission rules counted role grants.
- **Run grants** (old delegated retries; `Functions:App:RunGrants`: `Enabled` true by default (false = off switch), `Minutes` ≤120,
  `MaxPerTenant` 2000, `MaxPerUser` 200). `POST functionapp/caller/run-grants` `{ runId, functionId, maxAttempts 2–10 }`
  (any signed-in user, with the caller's own token) writes a Genesis delegation grant (user, org, token_version,
  security_stamp, impersonation session) keyed by tenant + run id; 409 when the run already has one, 429 over a cap.
  `GET functionapp/caller/run-grants` → `{ enabled, minutes, maxAttempts, actionGrants }`.
  **Action runs** (old event runs' token): when OS routes an Action to a function with `actionGrantAttempts`, it holds
  the grant itself from the message's own delegation grant (only an authenticated user of the routed tenant whose held
  grant names the same tenant, user and organization; impersonation session from the held grant; client grants get
  none), run id = GUID of `"event\n<eventId>\n<functionId>"` (the migrated run id), serving attempts 1 to the setting;
  same caps, audit (`source: action`), release and 2 h end. Any failure routes the Action without a grant. Code holds
  (`POST functionapp/caller/run-grants`) refuse run ids of that shape (version 5 GUID), so code cannot take an Action
  run's id and give the run another user's token.
  Only the service gets tokens, over the Redis request and reply in "System traffic" (`op: token`,
  `{ tenantId, runId, functionId, attempt 1–10 }`; the tenant is the one the door verified for the pod) → one IAM token
  exchange per attempt, rising attempts only (409 replay, 404 no live grant / other function / ended); `op: release`
  deletes it. Every hold, issue, refusal and release is audited
  (`runGrant.*`); the grant id and the token are never logged or returned (except the token to the service).
- `.blocks/middleware/<name>.json` takes only `order` (whole number, required), `phases` (`before`, `after`,
  `error`; required), `name`, `match`.
- **Middleware match rule:** `match` takes only `functions: { include?, exclude? }` and `tags: { any?, all?, none? }`
  (each a list of names). Both parts must match (AND); a missing part matches all. Old keys `triggers`, `access`,
  `environments`, `roles`, `routes`, `methods` (in `match` or at the top) are refused with a fix text: tag the
  functions and match by tags.
- Same shape as the build contract (`blocks-functions/packages/contracts/src/build.ts`).

### Function permissions (`access.resource`) and "Who can call"

- `access.resource` runs the Blocks `[ProtectedEndPoint]` check in the door (blocks-functions); the pod checks the
  resource of the **deployed** version. A call that cannot be checked answers 503 `FN_ACCESS_UNAVAILABLE`.
- **On Save** of `.blocks/functions/<id>.json` (working copy, before the file is stored; a failure refuses the save
  with 503 so a retry does both): when no permission has that `Resource`, OS writes one into the project's IAM
  `Permissions` for `default` and every `Organizations` entry (match `Resource` + `OrganizationId`, never a second
  copy). Same document as IAM's own create: `Name` = settings name or function id, `Type` Endpoint
  (`a::b::c`, else FrontendAction, as IAM's validator demands), `ResourceGroup` `functions`, `Tags`
  `function-app` + `function:<id>`, `Roles` empty (nobody can call until an admin gives a role or the permission),
  `PermissionSeverity` None, `IsBuiltIn` false, UTC dates, `CreatedBy`/`LastUpdatedBy` = the user. The copy id is a
  GUID made from organization + resource, so parallel saves insert the same id and Mongo refuses the second one.
  A permission that already exists (also one made in IAM) is left as it is.
- **Rename** (old → new resource on Save): the new copies get the old resource's `Roles` per organization; the old
  permission is not touched (the deployed version still checks it).
- **After a successful deploy or rollback** (`FunctionDeployFinished`, also on a repeat delivery): resources of the live
  functions get their missing copies; function-app permissions (tag `function-app` only) that neither the live
  commit, the head nor any working copy names are archived like IAM archives (`IsArchived`, every copy, `Roles` kept,
  role `Count` recounted). Never deleted. Saving a resource that is archived restores it with its roles; a resource a
  save named while the archive ran is restored at once.
- **New organizations:** IAM copies the active `default` permissions into a new organization
  (`ExecuteOrganizationProvisioningAsync` → `CopyPermissionsFromDefault`), so function permissions appear there; an
  organization added while a permission was archived gets its copy on the next save or deploy.
- Every create, restore and archive is audited (`access.permission.created|restored|archived`).
- **Panel reads** (function::read; the resource comes from the caller's working copy, never from the request; only the
  request's project is read): `GET functions/{id}/access?organizationId=` → `{ resource, organizationId, registered,
  archived, permissionId, rolesWithAccess (≤100), rolesWithAccessTotal, roleTotal, directUserTotal }`;
  `GET functions/{id}/access/roles?organizationId=&search=&page=&pageSize=` (≤50; roles of the organization with
  `hasAccess`) and `GET .../access/users?...` (users whose `Permissions.<org>` hold the resource; id, name, email only).
  Unknown or unsafe organization id → 404; bad function id, page or page size → 400.
- **Role changes** are made from the browser with IAM's own `POST iam/roles/assign-permissions` (IAM checks
  `blocks-iam::iam::mutate-roles` and the grant scope); OS never writes `Roles`. A caller without the right sees the
  roles read-only.
- The IAM role page shows resource group `functions` as "Functions · from function app", each row with a link to the
  function.
- Not done by OS: IAM's archive also removes the resource from the sign-up default permissions; OS never adds it there
  and does not touch that tenant setting.

### Config and secret status

- `PUT settings/config/{key}` `{ value, expectedVersion? }` and `DELETE settings/config/{key}?expectedVersion=` →
  the settings view. One key per call; key `[A-Za-z0-9._-]{1,128}`, value ≤4096 chars, at most 100 keys (400).
  Read, change and compare-and-swap on the settings version (whole `Config` map written, so keys with dots stay
  plain keys); a given `expectedVersion` that moved answers 409, without it a lost race is retried 3 times.
  Raises the version, writes the snapshot and sends the change signal (pods fetch the snapshot again). Removing an absent key changes
  nothing.
- `GET config-status?names=a,b&secrets=x,y` → `{ config: { a: { set } }, secrets: { x: { set } } }`, at most 100
  names each. Config: the key exists. Secret: it is in `secretNames` and exactly one vault secret has that name
  (same rule as `ctx.secrets.get`). Never returns values.
- Reserved keys `classic.*` (any case; kept by Blocks, e.g. `classic.workflowKey` for migrated old functions):
  functions read them as `ctx.config`, but every settings view leaves them out, `PUT`/`DELETE settings/config/{key}`
  and a `PUT settings` config holding one answer 400, and a `PUT settings` config save keeps the stored ones
  (compare-and-swap). `POST settings/classic-workflow-key` (function::manage) makes the workflow step key once
  (random, 32 bytes; a valid stored key is kept) and never returns it; check it with `config-status?names=classic.workflowKey`.
- `GET settings/lockfile` (function::read) → `{ set, sha256 }`; `PUT settings/lockfile` (function::manage) with
  `{ lockfile, expectedSha256 }` (null when none is stored) sets the package-lock.json the next build installs from
  (npm v7+, at most 5 MB; 409 when the stored one changed; audited `lockfile.set`). The builder still allows only
  registry sources and scans the packages; each deploy stores the build's own lockfile. Used by the migration tool.

### Monitor and deploys

- `GET monitor/runs` and `GET monitor/runs/{requestId}`: relayed to the blocks-functions service
  (`GET /v1/tenants/{t}/runs`, `/runs/{requestId}`); runs and their logs live there (`FunctionRuns`), not in OS.
- `GET deploys` items now carry `buildStatus` (null until the build reported), `errorCount`, `warningCount` and
  `findings` (first 5 build errors `{ code, where, message, fix }`; only for builds stored before 2026-12, which still hold their report). Full report: `GET monitor/builds/{buildId}`, read from the service.

## Stores

Root DB: `FunctionAppTenants`, `FunctionAppDeploys`, `FunctionAppServiceBatches` (batch ids, TTL 2 days).
Project's IAM (written by OS only for function permissions, see above): `Permissions`, role `Count` in `Roles`.
Tenant DB: `FunctionWorkspaceBlobs`, `FunctionWorkspaceCommits`, `FunctionWorkspaceHeads`, `FunctionWorkingCopies`,
`FunctionAppLockfiles`, `FunctionAppScanResults` (code check per commit, index on `CommitId`, TTL 30 d on `CreatedAt`), and monitor data with TTL on `ReceivedAt`:
`FunctionMinuteStats` (7 d), `FunctionPodEvents` (30 d), `FunctionAppBuilds` (14 d), `FunctionAppAuditEvents` (365 d),
`FunctionAppMonitorBatches` (2 d).
`FunctionAppBuilds` rows hold the status, counts and hash of a build; the report text is read from the service when asked.
New workspaces start with the log-only default files `middleware/default.ts`, `lib/index.ts` and `init.ts`
(`WorkspaceDefaults`); `functions/`, `middleware/` and `lib/` take up to 4 sub-folders and ids are file names. Runs, logs, builds and audit use their own names, not the old runner's
collections (`FunctionRuns`, `FunctionRunLogs`, `FunctionBuilds`, `FunctionAuditEvents`, left in place, no longer
written). Login passwords: tenant secrets
`fn-app-redis-password`, `fn-app-mongo-password` (type service).
