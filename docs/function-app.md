# Tenant Function App (OS server side)

The functions of one tenant run as one Node app in pods (repo `blocks-functions`). OS keeps the source (a git-like
workspace in Mongo), settings, config, lockfile, plan, permissions and its own audit. Code:
`server/src/DomainServices/Functions.DomainService/TenantApp/`.

**OS BE and the Function BE have no link at all** (user decisions 2026-12-03 and 2026-12-06): no HTTP, no bus, no
Redis keys between them. The OS console calls the Function BE user API directly
(`<Blocks host>/api/fn/manage/...`, header `x-blocks-key` = the project (the only tenant source), the console's sign-in)
for deploy, rollback, pause/resume, status, live, runs, logs, the early scans, stats, pod events, the service audit and
the deploy history. The Function BE reads what it needs from the OS data read-only (see "What the Function BE reads").
Ownership: OS owns code, settings, config, versions, permissions; the Function BE owns scan, build, deploy, runtime,
runs, logs, monitor data and deploy history.

## The only runtime

- Since 2026-12-02 every tenant runs on the Function App (user decision: hard switch, no sandbox). The old runner
  (`sandbox/`), its OS run path and the old functions console are removed. There is no per-tenant switch and no
  rollback to the old path; an old `Runtime` field in `FunctionAppTenants` is ignored.
- Actions always go to the tenant inbox `fn:{<tenantId>}:in` on the tenant pods' Redis (nothing deployed = dropped, logged).
- `/api/fn/*` is served only by the cluster Gateway; OS has no `/api/fn` route any more.
- OS issues no pod logins (removed 2026-12-06): the Function BE gives the pods their logins.
- The workflow "function" step calls the function over HTTP through the Gateway (see "Workflow function step").

### Writing and deploying functions

1. Write the code (`export default`) and commit.
   Use the current ctx names (the types such as `FnHandler` are global: no import line):
   `ctx.request`, `ctx.response.setStatus/setHeader/setCookie`, `ctx.throwError`, `ctx.auth.requirePermission`,
   `ctx.secrets.get`, `ctx.cache.get/set/delete/increment/setExpiry/getMany`, `ctx.db.collection/transaction/
   toObjectId/newObjectId`, `ctx.queue.add`, `ctx.schedule.runAt`, `ctx.channels.publish/subscribe`, `ctx.websocket`,
   `ctx.state`, `ctx.log.debug/info/warn/error`, and `ctx.blocks` (a ready Blocks client, called as the caller).
   There is no `ctx.call`, no `ctx.runGrant` and no workflow start; run another function in the background with
   `ctx.queue.add`.
2. Deploy (the console does it): `POST <Blocks host>/api/fn/manage/deploys { "commitId": "..." }` → 202
   `{ deployId }`; the console follows `.../deploys/{deployId}/events` (SSE). The service reads the commit from the
   project database, builds and rolls out; its Gateway route (`/api/fn` + `x-blocks-key`) takes the tenant's traffic.
3. When the deploy succeeded, the console reads the build's lockfile (`GET .../deploys/{deployId}/lockfile`, as text)
   and records the result in OS: `POST /api/logic/functionapp/live` (see "Deploy result").

## Ingress

- `/api/fn/*` with `x-blocks-key`: the tenant cluster Gateway (`HTTPRoute` rendered by the service) routes to `fn-app`
  (or the waker).
- OS has no route the pods or the service call. The old `/fn/runtime/*`, `/fn/service/*`, `/fn/monitor/service-batches`
  and `/fn/.well-known/jwks.json` are removed.

## What the Function BE reads (read-only, no call to OS)

| Data | Where | Fields |
|---|---|---|
| Function settings of a tenant | tenant (project) DB `FunctionAppTenants`, `_id` = tenant id (C# property names, no camelCase) | `Config` (map), `SecretNames`, `PausedFunctions`, `WebSocketsEnabled` (absent = true), `WorkflowStepEnabled` (absent = true), `Plan` `{ Plan: free\|subscribed, MaxPods?, Size? { CpuRequest, CpuLimit, MemoryRequest, MemoryLimit } }` (absent = service defaults), `Version`, `Namespace`, `DeployedCommitId`, `PreviousCommitId`. Old fields (`RedisUser`, `MongoUser`, `MongoDatabase`, `LoginsIssuedAt`, `Runtime`) are no longer written |
| Commits, files, lockfile of the next build | tenant DB `FunctionWorkspaceCommits`, `FunctionWorkspaceBlobs`, `FunctionWorkspaceHeads`, `FunctionAppLockfiles` (`_id` = tenant id, `Lockfile` text) | as OS writes them |
| Tenant keys, domains, disabled, database | root `Tenants` (Genesis) | as Blocks writes them |

Test `FunctionAppSwitchTests.TheStoredRecord_KeepsTheFieldNamesTheFunctionBeReads` guards the `FunctionAppTenants` names.

## Tenant Redis (Actions and change signals)

OS writes to the tenant pods' Redis only, through `Functions:App:Redis:WriterConnectionString` (a login that may only
add to `fn:{t}:in` and `fn:{t}:changes`). There is **no fallback** to the Blocks Redis: an empty key answers 503
(`FN_UNAVAILABLE`) naming the key. Every settings or config change adds `{ type: "" }` to `fn:{t}:changes` after it is
saved; a failed signal is logged and the saved change stands (pods read their settings again when they start).

## Actions to the inbox (contract)

- **Path:** Genesis sends a Blocks action to the queue of each switch that is on (`blocks_logic_action_workflow_listener`,
  `..._function_listener`, webhook). The worker's one `BlocksActionConsumer` picks the side by the source queue
  (`MessageContext.Queue`): workflow queue = workflows only, function queue = functions only, unknown = both.
- **Function side** (`TenantApp/Actions/`): tenant from the message context; event id ≤256, action name by the one
  rule below, data ≤64 KB; the Function switch is read again (off = dropped); then one item per function of the
  **live commit** (`DeployedCommitId`) whose settings have the `action` trigger and list the name.
- **Item** on `fn:{t}:in`: `type=action`, `functionId`, `payload` (`{ id, action, time, organizationId, data }`),
  `attempt=0`, `enqueuedAt`, `idempotencyKey=action.<sha256(eventId)[..32]>.<functionId>`, `requestId`, `sender`
  (identity facts of the message context, no token; left out when over the pod limits).
- **Untrusted input:** action data and sender come from whoever caused the event. Functions must check them. A
  function's access rules ("Who can call", `access`) do not apply to action runs (the console says so on the Actions
  page and the Trigger page).
