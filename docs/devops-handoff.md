# DevOps handoff

Ingress and gateway changes are applied by the devops team from this file; no task changes them. One section per area,
added as the area folds into the Api.

## Legacy os-host paths

The old os console calls several non-os services through the os host with plain `/api/<path>` URLs, for example
localization's `/api/Key/Gets` and `/api/Module/Gets`. On the old deployment, path rules on the os ingress sent those
to the right service. The merged console keeps these URLs unchanged.

The Api now routes old os-host paths to the area that serves them itself
(`LegacyOsRouteRewriteMiddleware`, first in the pipeline, before authentication and tenant validation). For a request
to `/api/<path>` whose first segment is not an area name (`os`, `data`, `logic`, `localization`, `monitor`, any
casing):

1. If an os endpoint matches `/api/os/<path>` for the request's HTTP method, it goes to os.
2. Otherwise, if exactly one other area has an endpoint matching `/api/<area>/<path>` for that method, it goes to
   that area.
3. Otherwise (no area, or more than one other area), it goes to os, so an unknown path returns 404 as before.

Matching uses the Api's registered endpoints and normal routing rules (templates, parameters, constraints, case-insensitive
literals, HTTP method). Nothing is configured by hand: when an area folds into the Api, its paths are picked up
automatically. Paths that already start with an area (`/api/data/...`, `/api/OS/...`) are not changed.

**What this means for ingress (os host):** the Api routes every old os-host `/api/<path>` to the area that owns it,
so the os host needs no per-path rule to any other service. Send all of `/api/*` on the os host to the
blocks-os-net-react Api. That includes `/api/NotificationHub` once logic folds in (Phase 5): it is then a logic endpoint and
the rewrite sends it to `/api/logic/...` like any other path (WebSocket upgrade allowed on `/api/*`). Until Phase 5 the
console opens the hub on `BLOCKS_LOGIC_BASE_URL`, the old logic host, as today. The old data, logic, localization and
monitor hosts still need their per-host aliases (next section).

`server/tests/Api.Tests/Routing/LegacyRouteCoverageTests` checks this against the cut-off snapshots: every data,
localization and monitor `/api/<route>` that os does not serve and exactly one area serves resolves to that area, for its
own HTTP method only (another method stays on os: 404/405 as before). At the cut-off no data, localization or monitor
route is served by more than one area, and none is shadowed by an os route; the test lists such routes explicitly, so a new
overlap fails it and must be added here. Monitor's old controller is named like its area (`/api/Monitor/GetMonitorList`):
a path whose first segment is an area name stays an area path, unless that area serves nothing there and exactly one area
serves the whole path as an old route; then it goes to that area (`/api/monitor/Monitor/GetMonitorList`).

## Old hosts: per-host alias table

Each old Api host keeps answering its old paths by forwarding them to the merged Api on the environment's os host. The
alias rewrites the path to the owning area's prefix; this table supersedes any "forward `/api/*` unchanged" wording below.
Every route is the area's snapshot (`server/tests/Api.Tests/Parity/snapshot/<area>.json`); keep the `Host` header (Genesis
matches the tenant by domain) and allow WebSocket upgrades.

This table is the summary from Phase 1 to 4. The per-environment tables, the logic and mailbox hosts and the
full rules are in "Switch-over: what devops applies" below; where the two differ, that section wins.

