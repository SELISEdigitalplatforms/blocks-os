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
- The tenant logins (Redis ACL user, DB user) are issued on the first deploy or rollback.
- The workflow "function" step calls the function over HTTP through the Gateway (see "Workflow function step").

### Writing and deploying functions

1. Write the code (`export default`) and commit.
   Use the current ctx names (types: `import type { FnHandler } from "@seliseblocks/client/functions"`):
   `ctx.request`, `ctx.response.setStatus/setHeader/setCookie`, `ctx.throwError`, `ctx.auth.requirePermission`,
   `ctx.secrets.get`, `ctx.cache.get/set/delete/increment/setExpiry/getMany`, `ctx.db.collection/transaction/
   toObjectId/newObjectId`, `ctx.queue.add`, `ctx.schedule.runAt`, `ctx.channels.publish/subscribe`, `ctx.websocket`,
   `ctx.state`, `ctx.log.debug/info/warn/error`, and `ctx.blocks` (a ready Blocks client, called as the caller).
   There is no `ctx.call` and no workflow start (`POST /fn/runtime/workflows/{id}/start` is removed); run another
   function in the background with `ctx.queue.add`.
2. `POST /api/logic/functionapp/deploys { "commitId": "..." }` — the service builds and rolls out; its Gateway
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
| `Blocks:BaseUrl` | the project's Blocks API for `ctx.blocks` (a ready `@seliseblocks/client`); bootstrap sends only `blocks: { baseUrl }`, no endpoint list. Empty = not offered |

Bootstrap also sends `auth` (cookie sign-in of browser callers, blocks-functions docs/security.md "Cookie sign-in"):
`thirdPartyCookieKey` = the tenant's `ThirdPartyJwtTokenParameters.CookieKey` (left out and logged when it is not a
valid cookie name) and `allowedOrigins` = the tenant's `Applications[].Domain` (`*` skipped). No `auth` when both are empty.
| `Service:BaseUrl`, `Service:Issuer`, `Service:Audience` | blocks-functions service and the JWT OS signs for it |
| `Service:SigningKeyPem` | RSA private key (secret) |
| `Service:CallbackToken` / `Service:MonitorToken` | bearer tokens the service sends (secrets; monitor defaults to callback) |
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
  visibility `public`: a malformed, expired or other-project token makes the call anonymous instead of 401/403).
  Any other key (for example `timeoutMs`) is refused at save.
- `POST functionapp/caller/role-permissions` `{ permissions: [≤50] }` → `{ granted }`: any signed-in user; which of
  the asked permissions the caller's own roles grant in its organization (Permissions collection). Used by migrated
  old functions, whose permission rules counted role grants.
- **Run grants** (old delegated retries; `Functions:App:RunGrants`: `Enabled` false by default, `Minutes` ≤120,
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
  Only the service gets tokens:
  `POST ~/fn/service/runtime/run-grants/token` `{ tenantId, runId, functionId, attempt 1–10, pod }` (callback token;
  the tenant is the one the door read) → one IAM token exchange per attempt, rising attempts only (409 replay, 404 no
  live grant / other function / ended); `.../release` deletes it. Every hold, issue, refusal and release is audited
  (`runGrant.*`); the grant id and the token are never logged or returned (except the token to the service).
- `.blocks/middleware/<name>.json` takes only `order` (whole number, required), `phases` (`before`, `after`,
  `error`; required), `name`, `match`.
- **Middleware match rule:** `match` takes only `functions: { include?, exclude? }` and `tags: { any?, all?, none? }`
  (each a list of names). Both parts must match (AND); a missing part matches all. Old keys `triggers`, `access`,
  `environments`, `roles`, `routes`, `methods` (in `match` or at the top) are refused with a fix text: tag the
  functions and match by tags.
- Same shape as the build contract (`blocks-functions/packages/contracts/src/build.ts`).

### Config and secret status

- `PUT settings/config/{key}` `{ value, expectedVersion? }` and `DELETE settings/config/{key}?expectedVersion=` →
  the settings view. One key per call; key `[A-Za-z0-9._-]{1,128}`, value ≤4096 chars, at most 100 keys (400).
  Read, change and compare-and-swap on the settings version (whole `Config` map written, so keys with dots stay
  plain keys); a given `expectedVersion` that moved answers 409, without it a lost race is retried 3 times.
  Raises the version and sends the change signal (pods fetch bootstrap again). Removing an absent key changes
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

- `GET monitor/runs?functionId&outcome&trigger&from&to&page&size`: outcome `ok`|`error`, trigger
  `http`|`action`|`queue`|`schedule`, from/to on `EndedAt` (UTC, from ≤ x < to).
- `GET monitor/logs?functionId&level&from&to&page&size` → `{ items, totalCount }` of `FunctionAppRunLogs`, newest
  first; level `info`|`warn`|`error`. Indexes `(TenantId, FunctionId, At)` and `(TenantId, At)`.
- `GET deploys` items now carry `buildStatus` (null until the build reported), `errorCount`, `warningCount` and
  `findings` (first 5 build errors `{ code, where, message, fix }`). Full report: `GET monitor/builds/{buildId}`.

## Stores

Root DB: `FunctionAppTenants`, `FunctionAppDeploys`, `FunctionAppServiceBatches` (batch ids, TTL 2 days).
Tenant DB: `FunctionWorkspaceBlobs`, `FunctionWorkspaceCommits`, `FunctionWorkspaceHeads`, `FunctionWorkingCopies`,
`FunctionAppLockfiles`, `FunctionAppScanResults` (code check per commit, index on `CommitId`, TTL 30 d on `CreatedAt`), and monitor data with TTL on `ReceivedAt`: `FunctionAppRuns` / `FunctionAppRunLogs` (30 d),
`FunctionMinuteStats` (7 d), `FunctionPodEvents` (30 d), `FunctionAppBuilds` (14 d), `FunctionAppAuditEvents` (365 d),
`FunctionAppMonitorBatches` (2 d).
The deploy callback may carry `log` (build log text, last 1 MiB kept) and `sbom` (CycloneDX JSON, max 2 MiB); both are
stored on the build in `FunctionAppBuilds` (14 d) and returned by `GET monitor/builds/{id}` (not by the list).
New workspaces start with the log-only default files `middleware/default.ts`, `lib/index.ts` and `init.ts`
(`WorkspaceDefaults`); `functions/`, `middleware/` and `lib/` take up to 4 sub-folders and ids are file names. Runs, logs, builds and audit use their own names, not the old runner's
collections (`FunctionRuns`, `FunctionRunLogs`, `FunctionBuilds`, `FunctionAuditEvents`, left in place, no longer
written). Login passwords: tenant secrets
`fn-app-redis-password`, `fn-app-mongo-password` (type service).