- **Delivery** (`ActionInboxDelivery`), per item, one failing item never stops the others:
  1. cap: `XLEN fn:{t}:in` ≥ 50,000 (`FunctionAppConstants.InboxMaxLength`) → dropped, warning, counter `fn_inbox_dropped_full`;
  2. write once: `SET fn:{t}:idem:q:<idempotencyKey> 1 NX EX 86400` → taken = skipped (`fn_inbox_duplicate_skipped`);
  3. `XADD`; a failure is tried again after 200 ms, 1 s, 3 s (`fn_inbox_write_retried`); after the last try the
     marker is deleted (a later delivery may write) and the item is dropped with an error log and `fn_inbox_write_failed`.
  Counters are on meter `Blocks.Os.FunctionInbox` (names only, no tenant data); no exporter is set up yet.
- **Why not rethrow to the bus:** Genesis `Consumer` logs and swallows a consumer's exception, and its Service Bus
  worker dead-letters a message whose handler threw. A throw never brings a redelivery, so OS retries locally.
- **Writer login:** XLEN and SET/DEL are used only when the writer login allows them; a `NOPERM` answer skips the cap or
  the marker (one warning per process) and the write still happens (the pods dedupe on `idempotencyKey`). The ACL change
  is in `devops-handoff.md`.