| Old host | Old path | Forward to (os host, merged Api) | Lifetime |
|---|---|---|---|
| data (`dev-data.blocksdevelopers.com`, `stg-data.blocksdevelopers.com`, `data.seliseblocks.com`) | `/api/<route>` for every route of `data.json`, including `/api/gateway` and `/api/gateway/**` | `/api/data/<route>` | until every caller uses the os host |
| data | `/api/Log/*` and the other os paths the OLD data console calls | `/api/os/<path>` (or the os host unchanged: the legacy rewrite resolves them) | until the old data console is retired |
| localization | `/api/<route>` for every route of `localization.json` | `/api/localization/<route>` | until every caller uses the os host |
| localization | `GET /api/Key/GetUilmFile`, `GET /api/Key/GetUilmManifest`, `GET /api/Language/Gets`, `GET /api/Module/Gets` (anonymous) | `/api/localization/<same path>` | **permanent** (external sites, apps and plugins call them) |
| monitor | `/api/<route>` for every route of `monitor.json` | `/api/monitor/<route>` | until every caller uses the os host |
| monitor | `GET /api/Health/Ping/{id}` (anonymous heartbeat ping) | `/api/monitor/Health/Ping/{id}` | **permanent** (customers' cron jobs and agents call it) |
| logic | `/api/<route>` for every route of `logic.json`, including `/api/fn/**`, `/api/proxy/gateway/**` and the WebSocket hub `/api/NotificationHub` (any casing) | `/api/logic/<route>` (hub: `/api/logic/notificationHub`, WebSocket upgrade allowed) | until every caller uses the os host; `/api/fn/**`, `/api/proxy/gateway/**` and webhooks `/api/Workflow/Webhook/**` are **permanent** (tenants' clients and third parties call them) |
| logic mailbox (MailBoxSyncService host) | `POST /SesEvents/Receive` (Amazon SNS) | `/logic/SesEvents/Receive` (outside `/api`, no tenant) | **permanent** while the SNS subscription points at it |
| every old host | `/ping` | `/ping` (the Api serves it, same path) | **permanent** alias on every old host: seeded outbound monitors (`MonitorConfigurations`) call `https://{data,logic,localization,monitor}.<domain>/ping` (see "Permanent aliases") |
| every old host | `/health/live`, `/health/ready`, `/swagger*` | the same path (the Api serves them for the whole service) | same path kept in the host's alias table; not permanent |

The same request sizes, buffering and timeouts as the os host (next section) apply to these aliases.

## os-host ingress settings

The Api enforces these too; the ingress must not cut a request short first, and must not buffer a streamed download.

| Path | Body size | Buffering and timeouts |
|---|---|---|
| `POST /api/data/files/UploadFileToLocalStorage` and `POST /api/data/files/upload-file-to-local-storage` (one action, two routes) | at least 101 MiB (the action's limit is 105,906,176 bytes) | request buffering off (nginx `proxy_request_buffering off`) |
| `/api/data/gateway/**` (REST) | 10 MiB | |
| `GET /api/data/objects/download-zip` | | response buffering off (nginx `proxy_buffering off`), read/send timeouts of minutes: it streams a zip built on the fly (anonymous; the ticket is the credential), and large zips are otherwise cut or held in the ingress |
| every other path | 15 MiB (os, data, localization and monitor keep the old 15 MB form limit) | |

What devops must prepare outside this repo for each folded-in area. One section per area; areas add their own.

## Localization

### Keys the merged secret document must carry

The Api and the worker (localization part) read only the document `blocks-secret-os-net-react` (collection `KeyValueStores`).
These localization keys are not in any appsettings file and must be copied into it from `blocks-secret-localization`
(top level, or under `Areas:Localization:<key>`; a value under `Areas:Localization` is lifted to the top level for the
worker and seen first by the Api's localization area):

| Key | Used by |
|---|---|
| `Salt` | decrypting `AzureOpenAIEncryptedSecret` (assistant). appsettings holds a fallback under `Areas:Localization:Salt`; a value in the document wins |
| `AzureAIEndpoint` | Azure OpenAI endpoint of the assistant |
| `AzureOpenAIEncryptedSecret` | encrypted Azure OpenAI key |
| `AzureAIEncryptionKey` | key that decrypts `AzureOpenAIEncryptedSecret` |
| `FrontendRuntime.BLOCKS_PUBLIC_API_BASE_URL` | public API base URL the console shows in the extension guides (the merged console rewrites the `__BLOCKS_PUBLIC_API_BASE_URL__` token) |

The vault values `AzureOpenAIEncryptedSecret`, `AzureAIEndpoint`, `AzureAIEncryptionKey`, `ChatGptEncryptedSecret` and
`ChatGptEncryptionKey` (class `LocalizationSecret`) are still read from the Genesis cloud vault at startup, as before.

### Anonymous endpoints external callers use

These four paths are **permanent aliases** on the old localization host (see the alias table): external sites, apps and
the WordPress plugin keep calling them, and they keep working there. On the os host they need nothing (the legacy rewrite
sends them to localization). The Api serves them at:

| Old path (permanent alias) | Served at |
|---|---|
| `GET /api/Key/GetUilmFile` | `GET /api/localization/Key/GetUilmFile` (ETag, `no-cache`, 304) |
| `GET /api/Key/GetUilmManifest` | `GET /api/localization/Key/GetUilmManifest` |
| `GET /api/Language/Gets` | `GET /api/localization/Language/Gets` |
| `GET /api/Module/Gets` | `GET /api/localization/Module/Gets` |

Response compression (brotli, gzip) is applied under `/api/localization` only.

## data (Task 12)

**What the old data host saw on the wire.** `import/blocks-data/server/Api/appsettings*.json` set no `SwaggerOptions:PathBase`,
and the Api never called `UsePathBase`, so the old data host received `/api/...` itself: the public gateway
`api.domain.com/data/v4/*` already *rewrites* the path (drops `/data/v4`, adds nothing; it is not a path base) before it reaches
the data host. Assumption (to be confirmed against the ingress definitions devops owns): the gateway keeps doing the same
rewrite and only its upstream changes.

| Caller today | After switch-over |
|---|---|
| `api.domain.com/data/v4/gateway...` (GraphQL and REST), `.../files/...`, `.../objects/...`, every other data route | retarget to `os.seliseblocks.com` with the rewrite `/data/v4/<rest>` to `/api/data/<rest>`. `Host` header kept (Genesis matches the tenant by domain) |
| Old data console host / service-to-service URLs on the data host | per-path alias on the old data host: `/api/<route>` to `/api/data/<route>` for every route of `server/tests/Api.Tests/Parity/snapshot/data.json`; WebSocket upgrade allowed. `/api/gateway` to `/api/data/gateway` |
| Calls the data console makes to os (`/api/Log/*`, `/api/Notification/Save`, `/api/Storage/Gets`) | the merged console calls `/api/os/...` itself (`api.os`), so it needs no alias. The OLD data console, still on the old data host, keeps calling `/api/Log/*`: alias `/api/Log/*` and the other os paths of that console to `/api/os/<path>` (or send them to the os host, where the legacy os rewrite resolves them) |
| Data console SignalR | `@seliseblocks/genesis-os` 4.5 builds the hub URL itself as `${BLOCKS_LOGIC_BASE_URL}/api/NotificationHub` (WebSocket, no negotiation), and the data module only listens to its window events. Until logic folds in (Phase 5), `BLOCKS_LOGIC_BASE_URL` stays on the old logic host. Once it does, `BLOCKS_LOGIC_BASE_URL` is the os host and the Api's legacy rewrite sends `/api/NotificationHub` to logic (see "Legacy os-host paths"); no ingress map is needed |
| `/ping`, `/health/live`, `/health/ready`, `/swagger*` | served once by the Api at the same paths; on the old data host the alias table keeps the path, and `/ping` is a **permanent** alias (seeded outbound monitors call it) |

What the Api accepts (so the alias table can be checked against it): every data route at `/api/data/...`; the GraphQL
endpoint at `POST|GET /api/data/gateway`; REST at `/api/data/gateway/{entity}`, `/api/data/gateway/{entity}/{id}`,
`POST /api/data/gateway/{entity}:{verb}`. The old path `/api/gateway/...` is also accepted on the os host (the legacy rewrite
sends it to the data area). The old data host uses the per-host alias table above (`/api/<route>` to `/api/data/<route>`);
the earlier "forward `/api/*` unchanged" option is superseded by that table.

Text returned to callers keeps the old public path: the `Location` header of a created record and the 404 problem detail say
`/api/gateway/...`, so response bodies do not change. Graph Log stores `PathBase + Path`: history shows
`/api/data/gateway/...` from switch-over on (accepted).

Not covered by an alias, to be inventoried and repointed before switch-over: in-cluster callers that use the data service's
k8s service name.

### data: request sizes, buffering, hosts, keys (fix round 1)

**Body sizes, buffering and timeouts:** see "os-host ingress settings" above (upload 101 MiB with request buffering off,
REST 10 MiB, `download-zip` with response buffering off and long timeouts, 15 MiB elsewhere).

**Hosts per environment.** The console and the Api are on each environment's os host (dev `dev-os.blocksdevelopers.com`, stg `stg-os.blocksdevelopers.com`, prod `os.seliseblocks.com`); the old data hosts (`dev-data.blocksdevelopers.com`, `stg-data.blocksdevelopers.com`, `data.seliseblocks.com`) get the per-path alias above. `FrontendRuntime:BLOCKS_DATA_BASE_URL` is the os host of the environment: the console opens `${BLOCKS_DATA_BASE_URL}/swagger/index.html` from its API-docs buttons, and the Api serves Swagger at `/swagger`, so a `BLOCKS_DATA_BASE_URL` still on the old data host sends users to the old Swagger.

**Repointed in the appsettings (was carried to Phase 5).** `DownloadFilesControllerUrl` is read from the root configuration by `SftpStorageService` (not per area, and the secret merge in `db-scripts/seed-root.js` forces one root value). The Api's `appsettings.dev.json` and `appsettings.stg.json` and the worker's own appsettings now name the os host's data route, `https://<env>-os.../api/data/files/DownloadFile`, instead of the old logic host's `/api/Files/DownloadFile` (which the logic host never served). `NotificationServiceUrl` (`Areas:Data:*`, `Areas:Localization:*`, and the worker's appsettings) now names `https://<env>-os.../api/logic/Notifier/SendSecretNotification` (prod `https://os.seliseblocks.com/...`). **Devops:** a value in the secret document or gitops overrides these files; check that any such value (prod `DownloadFilesControllerUrl` lives there) names the os host too.

**Data gateway rate limit.** GraphQL, REST, `gateway:batch` and `schema-exchange/import-data` count each HTTP request of a
signed-in user or client once (a batch is one request, whatever it holds):

- They share the Api's `UserRateLimitPerSecond` count with every other call that caller makes to the Api; over it the
  caller is refused on all of them for 30 seconds. Gateway calls were not counted before, so **check the value against
  the real gateway traffic per user and per client before switching this on in production** and raise it where one caller
  sends more: an app's backend or a workflow's Data Action with one client credential is one caller. The Data Action step
  does not retry a 429: each refused item becomes an error item.
- **Production starts with it off** (`DataGateway:RateLimits:Enabled` is `false` in `appsettings.prod.json`). Set it to
  `true` once the value is confirmed.
- **Anonymous requests** are not counted here; limit them per IP in front of the Api. Workflows call the gateway through
  its public address, so that limit has to allow the clusters' own outgoing addresses.
- A refused request gets 429 with `Retry-After`; REST and batch use the gateway's problem body with code `RATE_LIMITED`.
  Counted answers, refused or not, carry `RateLimit-Policy` and `RateLimit`. When Redis cannot answer, requests run
  uncounted and without these headers.

**Keys the merged secret document must carry, or the appsettings must default** (all read by data code; a missing one is the code's default):

| Key | Where | Note |
|---|---|---|
| `DataGateway:GraphQL:DeprecatedSince`, `:SunsetDate`, `:MigrationGuideUrl` | secret document or appsettings | when unset, no `Deprecation`/`Sunset`/`Link` headers and an empty `__BLOCKS_GRAPHQL_DEPRECATED_SINCE__` |
| `DataGateway:Rest`, `DataGateway:Rest:EntityViewCache` | secret document or appsettings | REST limits and the entity view cache; `MaxBulkItems` (default 1000) also limits a GraphQL `insertMany` |
| `DataGateway:MaxPageSize`, `DataGateway:SchemaVersionPollSeconds` | secret document or appsettings | |
| `DataGateway:RateLimits:Enabled` | secret document or appsettings (optional) | default `true`, `false` in `appsettings.prod.json`; `false` stops limiting the data gateway only (one warning in the startup log). See "Data gateway rate limit" above |
| `DataGateway:SchemaImport:PreviewDuplicateCheckBudgetSeconds` | Api appsettings (optional) | the overall time, in seconds, of one import review's unique-index duplicate checks; missing or not positive means 20 |
| `VerioSystemSettings:ApiKey`, `:BaseUri` | secret document | the worker (data part) and the Api |
| `ChatGptEncryptedSecret`, `ChatGptEncryptionKey`, `AiCompletionUrl`, `ChatGptTemperature` | Key Vault / secret document | the regex assistant. `AiCompletionUrl` and `ChatGptTemperature` may be kept per area (`Areas:Data:*`, `Areas:Localization:*`) when data's and localization's old values differ: the regex assistant reads data's view, localization's assistant reads localization's |
| `FrontendRuntime:BLOCKS_GRAPHQL_PUBLIC_URL`, `:BLOCKS_DATA_IMPORT_SAMPLE_FILE` | secret document | filled into `runtime-config.js` |
| `Csp:ExtraFrameSrc`, `Csp:ExtraMediaSrc` | Api `appsettings.<env>.json` (set), override per environment with `Csp__ExtraFrameSrc` / `Csp__ExtraMediaSrc` | **required for file previews**: the storage console's PDF iframe and video/audio players load the pre-signed storage URL itself, and `frame-src`/`media-src` allow only `'self'` plus these (no `blob:`). The files set the storage host the old consoles allowed (`https://blocksdev.blob.core.windows.net`, from `Csp:ExtraConnectSrc`/`ExtraImgSrc`); `appsettings.stg.json` and `appsettings.prod.json` set both to `""` (only base and dev carry the dev storage host). **Switch-over blocker:** set `Csp__ExtraFrameSrc` and `Csp__ExtraMediaSrc` to the real storage origin per environment (stg, prod, a tenant's own S3/Azure/GCS account); without it, file previews are blank |

### Content-Security-Policy of the one console (accepted differences)

The merged console has one policy (`Blocks.Hosting.Web.ContentSecurityPolicy`): os's, plus the sources the other consoles
need. Differences from the old consoles, accepted:

- data's `default-src 'self' blob:` is not carried. `frame-src` and `media-src` are `'self'` plus `Csp:ExtraFrameSrc` /
  `Csp:ExtraMediaSrc` (the storage hosts above; stg and prod must set them, see the switch-over blocker); there is no `blob:` in them and no `worker-src` (Vite emits Monaco's
  `?worker` imports as same-origin files, which `script-src 'self'` allows). `img-src` keeps `blob:` and `data:`.
- `object-src 'none'` (data's and monitor's consoles had it) is kept for the one console.
- `connect-src` and `img-src` carry monitor's extra hosts (`Csp:ExtraConnectSrc` / `ExtraImgSrc`).

## Monitor

### Permanent alias

`GET /api/Health/Ping/{id}` (anonymous) is the heartbeat customers' jobs call: a **permanent alias** on the old monitor host
to `/api/monitor/Health/Ping/{id}` (see the alias table). Pings land in the shared Redis heartbeat store, so any Api replica
can take them.

### Monitor checks run where the pings land, in one step

The worker's monitor part (`Worker__Modules=monitor` while it runs alone) runs the outbound monitor scheduler and the heartbeat checker ("No ping received" incidents) under one
Redis leader lease. The old side runs them in two deployments: the old monitor Api (heartbeat checker) and the old
monitor worker `blocks-monitor-worker` (outbound scheduler, a heartbeat checker, the config-update consumer). The checker
must run on the side that receives the pings, and only there. So the monitor ping route moves in its own step,
`docs/rollout.md` 3c, not with the other areas in 3b: retarget `monitor/v4/*` and add the monitor host's alias table and
console redirect, then at once scale both old monitor deployments to 0 and start the worker with `Worker__Modules=monitor`. Rollback step 2 does
the reverse in one step (stop that worker, start the old monitor Api and worker, switch the monitor route and alias
back). The time bound is the **shortest grace period** of the active heartbeat monitors (not interval plus grace):
when the pings leave a running checker, its deadline for a monitor is at most that monitor's grace away, so a checker
that runs longer than that without pings raises false "No ping" incidents with alert mails. `docs/rollout.md` 3c has
the read-only query for the shortest grace. When the switch cannot finish inside it, the rollout gives a
checkers-first order (stop the running checkers, move the routes, start the other side): no false incident, but pings
fail for those minutes. Two running sides would also ping every outbound monitor twice. There is no unique index on open incidents (changes to the shared collection are additive only), so two
services can also both insert an open incident for one outage. If the gateway cannot retarget monitor on its own, do 3b
and 3c in one change window with the checkers-first order.

The old **logic** Api pods run a third heartbeat checker, from `SeliseBlocks.MonitorDriver.OS` 4.1.0
(`RegisterBlocksObservabilityServices()` adds `HealthCheckBackgroundWorker`; no setting turns it off). It never receives a
ping, so it raises false "No ping" incidents today already. The rollout preconditions give a one-line hotfix for the
old logic repo, deployed before step 1; without it, it runs until the old logic Api pods stop (rollout step 7.2).

### Switch: checks here or in the standalone monitor service

A separate service (repo `blocks-monitor`) can take over the URL and heartbeat checks. One line in the code decides:
`ChecksRunInStandaloneMonitor` in `server/src/Hosts/Workers/Worker/Services/Monitor/MonitorChecksSwitch.cs`.

- `false` (now): the worker's monitor part runs the checks, as described above.
- `true`: the worker runs no checks. It keeps the "All monitors" alert recipients up to date and sends the in-app
  notifications of the incidents that service saved, under its own Redis lease `monitor:recipients`. The service marks
  such incidents in `MonitorIncidents` (`NotificationsUnsent`), so they wait while Blocks is down, for 24 hours at most.
  Only a monitor's latest state is sent. The Api still takes the heartbeat pings.

The checks must run in exactly one place, so keep this order:

- To `true`: deploy this version and wait until no old worker pod is left, then set `Checks__LiveProjects` in the
  standalone service.
- Back to `false`, and also before any rollback to a version from before the switch or to the old separate Monitor: wait
  until the standalone service's `/health/status` shows 0 `mailsWaiting` and `resultsWaiting`, empty `Checks__LiveProjects`, wait until no old pod of the standalone service is left, then deploy.

No checks run between the two steps, so do them close together. The value goes to every environment this version
reaches: the standalone service must be ready in each of them first. The worker logs its mode when it becomes leader.

### Operational notes

- A slow SMTP server or notification service holds one health worker for the length of the call. During a mass outage
  (many heartbeats missing at once) the alerts queue behind the workers (10 per leader), so the last alerts go out late.
- The worker's monitor part needs the shared Redis (leader lease, heartbeat store, `monitor:config-changed` signal); without Redis no
  heartbeat is checked (no false incidents either).

### Package note (SeliseBlocks.Driver.OS, Monitor part)

`IHttpHelperServices` and `IMonitorQueueManager` gained public members (`MakeHttpRequest` with a `CancellationToken`;
`IMonitorQueueManager.Clear`). This breaks only external code that implements these interfaces; callers are not affected.
State it in the release notes.

## Logic (Phase 5, stage B1)

### Quarantine container and bucket for logic's storage callers

Logic's old storage providers created only the tenant container (Azure) or used the tenant bucket (S3). Logic now goes through the one provider
implementation in `Storage.DomainService/Providers` (the one data uses), which also creates a private quarantine target next to the tenant's:
- Azure: the container `<tenant>-quarantine` (created with `PublicAccessType.None`, on first use). The storage account's key or SAS must be allowed to create containers.
- S3 and S3-compatible: the bucket `<tenant bucket>-quarantine` is created with `CreateBucket` when it does not exist. The access key logic uses for the tenant's
  `Default` storage configuration needs the `s3:CreateBucket` permission (and `s3:PutBucketPublicAccessBlock` where the provider code sets it). Before this change logic
  callers (Functions build artifacts, the Certificate upload) needed no such permission. A key without it fails the first call of a tenant with a storage error, which
  Functions turn into the image path (no artifact URL); the Certificate upload answers `storage_configuration_not_found`/a storage error.
- SFTP: nothing is created.
Grant the permission before the logic area is switched over, or pre-create the quarantine bucket per tenant.

### Logic notification throttle across replicas

The built-in notification throttle (`BuiltInNotification:ThrottleSeconds`, default 300) now holds across processes through a Redis key
`blocks:notification-throttle:<tenant>|<name>|<key>` (SET NX with the window as expiry; the Redis wait is bounded to 1 s). Without Redis, or when Redis does not answer, each
process keeps its own window (so two replicas can each send once per window).

### Monitor routes of logic (decision for B2)

Logic's `GetMonitorResponseTime` returns an empty answer for every range, as monitor's does: `MonitorPingRepoService` and its `MonitorPingLogs` read are removed (design 9.2) and nothing has written
`MonitorPingLogs` since ping logs were cut. Logic's eight `api/Monitor/*` routes (GetIncidentList, GetMonitorById, GetMonitorDetails, GetMonitorDownTime, GetMonitorList, GetMonitorListByRepoId,
GetMonitorResponseTime, IsExternalServiceConfigured) are served by monitor's controller at the same paths; logic's `IMonitorObservabilityService` facade was not moved (it only forwarded to those services).

### Logic area in the Api (Phase 5, stage B2)

- **Old os-host paths several areas serve** (`LegacyOsRouteResolver`): the area named by the path wins (`/api/Monitor/*` stays
  monitor's), and logic yields to the one other area whose services its copy wraps (`/api/Health/*` to monitor, `/api/Language/Gets`
  to localization), as these paths resolved before logic folded in. The monitor console called these on `BLOCKS_MONITOR_BASE_URL`;
  no console calls logic's copies. Old logic-host callers reach logic's copies through the logic alias (`/api/logic/...`).
  Logic routes os also serves (Project, People, Service, Notification, Mail and Certificate reads) stay on os on the os host.
- **Request sizes on the logic alias and the os host:** `/api/logic/Workflow/Webhook/**` and `/api/logic/Workflow/webhook-test/**` at least
  51 MiB with request buffering off; other logic paths 50 MiB (form values 5 MiB); `POST /csp-report` small.
- **SES:** SNS posts are now signature-checked; a post that fails is answered 400 and nothing is fetched. The SNS subscription itself does
  not change. The Api fetches SNS signing certificates from `sns.<region>.amazonaws.com` (egress to it must be allowed) and confirms
  subscriptions only to `*.amazonaws.com`.
- **SES topic allow-list (`Ses:AllowedTopicArns`).** The signature proves only that AWS SNS sent a message: any AWS account
  can subscribe `/logic/SesEvents/Receive` to its own topic and then post SES-shaped events for any `X-Tenant-Id`. Set
  `Ses:AllowedTopicArns` (secret document or environment, `Ses__AllowedTopicArns__0=arn:aws:sns:<region>:<account>:<topic>`,
  or one value with ARNs separated by commas; `Areas:Logic:Ses:AllowedTopicArns` also works) to the topic(s) of today's SNS
  subscription: a confirmation or notification from any other topic is answered 400 and nothing is fetched, confirmed or
  recorded. Empty or unset allows every topic, as the old receiver did. Set it before rollout step 2, then send the test
  SES event. The receiver reads the list once, at startup (the processor is a singleton): after changing it, restart
  the Api pods (rolling restart) and send a test SES event again.
- **Hub:** genesis-os opens `${BLOCKS_LOGIC_BASE_URL}/api/NotificationHub?x-blocks-key=...` over WebSocket without negotiation and with the
  host cookie; on the os host that is same-origin, so no Authorization header is needed.

### Logic Identifier reads keep logic's behaviour

Project/Get, Project/Gets, People/Gets and Service/GetAll for logic are served by `Api/Composition/Logic` readers, not by os's services, so live logic clients get what they got before
(see docs/decisions-phase5-b1.md).

## Worker hosts: two instead of nine (2026-11-22)

Nine worker deployments become two. The Api is unchanged. Design: `vaultS/projects/blocks-os-net-react/specs/2026-11-22-two-workers-design.md`.

| Host | Genesis service name | Image (row in `.github/images.json`) | Values file (`l0-yml-argo-helm`, per cluster) | Grace | Replaces |
|---|---|---|---|---|---|
| `Worker` | `blocks-os-net-react-worker` | `worker` | `blocks-os-net-react-worker.values.yaml` | 90 s | os, data, localization, logic, scheduler, mailboxsync and monitor workers |
| `Lmt.Worker` | `blocks-os-net-react-lmt-worker` | `lmt-worker` | `blocks-os-net-react-lmt-worker.values.yaml` | 60 s | LMT managed-service and LMT archive-restore workers |

Images go from 10 to 3 (`api`, `worker`, `lmt-worker`). Neither host has an HTTP port, service or ingress.

- **Routing by source queue.** A `Worker` with more than one consuming part (every part, or a `Worker__Modules` list
  naming two or more of os, data, localization, scheduler, monitor and logic) sends each message to the part that binds
  the queue it came from. It reads that queue from Genesis (`MessageContext.Queue`, SeliseBlocks.Genesis.OS 4.6.5,
  blocks-genesis-net PR #213). A worker with one consuming part (`Worker__Modules=monitor` in rollout 3c and rollback;
  mailboxsync consumes nothing) and the LMT worker register their consumers as the old hosts did. Since 4.6.5 Genesis
  picks its own RabbitMQ consumer tags, `<queue>.<32 hex digits>` (for example
  `blocks_os_action_webhook_listener.3f2a...`), shown in the RabbitMQ management UI's consumer list; it uses them to know
  which queue a delivery came from, including queues bound through an exchange.

- **`Worker__Modules`** (setting `Worker:Modules`, environment variable `Worker__Modules`): comma list of
  `os,data,localization,logic,scheduler,mailboxsync,monitor`. Empty or missing runs every part. Only the listed parts
  are registered and only their queues and subscriptions are bound. An unknown name fails startup. The rollout uses it:
  step 3c starts the worker with `Worker__Modules=monitor`, step 4 removes it so every part runs, rollback sets it back
  to `monitor` before stopping (`docs/rollout.md`). If one part ever needs its own resources, see "Concurrency" below.
- **Concurrency (what to tune).**
  - **RabbitMQ:** one channel for the whole process. The prefetch is logic's 8 for every queue (Genesis applies the last
    subscription's prefetch to every consumer, and logic's node queues are last). Every consumed queue is taken in
    parallel, and each part keeps one message at a time across its own queues (one lane per part; logic's 17 node queues
    keep their own one-at-a-time per queue instead): parts run side by side, as the nine hosts did, and a slow job (a
    translate-all, an import) holds up only its own part. A worker with one consuming part runs exactly as its old host
    did.
  - **Service Bus:** logic's settings now apply to every part's entities: queue prefetch 40, topic prefetch 10 and
    `MaxConcurrentCalls` 40 per queue and per topic subscription. That includes the scheduler's registry queue
    `blcoks_logic_scheduler_job_registry_listener`, which the old scheduler worker read with `MaxConcurrentCalls` 1 (one
    registry event at a time, so two quick edits of one schedule landed in order); on Service Bus they can now run at
    once. Messages of one part run concurrently, as in the old hosts on Service Bus (no lanes).
  - **Heavy jobs:** `Worker__HeavyJobs__<Kind>__Max` (setting `Worker:HeavyJobs:<Kind>:Max`, default 2) caps how many jobs
    of one kind run at once in one pod. Kinds: `TranslateAll`, `UilmImport`, `UilmExport`, `GenerateUilmFiles`,
    `EnvironmentDataMigration`, `SchemaImport`, `SchemaExport`. It matters on Service Bus; on RabbitMQ the part's lane
    already runs them one at a time. A value that is not a whole number of 1 or more stops the worker at start with
    `Worker:HeavyJobs:<Kind>:Max is '<value>': it must be a whole number of 1 or more.`
  - **Remedy when a part needs its own resources** (a heavy part starving the others, a part that crashes the pod): run
    the same image again as a second deployment with `Worker__Modules=<part>`, and list the remaining parts in the first
    deployment's `Worker__Modules`.
  - **One process, one failure domain:** a background service that fails, or a queue or topic that cannot be declared,
    now stops the whole worker (every part), not only that part's old worker. No message is lost: it stays in its queue
    until the worker runs again. Watch the pod's restarts.
- **Genesis service names:** the rule that workers keep their old Genesis names is dropped; seven names cannot share one
  process. Logs, traces and health pings now carry `blocks-os-net-react-worker` / `blocks-os-net-react-lmt-worker`. Log
  category per part is unchanged, so logs can still be filtered by part. **Dashboards and alerts that filter on the old
  worker service names must be updated.**
- **Health pings:** the Genesis health ping reads `BlocksServicesHealthConfigurations` by service name, so each new name
  needs a health row (`db-scripts/README.md`). The old workers' rows (`blocks-data-worker`, `blocks-localization-worker`
  and so on) get no more pings once the old workers stop and would raise "No ping" incidents: switch them off
  (`healthChecksOff`) when the old workers stop and back on in a rollback.
- **LMT managed service:** if logs are shipped over the bus (`ServiceBusConnectionString` set), the two new service names
  need their LMT managed-service registration (`BlocksManagedServices`, topic `lmt-<service name>`), as the Api has today.
- **Resources:** start at the sum of today's seven worker requests minus a margin, then tune from dev metrics.
- **Replicas:** every part is safe with several replicas (monitor leader lease in Redis, Hangfire distributed locks plus a
  Redis lock per schedule, a Redis lock per mailbox, idempotent data migration jobs).
- **Service Bus subscriptions:** nothing to create, delete or purge. Every topic subscription is `<topic>_sub_` (empty
  suffix) for every host, before and after this change, so the merged worker consumes the same subscriptions the old os
  and logic workers consumed. See "Azure Service Bus" below.
- **Before merging the PR that changes `.github/images.json`,** devops adds both values files to `aks-blocks-{dev,stg,prod}`
  (the gitops job fails without them). The new deployments start at 0 replicas.
- **Switch, stg and prod:** follow `docs/rollout.md`. The old monitor worker stops in step 3c (its health row,
  `blocks-monitor-worker`, is switched off then) and the new worker already runs with `Worker__Modules=monitor`; step 4
  stops the remaining old workers (scheduler first), switches off their health rows, removes `Worker__Modules`
  (restart) and starts the LMT worker.
- **Switch, dev only (all nine are stopped together):** stop all nine old deployments, the scheduler first, and check no
  pod is left (two schedulers or two monitor checkers must never run together); switch off the old health rows in the
  same step; start the worker and the LMT worker (messages published in between wait in their queues); check each part's
  health ping and one message per queue family (workflow, webhook, schedule fire, localization translate, mail,
  monitor check, LMT restore). Then remove the nine old values files. On Service Bus nothing is removed: the old and new
  workers share the topic subscriptions (`<topic>_sub_`).

The sections below describe what each part does. Their queue names, time zones, storage and shutdown facts hold for the
merged worker; the old per-worker images, values files and Genesis names are gone.

## Logic part of the worker (Task 21)

- Runs in `blocks-os-net-react-worker` (`Worker__Modules` includes `logic`; deploy facts above). No HTTP host.
- The image carries `tzdata` (and `icu-libs`): workflow schedule triggers and date steps resolve IANA time zones. The build
  fails if `/usr/share/zoneinfo` is missing.
- It consumes the old logic worker's 27 queues and the topic `blocks_migration_topic1` (RabbitMQ: 28 subscriptions; the 17
  `blocks_logic_workflow_node_execute_listener[_00.._15]` queues stay last). The schedule registry queue
  `blcoks_logic_scheduler_job_registry_listener` is the scheduler part's. While the old `blocks-logic-worker` still runs, the two
  are competing consumers of the same queues; both must use the same Mongo and Redis, because an action event is started
  once per workflow and function by a Redis lock and a stored record keyed on the event id (`logic:action-start:*`,
  the Functions event start lock). Several replicas are safe for the same reason.
- It needs the shared Redis (Functions streams and locks, the action start locks) and reads only `blocks-secret-os-net-react`;
  logic keys that differ from other areas go under `Areas:Logic:*`.
- **Known behaviour, unchanged: `WorkflowImportConsumer` is not redelivery-safe**, as in the old logic worker. Each delivery
  of a `WorkflowImportEvent` imports the file again and creates its workflows with new ids, so a message the broker
  redelivers (consumer crash or timeout after the import wrote, or the old and new worker both seeing it during overlap)
  leaves duplicate workflows in the tenant. Nothing changed here, so clients see what they saw before. Follow-up: a Redis
  done-key per event (`docs/follow-ups.md`).

## Scheduler part of the worker (Task 22)

Runs in `blocks-os-net-react-worker` (`Worker__Modules` includes `scheduler`); its values files are at 0 replicas in all
three clusters until switch-over. The old Genesis name was `blocks-logic-scheduler-worker`.

- **Storage:** Hangfire on Mongo (`Hangfire.Mongo` 1.16.1), database `blocks_logic_scheduler` on the cluster of the
  secret's `DatabaseConnectionString` (the root cluster). It is created on first start; nothing to seed.
  **How it is created (checked):** MongoDB creates a database on its first write. At startup `SchedulerHangfireStorage.Create`
  builds the `MongoStorage`, whose migration (strategy Migrate, under Hangfire.Mongo's own lock, so several replicas may
  start together) creates the `hangfire.*` collections and their indexes; the occurrence claims add `scheduler.occurrences`
  with its TTL index. So the user of the secret's `DatabaseConnectionString` needs `readWrite` on `blocks_logic_scheduler`
  (insert, update, remove, find, createCollection, createIndex, and changeStream for the Watch strategy; the built-in
  `readWrite` role has them all). A user with `readWriteAnyDatabase` (as one that creates tenant databases usually has)
  needs nothing more. If the grant is missing, the worker's start fails with an `Unauthorized` (code 13) Mongo error in
  its log and the pod restarts (CrashLoopBackOff); no schedule fires. **Before rollout step 4, check it** as that user:
  `db.getSiblingDB("admin").runCommand({ connectionStatus: 1, showPrivileges: true })` lists a privilege on
  `blocks_logic_scheduler` (or on every database, `db: ""`) with those actions; otherwise grant
  `db.getSiblingDB("admin").grantRolesToUser("<user>", [{ role: "readWrite", db: "blocks_logic_scheduler" }])`. Or start
  the worker at one replica in stg and watch it start. All its
  collections are `hangfire.*`. The old scheduler kept its jobs in memory and wrote nothing to Mongo, so this database
  is new and the old services never read or write it. One more collection, `scheduler.occurrences`, holds a claim
  per fired occurrence (TTL index, 6 h) so a job Hangfire requeues never sends twice.
- **Shutdown:** Hangfire waits up to 45 s for a running fire (webhook calls time out at 30 s) and the host up to
  60 s. The worker's values files set the pod's `terminationGracePeriodSeconds` to 90 (the LMT worker 60); keep it in the
  values files.
- **Queued jobs:** change streams (`Watch`) when the cluster is a replica set or mongos, polling every 2 s otherwise.
- **Redis:** every schedule apply takes the lock `blocks:lock:scheduler:schedule:{tenantId}:{scheduleId}` through
  Genesis' cache connection. If Redis is down the apply does nothing and the message is retried by the queue; the
  startup reseed retries (2 s up to 60 s between attempts) and never stops the pod.
- **Replicas:** safe at more than one replica. At switch-over (design §10.2 step 4) stop the old
  `blocks-logic-scheduler-worker` **before** scaling this one up: the old one fires from its own in-memory copy, so
  running both would fire every schedule twice. Rollback: scale this one to 0 first, then start the old one.
- **Misfires:** an occurrence missed while no replica ran is skipped, not fired late (`MisfireHandlingMode.Ignorable`),
  and a run that starts more than `Scheduler:MaxStartDelay` (default 5 min) after its occurrence is skipped too.
  `Scheduler:WorkerCount` (default 10) is the number of Hangfire workers per replica.
- **Alert to set up (late skip):** a skipped late run is logged as a Warning, EventId 2201
  `SchedulerOccurrenceSkippedLate`, with the stable message `Scheduler occurrence skipped, started late: ...`
  (fields `RecurringJobId`, `Occurrence`, `DelaySeconds`). That occurrence never fired. Alert when it appears at all
  (page on more than a few in 10 min): it means the workers are saturated or the replicas were down. Raise
  `Scheduler:WorkerCount` or replicas, or `Scheduler:MaxStartDelay`, before the burst grows.
- **Time zones:** the image must have `tzdata` (it does: `apk add icu-libs tzdata`). If `Asia/Dhaka` does not resolve
  at startup, the worker logs an Error and refuses to reseed, add or remove any job, so a bad image cannot wipe the
  non-UTC schedules. The Api image has `tzdata` too (schedule zones are validated there).
- **Reconcile:** one replica (Redis lease `scheduler:reconcile`, key `blocks:lock:leader:scheduler:reconcile`) reapplies every schedule every 5 min
  (`Scheduler:Reconcile:Interval`), because Genesis acks a registry message even when its consumer failed. A consumer
  retries for about 1 min first.
- **Tenants:** a disabled or removed tenant's jobs are removed and never fire.

## MailBoxSync part of the worker (Task 23)

Runs in `blocks-os-net-react-worker` (`Worker__Modules` includes `mailboxsync`). The old Genesis name was
`blocks-logic-mailboxsync`. Secret document `blocks-secret-os-net-react` (area `logic`).

No HTTP port, no service, no ingress. The old `SesEvents/Receive` endpoint moves to the Api's logic area
(`/logic/SesEvents/Receive`, outside `/api`, not `/api/logic/...`, with the SES alias of design §10.2 step 2), not to
this worker. Replicas: 0 until switch-over, any number afterwards.

- **Precondition for stopping the old service.** The old MailBoxSyncService also hosts the SES webhook. Do not stop it
  until the Api's `/logic/SesEvents/Receive` endpoint and its old-host alias are live and one SES event has been
  confirmed to arrive there.
- **Scale-out.** Each mailbox is synced under a Redis lock `blocks:lock:mailboxsync:{tenantId}:{configId}`. The ttl
  is 5 min and the lock is extended every minute. While Redis is down, every mailbox is skipped (nothing syncs
  unlocked) and the next 30 s tick retries. A pass whose lock cannot be extended stops before its next message.
- **Same behaviour as today for clients.**
  - A mail already stored for the tenant (same `MessageId`) is not stored again, whichever mailbox it arrives in.
    This is the old service's check, unchanged.
  - A mail delivered to two mailboxes of one tenant is stored once and fires one email trigger, as before.
  - Mail the old service stored before switch-over is not stored or triggered again.
  - The plan's per-mailbox dedup was dropped for this parity (controller ruling, 2026-11-17).
- **Index, created by the worker.** The first time it syncs a tenant that has inbound mailboxes, the worker creates
  the partial unique index `MessageId_1_inbound_unique` (`{MessageId: 1}`, `partialFilterExpression {IsInbound: true}`)
  in that tenant's `MailBoxEntitys`.
  - It is additive only: no row is changed or deleted.
  - If a tenant already has one mail stored twice as inbound, MongoDB refuses the build. The worker logs one Warning
    (`... index ... is not created there ...`) and syncs that tenant without the index.
  - An identical index under another name is left alone, with one Warning.
  - SES outgoing status rows (`IsInbound: false`) are outside the index.
  - Any other refusal of the build (a permission error, code 13, say) is treated the same way: one Warning, synced
    without the index.
  - A skipped tenant (any of the above) is remembered only for the life of the process: it is rescanned at every
    process start, with one new Warning per tenant per process. It is not retried within a process.
  - Nothing to seed. An operator can list the affected tenants from those Warnings.
  - **The first pass builds each tenant's index inline**, so a large tenant delays its first sync until the build
    ends. To avoid that, pre-create the index before switch-over, per tenant database (same name and options as the
    worker, so it is left alone):

    ```js
    db.MailBoxEntitys.createIndex(
      { MessageId: 1 },
      { name: "MessageId_1_inbound_unique", unique: true, partialFilterExpression: { IsInbound: true } })
    ```
- **Switch-over order (step 4): stop the old MailBoxSyncService first, then start this worker.** If both run for a
  while:
  - Both check the whole tenant before inserting, so normally neither adds a copy.
  - In a true race, the second insert fails on the index with a duplicate-key error. The new worker ignores it. The
    old service logs it as an Error and moves on at its next poll.
  - Where the index exists, no mail is stored twice and no trigger fires twice. The cost is Error noise in the old
    service's logs.
  - Tenants without the index (skipped because of existing duplicates, or because of an index-option conflict, or
    another refusal) keep the old race risk: a true race there can store a mail twice.
  - Keep the overlap at zero. If overlap happens, list the Warning tenants (those without the index) and check them
    for duplicates.

## Logic console (Task 24)

The logic pages live in the one console now, at the old logic console's paths under the environment route:
`/app/:itemId/workflow`, `/schedule`, `/functions`, `/proxy` (a side-nav group "Logic"; the old `/open-in-os/actions` URL redirects to os's Actions page). No path
collides with os, data, localization or monitor (a test pins it), so no area segment is added.

### Calls the console makes

| Call | Goes to |
|---|---|
| workflow, schedule, functions, proxy, actions, mail, language, secret lists | `/api/logic/<old path after /api>` (area client `api.logic`) |
| notification configurations of the workflow node | `/api/os/Notification/Gets` |
| schema list of the data nodes | `/api/data/schemas` |
| organizations, roles, permissions, client credentials | `BLOCKS_IAM_BASE_URL` + the old `/api/...` path (unchanged) |
| agents list | `BLOCKS_AGENTS_BASE_URL` + `/api/agents/queries` (unchanged) |

The logic area is served at `/api/logic/...` once the Api has it (Phase 5); until then these calls answer 404 on the merged
host. `BLOCKS_IAM_BASE_URL` and `BLOCKS_AGENTS_BASE_URL` must be set in `runtime-config.js` (they were the old logic console's
keys too). The notification hub (`/api/NotificationHub`) is genesis-os' and unchanged here; the Api routes it to logic.

The webhook trigger node shows `<console origin>/api/logic/Workflow/webhook/...` (the old console showed `<origin>/api/...`).
The public gateway paths a tenant's client calls (`/logic/v4/proxy/gateway/...`, `/logic/v4/fn/...`) are unchanged.

### Monaco

Monaco is bundled (one setup for data and logic: `client/app/lib/monaco-bundled.ts`) and loaded with the pages that have a code
editor. The old console served Monaco's AMD build from `/monaco/vs`; that path is gone, and so is the `monaco-editor` 0.55.1 pin
(the console has one version, 0.52). Its workers (`editor`, `json`, `ts`) are same-origin files under `/assets`; no CDN and no
`blob:` worker is used, so the Content-Security-Policy needs nothing new. `@xyflow/react` (the workflow canvas) and Monaco load
only when a logic page that uses them opens.

### Functions

The old function runner (`sandbox/`, its own VM) was removed on 2026-12-02: every tenant runs on the Tenant Function App
(`docs/function-app.md`). The runner VM and its deploy workflow are no longer used by this repo.

## Function App

OS BE never calls the blocks-functions service: the console calls its user API directly at
`<Blocks host>/api/fn/manage/...` (tenant = `x-blocks-key`; ingress: `PathPrefix /api/fn/manage`, no rewrite, ahead of the tenant `/api/fn` route; see the service's
`service-api.yaml`). `FrontendRuntime:BLOCKS_FUNCTIONS_BASE_URL` is that host (no path; empty = the console's own
origin) and is added to the console's `connect-src`. Setup order and the full key table: `deploy/DEVOPS.md` in the
blocks-functions repo (step 10, section `Functions:App`).

- Removed (2026-12-06): `Functions:App:Service:BaseUrl`, `:Issuer`, `:Audience` and the secret `:SigningKeyPem`
  (delete it from the vault), and the Redis key `fnsys:os-jwks`.
- Removed (2026-12-06): `Functions:App:Mongo:DatabaseFormat` — the pods' DB login is on the tenant's own database
  (`Tenants.DBName`); there is no separate `fn_<tenant>` database.
- Removed (2026-12-06): `Functions:App:Mongo:Url`, `Functions:App:Blocks:BaseUrl` and `Functions:App:RunGrants:*` (OS no
  longer issues pod logins, writes no tenant snapshot and holds no run grants), the Blocks Redis keys `fnsys:*` (OS
  writes none; delete leftovers), the tenant secrets `fn-app-redis-password` / `fn-app-mongo-password`, and the bus
  queue `blocks_logic_function_service_events` (OS consumes nothing from the Function BE; the queue can be deleted
  once the Function BE stops sending).
- The workflow "function" step calls `{FrontendRuntime:BLOCKS_PUBLIC_API_BASE_URL}/fn/v4/<id or route>` (the setting
  the Data step uses), so it works from every cluster. The public API host of each environment must route `/fn/v4/*` to
  the Function App Gateway's `/api/fn/*`. Unset = the step fails with "not set up". **Removed (2026-12-22):
  `Gateway:BaseUrl`** (the in-cluster `fn-gateway-envoy` address only resolved on the cluster that runs the functions).
- From the vault or environment (never in git): `Npm:RegistryUrl`.
- **Removed (2026-12-12): `Functions:App:Redis:WriterConnectionString`** and its Redis writer login. OS writes nothing
  to the functions Redis any more: Blocks Actions for functions, the settings change signal and the Playground runs are
  the Function BE's. Delete the value from the vault/environment of the Api and the worker and drop the Redis ACL user
  it named; the ACL change asked on 2026-12-11 (`+ping +echo +xadd +xlen +set +del` on `fn:{*}:...`) is **no longer
  needed**.
- **Function action queue (2026-12-12):** the Function BE consumes `blocks_logic_action_function_listener` (same
  `MessageConnectionString`, Azure Service Bus or RabbitMQ; Helm `actionConsumer`, env `FN_ACTION_CONSUMER`, default
  on). The OS worker only declares it. On Azure Service Bus the Function BE's login needs Listen on that queue (it
  already has Send for the action queues); RabbitMQ needs read/configure on that queue for its user.
  **Cut-over:** both may read the same queue for a short time (competing consumers: each message goes to one of them,
  and both write the same idempotency marker), so the order of the two deploys does not matter; deploy the Function BE
  first. While neither reads it, messages wait in the queue (nothing is lost).
- OS BE and the Function BE share nothing at run time: no HTTP between them, no Redis keys; the only bus link is the
  Genesis function action queue, which the Function BE reads. The Function BE reads the OS
  data (`FunctionAppTenants` and the workspace collections, all in the tenant DB) read-only from Mongo (`docs/function-app.md`
  "What the Function BE reads").
- A missing value does not stop startup. The feature that needs it answers 503 (or a clear error) when used.
- Restart the Api and the worker after a change.

## Helm values files (in `l0-yml-argo-helm`)

The values files live only in `SELISEdigitalplatforms/l0-yml-argo-helm`, one per image and cluster:
`aks-blocks-{dev,stg,prod}/blocks-os-net-react-<type>.values.yaml`, `<type>` being `api`, `worker` or `lmt-worker`
(`.github/images.json`). The CI gitops job (`update-gitops-central.yml`) fails if the file is missing, and sets only
`image.repository` and `image.tag`. Container name is `<env>-blocks-os-net-react-<type>`. Adding an image: one line
in `.github/images.json` and its values file in the three clusters of `l0-yml-argo-helm`.

### Environment, secrets and shutdown (set in every file)

| Key | Where | Value | Why |
|---|---|---|---|
| `env: ASPNETCORE_ENVIRONMENT`, `env: DOTNET_ENVIRONMENT` | every file | `dev`, `stg`, `prod` (the cluster's) | the host loads `appsettings.<env>.json`. The images default to `Production`, and there is no `appsettings.Production.json`: without it the Api starts on `appsettings.json` alone (no `FrontendRuntime`, IAM domains, root tenant, per-area URLs). The Api and Genesis read `ASPNETCORE_ENVIRONMENT`, the workers' generic host `DOTNET_ENVIRONMENT`, so both are set |
| `terminationGracePeriodSeconds` | `blocks-os-net-react-worker` | 90 | the scheduler part: Hangfire waits up to 45 s for a running fire and the host up to 60 s |
| `terminationGracePeriodSeconds` | `blocks-os-net-react-lmt-worker` | 60 | the generic host's 30 s shutdown timeout for in-flight work; Kubernetes' default 30 s would kill the pod at the same moment |
| `env: Worker__Modules` | `blocks-os-net-react-worker` | unset (all parts); `monitor` only during rollout step 3c | which parts run (see "Worker hosts: two instead of nine") |
| `terminationGracePeriodSeconds` | Api | not set: Kubernetes' default 30 s | the Api's host shutdown timeout is the default 30 s, so Kestrel stops waiting for in-flight requests after 30 s whatever the grace period; a longer grace buys nothing unless that timeout is raised too. Ordinary requests end well within it (uploads are capped at 101 MiB, webhooks at 51 MiB). The only longer requests are streams: `GET /api/data/objects/download-zip` (a zip built on the fly) and logic's SSE `Functions/StreamRun`, which may run for minutes, longer than any reasonable grace; a client that loses one retries, as with the old data and logic Apis, whose values files are not in this repository (devops: if the old `blocks-os`, `blocks-data` or `blocks-logic` values set a grace period, keep the largest here and raise `HostOptions.ShutdownTimeout` to match) |
| `BLOCKS_VAULT_TYPE` | Api and both workers | as on the old services today | which vault Genesis reads (`docs/rollout.md` preconditions) |
| `UserRateLimitPerSecond` | Api | the sum of the five old services' values | one shared per-user budget (`docs/rollout.md` preconditions); signed-in data gateway calls count against it too ("Data gateway rate limit") |

`env` is written as a list of `name`/`value` pairs; if the chart uses another key form, convert it and keep the
values. Keep the other `env` entries the old `blocks-os` values files carry (vault, rate limit).

## Switch-over: what devops applies

Everything an ingress, gateway or DNS needs at switch-over (design §7.2, §10.2). The order of steps is in
`docs/rollout.md`; every step there marked "devops" is described here. Do this per environment (dev, stg, prod).
Today's ingress definitions came from devops and are not in the repo, so devops writes the real alias tables **from
today's ingress files of each environment**, following the rules and the reference tables below (the route tables:
"Old hosts: per-host alias table" above and "Reference tables" below). A path with no owner in the endpoint snapshot
(`server/tests/Api.Tests/Parity/snapshot`) is not aliased: stop and ask. Attach the tables of each environment to the
change.

### Alias table per old host

Aliases are applied **per path**, not as one blanket rule. **A host's table takes precedence over the general advice
"forward `/api/*` unchanged"** that applies to the os host: on an old data, logic, localization or monitor host, only the
paths in its table are sent to blocks-os-net-react, each to the target in the table. Each rule: requests whose path starts with `pathPrefix` go to
blocks-os-net-react (`blocks-os-net-react-api`) at `target` (the prefix is replaced), the `Host` header **kept**
(Genesis finds the tenant by host, and os's cookie middleware uses the host name), WebSocket upgrade allowed where
`webSocket: true`. `permanent: true` rules stay after the old services are shut down. **The alias ingress keeps at least the old host's
annotations** (body size, read and send timeouts, buffering, WebSocket): copy them from that host's old ingress. When
the old ingress used `rewrite-target` or `use-regex`, check its paths by hand (the tables are literal path prefixes).

The hosts: data, logic, localization, monitor, and the mailbox host (logic's MailBoxSyncService; its ingress `/` rule
expands to the MailBoxSyncService routes in the snapshot and generation fails if no SES rule results). The os host needs no
alias table: see "Legacy os-host paths" above. The reference tables below hold the paths the design already knows;
check them against the real ingress files of each environment and use the result for the change.

Rules for writing a table:

- `/api/<x>` on an old host goes to `/api/<area>/<x>` where the area is the service the ingress rule's backend names
  (`blocks-os` is os, `blocks-logic` logic, ...); the snapshot must agree, else stop and ask. With no recognisable
  backend: the host's own service first, then os, then the one other service that has it. Example: `/api/Log/GetLogs` on the data host goes to
  `/api/os/Log/GetLogs`, `/api/gateway` on the data host to `/api/data/gateway`.
- SignalR outside `/api` (`/NotificationHub` on the data host) goes to `/api/logic/notificationHub` with WebSocket.
- `/ping`, `/health/live`, `/health/ready`, `/swagger*` keep their path (the Api serves them for the whole service).
- Mailbox host `/SesEvents/Receive` goes to `/logic/SesEvents/Receive` (permanent, **applied first**, rollout step 2).
- Monitor `/health/databases` goes to `/api/monitor/health/databases`.
- The path `/` on a console host is the console, not an alias.
- The logic console host also gets `/api/NotificationHub` (capital N, what `@seliseblocks/genesis-os` connects to) and
  `/api/notificationHub`, both with WebSocket, since nginx matches paths case-sensitively.

### Permanent aliases

Outside systems store these paths and cannot be migrated, so their aliases are never removed, even after the old
services and consoles are gone:

| Path (old host) | Why |
|---|---|
| `/api/Workflow/Webhook*` (logic host) | webhook URLs saved in other systems are built from the logic console's own host |
| `/api/objects/download-zip*` (data host) | download links of the zip ticket |
| `/api/Key/GetUilmFile`, `/api/Key/GetCloudUilmFile`, `/api/Key/GetUilmManifest` (localization host) | UILM files fetched by client apps |
| `/api/Language/Gets`, `/api/Module/Gets` (localization host) | called by client apps on the localization host |
| `/api/Health/Ping/{id}` (monitor host) | outbound monitors saved in other systems |
| `/ping` (every old host) | seeded outbound monitors (`MonitorConfigurations`) call `https://{data,logic,localization,monitor,os}.<domain>/ping` |
| `/SesEvents/Receive` (mailbox host) | AWS SNS subscription |

**All of these stay permanent**: never remove them. Function and proxy URLs go through the gateway (`/logic/v4/fn`,
`/logic/v4/proxy`), whose mapping only retargets.

### os host ingress settings

The os host now serves what five hosts served, so its ingress needs the **largest** value of each setting of the five old
hosts (from today's ingress definitions), and at least the floors below, whatever the old files say:

| Setting (nginx) | At least | Why |
|---|---|---|
| `proxy-body-size` | **105,906,176 bytes** (101 MiB) | data uploads. The Api enforces its own smaller limits per route (REST 10 MiB, the rest of `/api/data` 15 MiB, os 15 MB, logic webhook 51 MiB), so the ingress limit is the largest |
| `proxy-read-timeout`, `proxy-send-timeout` | the largest of the five old hosts, and at least **3600 s** | the data zip stream and uploads; logic's SSE `Functions/StreamRun` |
| `proxy-request-buffering` | `off` | data uploads (101 MiB) and the logic webhook (51 MiB) are streamed to the Api, not spooled by nginx. |
| `proxy-buffering` | `off` | `GET /api/data/objects/download-zip` streams; SSE and long polling |
| WebSocket / SSE | upgrade allowed (`Upgrade` and `Connection` headers kept) | `@seliseblocks/genesis-os` connects to `${BLOCKS_LOGIC_BASE_URL}/api/NotificationHub` and needs a WebSocket upgrade |
| `Host` header | kept, not rewritten | tenant by host |

Also on the os host: all of `/api/*` to the Api, including `/api/NotificationHub` with WebSocket (no path rules to
other services: the Api's legacy rewrite routes `/api/<path>` to the area that serves it), everything else to the same
service (console). Check today's os-host ingress for rules outside `/api` that point at another service (for example
`/NotificationHub` to logic) and decide each by hand. No ingress `add_header` for `Content-Security-Policy`, `Cache-Control` or `ETag` on `/api/*`: a function or
proxy response's own headers must reach the caller unchanged.

### Gateway retarget

Order matters (see `docs/rollout.md` step 3). The os host still points at the old os service until its ingress moves,
and the old os service has no `/api/<area>/` routes, so:

1. **First**, on the os host add prefix rules `/api/os/`, `/api/data/`, `/api/logic/`, `/api/localization/` and
   `/api/monitor/` pointing at `blocks-os-net-react-api` (everything else on the os host stays on the old os service).
   Call one route per area on the os host and confirm each is answered by the new Api.
2. **Only then** retarget the gateway: `api.domain.com/<area>/v4/*` to the os host's `/api/<area>/*`, for `<area>` in
   `os`, `data`, `logic`, `localization`, **except** `<area>/v4/Health/Ping*`, which keeps going to the old host until
   step 3; add the old data, logic and localization hosts' alias tables, with their `step: 3c` rules (`/api/Health/Ping`)
   pointing at the host's old backend for now.
3. **Monitor and every heartbeat ping path in one step** (`docs/rollout.md` 3c, with its table of ping path forms):
   retarget `monitor/v4/*` and the four `<area>/v4/Health/Ping*` exceptions, apply the monitor host's alias table and
   the other hosts' `step: 3c` rules, add `/api/Health/Ping` on the os host to the Api, redirect the monitor console
   host; then the old monitor Api **and** worker to 0 and the new worker started with `Worker__Modules=monitor` (or the checkers-first order),
   so the heartbeat checker always runs where the pings land. Rollback step 2 moves all of them back.

**Does the gateway reach each old service through its host's ingress, or its k8s service directly? Either works.**
Devops, please still record which one it is, per environment. When the gateway goes through the old host's ingress,
that ingress sent some `/api/<x>` paths to another service: the os host `/api/Key/*` to localization, and the old data
console called os paths on its own host (`/api/Log/*`, `/api/Notification/*`, `/api/Storage/Gets`, `/api/captcha/*`,
`/api/ApiEndpointConfig/*`). After the retarget these become `/api/<area>/<x>` (`/api/os/Key/Gets`,
`/api/data/Log/GetLogs`). The Api's fallback mirrors the old hosts' default rule, the one the alias tables apply to a
path with no named backend (`LegacyOsRouteResolver`, gateway paths), the same for every host and every environment:

- a path the area itself serves, for any method, is never moved: area routes always win;
- otherwise `/api/<x>` goes to os when os serves it for the method, else to the one other area that does (logic yields
  to one other area, as for an old os-host path); an `<x>` that names an area resolves like the old os-host path;
- nothing changes when no area, or more than one, serves it (404 as before).

So nothing in this repository has to list the old ingress rules, and there is nothing to add for devops. When the
gateway reached the k8s service directly, such paths answered 404 before and now answer from their owning area, under
that area's own authentication and tenant checks. `server/tests/Api.Tests/Routing/GatewayCrossServiceCoverageTests` runs
every snapshot route through every other area's gateway path and checks that no route an area serves is changed.
Routes reached that way are part of the compatibility testing in dev and stg.

Public URLs and request and response bodies are unchanged for clients. Prod: only after compatibility was checked by
testing in dev and stg (design §11.1, `docs/compatibility.md`). The os host per environment: dev `dev-os.blocksdevelopers.com`, stg `stg-os.blocksdevelopers.com`,
prod `os.seliseblocks.com` (confirm with the ingress files).

### Order (summary; the full runbook with rollback is `docs/rollout.md`)

1. SES alias on the mailbox host, then confirm an SES event reaches the new Api.
2. Prefix rules `/api/<area>/` on the os host and one request per area; then the gateway retarget and the alias tables
   for os, data, logic and localization; then monitor in one step: its gateway route, alias table and console redirect,
   the old monitor Api and worker scaled to 0, the new worker started with `Worker__Modules=monitor` (back to back).
3. Os host ingress to blocks-os-net-react with the settings above (the old os Api pod stops).
4. Old data, logic, localization Api pods keep running behind their aliases until the team decides.
5. Later, when the team decides: old console hosts redirect `/app/*` to `<os host>/app/go/<area>/*`.

### Data setup scripts (run by someone with database access, not devops)

The scripts are internal and not in this repository: get them from the
maintainers and put them in `db-scripts/` at the repository root (git-ignored).

`db-scripts/seed-root.js` (the root database, including the merged secret document) and
`db-scripts/seed-tenant-permissions.js` (permission rows per tenant), with seed files prepared per environment and kept
out of git (`db-scripts/README.md`): mongosh scripts run as `mongosh --nodb --file` with the connection string in the
environment (`ROOT_MONGO_URI`, `ROOT_DB`), never in a command line. Idempotent, dry run by default (`APPLY=true` plus
`EXPECTED_DB` and `EXPECTED_HOST` to write). Their use and order are in `docs/rollout.md`. Switch-over waits until a dry
run of both changes nothing, done again just before the gateway step.

### Reference tables (the paths the design knows, not from real ingress files)

These show the shape and the rules at work. Real tables come from today's ingress files, per environment. `ws` = WebSocket
upgrade, `perm` = permanent. Each rule also has a `step`: every monitor row and every `/api/Health/Ping` row is
`3c` (they move with the heartbeat checker, `docs/rollout.md` 3c), the rest `3b`. Under a blanket `/api` rule add
`/api/Health/Ping` as its own `3c` rule: on the data host to `/api/data/Health/Ping`, on the localization host to
`/api/localization/Health/Ping`, on the logic host to `/api/logic/Health/Ping` (not listed below).

| Old host | Path prefix | Target | ws | perm |
|---|---|---|---|---|
| data | `/api` | `/api/data` | | |
| data | `/api/Log` | `/api/os/Log` | | |
| data | `/api/Notification/Save` | `/api/os/Notification/Save` | | |
| data | `/api/gateway` | `/api/data/gateway` | | |
| data | `/NotificationHub` | `/api/logic/notificationHub` | yes | |
| data | `/api/objects/download-zip` | `/api/data/objects/download-zip` | | yes |
| data | `/ping` | `/ping` | | yes |
| logic | `/api` | `/api/logic` | | |
| logic | `/api/notificationHub` | `/api/logic/notificationHub` | yes | |
| logic | `/api/NotificationHub` (added: nginx matches case-sensitively) | `/api/logic/NotificationHub` | yes | |
| logic | `/api/Workflow/Webhook` | `/api/logic/Workflow/Webhook` | | yes |
| logic | `/ping` | `/ping` | | yes |
| logic | `/csp-report` | `/csp-report` | | |
| mailbox (logic) | `/SesEvents/Receive` | `/logic/SesEvents/Receive` | | yes |
| mailbox (logic) | `/ping` | `/ping` | | yes |
| localization | `/api` | `/api/localization` | | |
| localization | `/api/Key/GetUilmFile`, `/api/Key/GetCloudUilmFile`, `/api/Key/GetUilmManifest` | same under `/api/localization` | | yes |
| localization | `/api/Language/Gets`, `/api/Module/Gets` | same under `/api/localization` | | yes |
| localization | `/ping` | `/ping` | | yes |
| monitor | `/api` | `/api/monitor` | | |
| monitor | `/health/databases` | `/api/monitor/health/databases` | | |
| monitor | `/api/Health/Ping` | `/api/monitor/Health/Ping` | | yes |
| monitor | `/ping` | `/ping` | | yes |

**logic's `/csp-report`** (a non-`/api` snapshot path) maps to `/csp-report`: the merged Api serves `POST /csp-report` at
the root (Task 20, `server/src/Hosts/Api/Composition/Logic/CspReportEndpoint.cs`), as the old logic host did. The alias
is the `/csp-report` row above.

## Azure Service Bus: topic subscriptions

On Azure Service Bus, Genesis creates a subscription `<topic>_sub_<ServiceName>` for every topic a host declares, where
`ServiceName` is `MessageConfiguration.ServiceName`. Genesis never sets it and no host in this repo sets it (old or new),
so the suffix is empty: every host that declares a topic uses the one subscription `<topic>_sub_`, before and after the
two-worker change. The topics here are `blocks_migration_topic` (os) and `blocks_migration_topic1` (logic).

- The Api declares both topics, as each old Api did, and starts no processor for them. The merged worker consumes
  `blocks_migration_topic_sub_` (os part) and `blocks_migration_topic1_sub_` (logic part): the same subscriptions the old
  Apis declared and the old os and logic workers consumed. So no subscription is left unconsumed, and do not delete
  these two: they are consumed.
- The switch to two workers creates, deletes and purges nothing on Service Bus. While an old and the new worker both run,
  they are competing consumers of one subscription (each message goes to one of them), as with queues. In a rollback the
  old os worker reads the same subscription again; what the new worker handled is gone from it, so nothing is replayed.
- Another Genesis service outside this repo that declares one of these topics also uses `<topic>_sub_` and competes for
  its messages. This is pre-existing (`docs/follow-ups.md`).

RabbitMQ is not affected: queues are shared by name, and the Api declares queues and binds no consumer.

## Data import into a schema (story #362)

`POST /api/data/schema-exchange/import-data` queues a `DataImportEvent` on `blocks_uds_import_export_listener`; the worker's
data part (`DataImportEventConsumer`, gated kind `DataImport`) imports the JSON file all or nothing and answers with a
`data-import` notification to the caller. Phase 1 (#385) is server only; the console (#386) calls it.

- **(a) Apply the notification config row before the console change is promoted.** Add `notification-config:data-import`
  to the root tenant's `KeyValueStores` on dev, stg and prod (the row is in
  `server/tests/Identifier.DomainService.Tests/TestData/notification-configs.builtin.json`, after `schema-import`:
  `Scope` 1 Console, `NotifyMethod` `data-import`, live, not push). Without it the console never hears the result.
- **(b) Optional setting:** `Worker__HeavyJobs__DataImport__Max` (default 2 imports at once per worker pod; more wait in
  the gate). A value below 1 or not a whole number stops the worker at startup naming the setting.
- **(c) Transactions are required.** The import writes in one MongoDB transaction, so the project's data source must be a
  replica set. A standalone data source answers 501 `ATOMIC_NOT_SUPPORTED` and nothing is queued.
- **Export files can be imported.** Besides a plain JSON array, the import reads the file the schema data export writes
  (`format` `blocks.data.schema-data-export`, `formatVersion` 1), for the same schema name only. Records whose ItemId is
  already stored, soft-deleted ones included, are skipped and never changed (`SkippedCount` in the notification).
  The limit of 1000 records and 10 MB applies. Deploy the worker before (or with) the console: an older worker answers `INVALID_FILE`.
- **System fields can be imported,** from either kind of file: `CreatedDate`, `CreatedBy`, `LastUpdatedDate`,
  `LastUpdatedBy` and the `Create`, `Read`, `Update`, `Delete` access lists are stored as the file gives them; those it
  leaves out are stamped as on any insert. `IsDeleted` and `DeletedDate` are still refused, and so are all of these on
  REST and GraphQL inserts. User ids are not checked to exist. The request log still names who ran the import.
- **Missing values never block an import.** A field left out, null or empty is accepted even when the schema requires it
  or a validation rule would refuse it; the record is stored without it (or with its default). Values that are given are
  still checked. A unique field is the exception MongoDB makes:
  its unique index allows only one stored record without a value, so a second one is still refused.
- **(d) Files are kept.** Imported files stay in the project's Storage (Data Gateway folder, Private) until someone deletes
  them by hand; they count against Storage.
- The worker now hosts the gateway engine, its transactions and the after-write queue (a hosted service) for the data
  part, and reads the published-schema stores as the Api does. No new collection, index, secret or queue.

Known limitations:

- **(e) Console only.** Only the console's impersonated project session may call the endpoint. Scripts, the CLI, a project
  user's own token and client-credentials tokens get 403 `IMPORT_NOT_ALLOWED`. The job writes as root (row and column rules
  are not applied, schema validation is).
- **(f) No per-schema lock.** Concurrent imports into one schema are settled by the ItemId and unique checks plus the
  unique indexes inside the transaction; the loser fails with duplicate errors and writes nothing.
- Redelivery runs the import again (see "Long jobs on redelivery").

## Long jobs on redelivery (design §9.2, checked)

The broker redelivers a message only when its consumer crashed or the pod was killed before the ack (Genesis renews the
lock while a consumer runs), as with the old workers. Each long job was checked for what a second delivery does. None
repeats paid work, so no job lock was added; the notification or webhook at the end of a job can be sent twice, as before.

| Job (consumer) | A second delivery | Outcome |
|---|---|---|
| localization translate-all (`TranslateAllEventConsumer`, paid AI) | `ChangeAll` translates only the values still missing; values the first run saved are not sent to the AI again. The completion notification, webhook and `localization.translation.completed` action are sent again | no repeated paid calls; duplicate completion signals, as before |
| localization UILM import/export (`UilmImportEventConsumer`, `UilmExportEventConsumer`) | the import writes keys under the per-tenant unique indexes it ensures first, so it updates rather than duplicates; the export writes the same file again | no duplicates; completion sent again |
| data schema import (`SchemaImportEventConsumer`) | The review (`POST .../schema-exchange/import/preview`) is read-only: it writes nothing, no change log and no audit row. The apply (`POST .../schema-exchange/import`) checks the selection (file hash, each schema's fingerprint, blocked rows, required schemas) and queues the event with the per-part hashes and the planned `IsUniqueData` index operations (`UniqueIndexOps`) it checked. The job runs the analysis again and resumes per part: a part already equal to the file is done and skipped, a part still equal to what the apply checked is written, anything else skips that schema as `changedAfterPreview`. Policies and validations are written as diffs; index drops and creates are idempotent (an index already there or already gone is not an error), and the `UniqueIndexOps` are replayed from the event, so a crash after the schema write is finished on redelivery. A second delivery reports the schemas as unchanged and writes no change log and no audit row. An event queued before the review existed (no `Items`) imports every schema of the file as before. | data unchanged; a no-op redelivery adds no change log or audit row; notification sent again |
| data schema export (`SchemaExportEventConsumer`) | uploads the same file to the same `FileId` again | idempotent; notification sent again |
| LMT archive restore (`ArchiveRestoreConsumer`) | `TryBeginProcessingAsync` claims the request with one conditional update (not in progress, not finished): a duplicate delivery loses and does nothing. A pod killed mid-restore leaves the request `InProgress`, so it is not resumed; ask for the restore again | never runs twice; an interrupted restore is requested again, as before |
| data import into a schema (`DataImportEventConsumer`, #385) | runs the import again: records without ItemIds are inserted a second time; records with supplied ItemIds fail the second run with duplicate errors (`VALIDATION_FAILED`) and nothing more is written; the records of an export file are skipped as already stored | accepted (story #362, D23); a second notification is sent (a failure one when ItemIds were supplied) |
| logic workflow import (`WorkflowImportConsumer`) | imports again with new ids | known, unchanged (logic part section; follow-up in `docs/follow-ups.md`) |

During a rolling deploy of the schema-import review (Phase 3), an old worker pod can take an import queued by a new Api pod and process it the old way: every schema in the file, no stale check, no index sync. This is accepted and matches the import before this change. Phase 3 and its console change (Phase 4) are promoted together; rolling back one means rolling back both.

## Compatibility testing (dev, stg)

Compatibility with today's clients is checked by testing in dev and stg before prod step 3 (`docs/compatibility.md`):
the client projects and the consoles are run against the new Api through the gateway, the old hosts' aliases and the os
host. Devops supplies a stg tenant for that testing; stg and prod gateway and ingress access logs (method and path are
enough) help pick the routes real clients use.