- **One Action name rule** (`ActionNameRules`, console `utils/action-name.ts`): `fn.` + a declared name by the
  blocks-functions rule (`actions.namePattern` / `actions.maxNameLength` of `GET /manage/rules`:
  `^[a-z][a-z0-9]*(\.[a-z][a-z0-9-]*){0,4}$`, ≤100), or a Blocks action `^[a-z][a-z0-9]*(\.[a-z][a-z0-9_-]*){1,4}$`
  (≤100). Checked at settings save (`actions[]`), for `.blocks/actions.json` names (without `fn.`), and in the trigger.
- **Background jobs** (`ctx.queue.add`, `ctx.send.function`) need no setting: every function can run them (user
  decision 2026-12-11). The `action` trigger is only for Blocks Actions.
- **Playground "send Action"** behaves like a real one: the Function switch must be on (409 with the reason), only the
  declared payload fields are kept, the sender is the signed-in user, and a full inbox answers 503.
- **The user of an Action run (Genesis delegation):** on the consumer's own flow `IDelegationGrantFactory.CreateForSendAsync`
  chains the Action message's grant, one grant per inbox item (`ActionRouterDelegation`); the item gets `grant` and
  `senderSig` (the `sender` JSON signed with the sender key, `FunctionSenderSigner`, input
  `blocks-fn-sender/v1|tenant|grant|sender`, ECDSA P-256 SHA-256, IEEE P1363, base64). The pod checks it with the public
  key from its bootstrap: valid = the run acts for that user (`ctx.user`, `ctx.blocks` through the service's token
  exchange); else no user. No user on the message, no key or no grant = no fields. An item that was not written
  (duplicate, full inbox, failure) has its grant removed at once. The grant id is never logged.
- **Around a deploy:** routing follows `DeployedCommitId`, which moves only when the console records the deploy
  (`POST functionapp/live`). The console tries that call again after 1 s, 3 s and 10 s on a network error, 5xx, 409 or
  429 (a 400/404 is final); the dashboard catches up a missed one on its next load.

## Deploy result

`POST functionapp/live` (function::manage) `{ deployId, kind: deploy|rollback, commitId, lockfile? }` → the settings
view. The console sends it when a deploy or rollback it followed succeeded, and the dashboard sends it for the newest
succeeded deploy OS has not recorded (`liveDeployId` in `GET settings` is the last recorded one; one try per page
session). Rules:
- `deployId` is the Function BE deploy id (`d` + 20 hex); `commitId` (1–128) must be a commit of the project (404);
  for a rollback it is the commit of the build it returned to (the deploy record's `commitId`, else the deploy in the
  list with the same `buildId`; the console records nothing when it cannot tell). `lockfile` only with `deploy`, an npm
  v7+ lockfile of at most 5 MB, stored as the next build's lockfile.
- Once per deploy id (the last 20 are kept in `FunctionAppTenants.LiveDeployIds`): a repeat changes nothing. The live
  commit moves by compare-and-swap; the commit live before becomes `PreviousCommitId` (kept when the live one stays).
- Function permissions are reconciled (also on a repeat) and the change is audited `deploy.live` / `rollback.live`.

## Settings (`Functions:App`, logic area view)

Names only; values come from the environment or the vault.

| Key | Meaning |
|---|---|
| `Redis:WriterConnectionString` | the tenant pods' Redis login for Actions and change signals (secret; no fallback) |
| `Npm:RegistryUrl`, `Npm:TimeoutSeconds`, `Npm:CacheMinutes` | package search |
| `SenderSigningKey` | EC P-256 private key (PKCS#8 PEM, secret) that signs inbox senders and the step's send depth; the same key as blocks-functions `FunctionsSenderSigningKey`. Empty = Action runs get no user, steps pass no depth |
| `Gateway:BaseUrl` | the cluster Gateway that serves `/api/fn` (internal DNS, not a secret; default `http://fn-gateway-envoy.envoy-gateway-system.svc`). Empty = the workflow function step fails with "not set up" |

Removed 2026-12-06: `Mongo:Url`, `Blocks:BaseUrl` (pod logins and the snapshot), `RunGrants:*`.

## Workflow function step (node type `function`, v3)

- One HTTP call per input item to `<Gateway:BaseUrl>/api/fn/<id>` (call by id, method of the step, default POST) or
  `/api/fn/<route path>` (a declared route `"METHOD /path"`; `:name` and `*` parts filled from `pathParameters`, each
  value URL-encoded; `.`/`..` refused). Query, extra headers and the body (`inputMode` `item` | `expression` | `none`;
  GET/HEAD send none) take `{{…}}` values.
- `x-blocks-key` is always the workflow's project (set by the engine after the step's headers). The step may not set
  `x-blocks-key`, `Authorization`, cookies, `x-fn-*`, `proxy-*` or framing headers (the step fails, nothing is sent).
- Bearer token = the delegated token of the user who started the run (`IWorkflowAuthService`); runs without a signed-in
  user (schedule, Action, email, anonymous webhook) send none. The token is never logged.
- **Loop limit:** a run started by a function's `ctx.send.workflow` carries the send depth in Genesis `Baggage`
  `fn.hop` (every message of the run keeps it). The step sends it as `x-fn-event-hop` with `x-fn-event-hop-sig` (signed
  with `SenderSigningKey`, input `blocks-fn-hop/v1|tenant|hop`); the pod accepts it only with a valid signature and
  refuses the fifth send, so a function → workflow → function loop stops. No depth or no key = no headers.
- "Wait up to" `timeoutSeconds`: default 60, 1 to 120 (the runtime answers 504 `FN_TIMEOUT` after 120 s). No answer in
  time, or 504 `FN_TIMEOUT`: "The function did not answer within N s. For longer work, start it in the function with
  ctx.queue.add(...) and answer at once."
- Output per item: `{ status, headers (content-type, content-length, content-language, cache-control, etag,
  last-modified, location, retry-after, x-request-id), body (parsed JSON, else text) }`. A non-2xx answer fails the item
  with the function's `{ code, message, fix }`; 401/403 without a token says the function needs a signed-in caller; 403
  with a token says a role or permission is missing. A step with a failed item fails. No continue-on-error or retry
  setting (no workflow node has one today).
- Steps saved as v1/v2 (`functionId`, `inputMode`, `inputExpression`) run in the same node as a POST by id (the migration
  rewrites them to v3; the old migrated-step behaviour and its `classic.workflowKey` were removed 2026-12-06).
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
a version or an add. The console runs them against the Function BE (OS BE stores nothing and calls nothing):

- Packages: `POST .../scans/packages { packages: [{ name, version }] }` → 202 `{ scanId }`, then
  `GET .../scans/{scanId}` until `done` (result `{ results: [...] }`) or `failed`.
- Code check of a saved version: after a commit or restore the console takes the `.ts` files added or changed against
  the parent commit (`workspace/diff?from=<parent>&to=<commit>`; not `.d.ts` or settings; at most 50 files and 2 MiB),
  sends `POST .../scans/code { files }` → 202 `{ scanId }` and polls `GET .../scans/{scanId}` (2 minutes at most) for the
  PROBLEMS panel. Results are kept by the service for 1 hour; nothing is stored per commit.

### Settings files (strict at save)

- `.blocks/functions/<id>.json` takes only: `name` (≤128), `visibility` (`public`|`private`), `triggers`
  (`http`, `action`, `schedule`, `websocket`), `routes` (≤50 × `{ method: GET|POST|PUT|PATCH|DELETE|HEAD, path ≤256 }`),
  `schedules` (≤5 × `{ cron: 5 fields, payload? }`), `tags` (≤20 × ≤64 chars), `skipMiddleware` (≤100 names),
  `bodyLimitBytes` and `rateLimitPerMinute` (positive whole numbers), `schema` (any), `actions` (OS-only, ≤100
  Action names by the one Action name rule, see "Actions to the inbox"),
  `allowImpersonatedToken` (true|false), `invalidToken` (`refuse`|`anonymous`; `anonymous` only with
  visibility `public`: a malformed, expired or other-project token makes the call anonymous instead of 401/403),
  `access` (private only: `{ roles?, permissions?, roleMatch?, permissionMatch?, combine? }`, or
  `{ resource }` alone: 1–256 characters, not blank; combined with the others it is refused with the build's
  `ACCESS_RESOURCE_EXCLUSIVE` text). Any other key (for example `timeoutMs`) is refused at save.
- `POST functionapp/caller/role-permissions` `{ permissions: [≤50] }` → `{ granted }`: any signed-in user; which of
  the asked permissions the caller's own roles grant in its organization (Permissions collection). Used by migrated
  old functions, whose permission rules counted role grants.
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
- **After a successful deploy or rollback** (`POST functionapp/live`, also on a repeat): resources of the live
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
  Raises the version and sends the change signal (pods read their settings again). Removing an absent key changes
  nothing.
- `GET config-status?names=a,b&secrets=x,y` → `{ config: { a: { set } }, secrets: { x: { set } } }`, at most 100
  names each. Config: the key exists. Secret: it is in `secretNames` and exactly one vault secret has that name
  (same rule as `ctx.secrets.get`). Never returns values.
- `GET settings/lockfile` (function::read) → `{ set, sha256 }`; `PUT settings/lockfile` (function::manage) with
  `{ lockfile, expectedSha256 }` (null when none is stored) sets the package-lock.json the next build installs from
  (npm v7+, at most 5 MB; 409 when the stored one changed; audited `lockfile.set`). The builder still allows only
  registry sources and scans the packages; the console stores the build's own lockfile when a deploy succeeded (`POST functionapp/live`).

### Monitor and deploys

- Runs, run logs, live view, status, stats, pod events, the service audit and the deploy list come from the Function BE
  (the console calls it); OS stores none of them. Build summaries and reports are in the deploy records
  (`GET .../deploys`, `GET .../deploys/{deployId}`).
- `GET functionapp/monitor/audit?page=&size=` (function::read): the OS audit (`source: os`: settings, config, plan,
  lockfile, live commit, permissions, playground sends), newest first, page size 1–100. The dashboard shows it merged
  with the Function BE audit (`source: service`); one side that cannot answer is left out.
- `GET functionapp/plan` (function::read) and `PUT functionapp/plan` (function::manage) `{ plan: free|subscribed,
  maxPods? (1..50, free = 1), size? { cpuRequest, cpuLimit, memoryRequest, memoryLimit } }`: stored on
  `FunctionAppTenants.Plan`; the Function BE reads it from there.

## Stores

Tenant DB (the request's project, `IDbContextProvider.GetCollection`): `FunctionAppTenants`.
Project's IAM (written by OS only for function permissions, see above): `Permissions`, role `Count` in `Roles`.
Tenant DB: `FunctionWorkspaceBlobs`, `FunctionWorkspaceCommits`, `FunctionWorkspaceHeads`, `FunctionWorkingCopies`,
`FunctionAppLockfiles`, `FunctionAppSavedRequests` and `FunctionAppAuditEvents` (OS audit, TTL 365 d on `ReceivedAt`).
New workspaces start with the log-only default files `middleware/default.ts`, `lib/index.ts` and `init.ts`
(`WorkspaceDefaults`); `functions/`, `middleware/` and `lib/` take up to 4 sub-folders and ids are file names.
No longer written (removed 2026-12-06, left in place, old rows expire by TTL or can be dropped): root
`FunctionAppDeploys`, `FunctionAppServiceBatches`; tenant `FunctionAppBuilds`, `FunctionPodEvents`, `FunctionMinuteStats`,
`FunctionAppMonitorBatches`, the service rows of `FunctionAppAuditEvents` (`source: service`); the Blocks Redis keys
`fnsys:*`; the tenant secrets `fn-app-redis-password`, `fn-app-mongo-password`. Older leftovers:
`FunctionAppScanResults`, `FunctionAppPendingLockfiles`, and the old runner's `FunctionRuns`, `FunctionRunLogs`,
`FunctionBuilds`, `FunctionAuditEvents`.
