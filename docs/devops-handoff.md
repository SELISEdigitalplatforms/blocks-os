# DevOps handoff

Notes for whoever sets up ingress and deployment for blocks-os-net-react.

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

**What this means for ingress:** path rules on the os ingress that sent `/api/<path>` to other services (data, logic,
localization, monitor) are no longer needed for the merged host. Send all of `/api/*` on the os host to the
blocks-os-net-react Api. This covers only the os host; the per-path aliases on the old data, logic, localization and
monitor hosts (design §7.2) are still needed.

## Switch-over: what devops applies

Everything an ingress, gateway or DNS needs at switch-over (design §7.2, §10.2). The order of steps is in
`docs/rollout.md`; every step there marked "devops" is described here. Do this per environment (dev, stg, prod).
Today's ingress definitions came from devops and are not in the repo, so the real tables are **generated from them**:

    dotnet run --project tools/alias-table -- --ingress <folder with kubectl get ingress -o yaml files> \
      --snapshot server/tests/Api.Tests/Parity/snapshot --out <out>

(input formats and rules: `tools/alias-table/README.md`). The run writes `<host>.alias-table.yaml` for each old host and
`os-host-ingress-settings.yaml`; it stops, writing nothing, when an ingress path has no owner in the endpoint snapshot.
Attach the output of each environment to the change.

### Alias table per old host

Aliases are applied **per path**, not as one blanket rule. Each rule: requests whose path starts with `pathPrefix` go to
blocks-os-net-react (`blocks-os-net-react-api`) at `target` (the prefix is replaced), the `Host` header **kept**
(Genesis finds the tenant by host, and os's cookie middleware uses the host name), WebSocket upgrade allowed where
`webSocket: true`. `permanent: true` rules stay after the old services are shut down.

The hosts: data, logic, localization, monitor, and the mailbox host (logic's MailBoxSyncService). The os host needs no
alias table: see "Legacy os-host paths" above. Reference inputs for the paths the design already knows are in
`tools/alias-table/examples/`, and their output follows below; regenerate from the real ingress files and use those for
the change.

Rules the tool applies (so devops can check its output):

- `/api/<x>` on an old host goes to `/api/<area>/<x>` where the area is the service that owns the path: the host's own
  service first, then os, then the one other service that has it. Example: `/api/Log/GetLogs` on the data host goes to
  `/api/os/Log/GetLogs`, `/api/gateway` on the data host to `/api/data/gateway`.
- SignalR outside `/api` (`/NotificationHub` on the data host) goes to `/api/logic/notificationHub` with WebSocket.
- `/ping`, `/health/live`, `/health/ready`, `/swagger*` keep their path (the Api serves them for the whole service).
- Mailbox host `/SesEvents/Receive` goes to `/logic/SesEvents/Receive` (permanent, **applied first**, rollout step 2).
- Monitor `/health/databases` goes to `/api/monitor/health/databases`.
- The path `/` is the console, not an alias.

### Permanent aliases

Outside systems store these paths and cannot be migrated, so their aliases are never removed, even after the old
services and consoles are gone:

| Path (old host) | Why |
|---|---|
| `/api/Workflow/Webhook*` (logic host) | webhook URLs saved in other systems are built from the logic console's own host |
| `/api/objects/download-zip*` (data host) | download links of the zip ticket |
| `/api/Key/GetUilmFile`, `/api/Key/GetCloudUilmFile`, `/api/Key/GetUilmManifest` (localization host) | UILM files fetched by client apps |
| `/ping` (every old host) | seeded outbound monitors (`MonitorConfigurations`) call `https://{data,logic,localization,monitor,os}.<domain>/ping` |
| `/SesEvents/Receive` (mailbox host) | AWS SNS subscription |

Function and proxy URLs go through the gateway (`/logic/v4/fn`, `/logic/v4/proxy`), whose mapping only retargets.

### os host ingress settings

The os host now serves what five hosts served, so its ingress needs the **largest** value of each setting of the five old
hosts (from today's ingress definitions; `os-host-ingress-settings.yaml` computes the largest and adds the floors
below). Floors, whatever the old files say:

| Setting (nginx) | At least | Why |
|---|---|---|
| `proxy-body-size` | **105,906,176 bytes** (101 MiB) | data uploads. The Api enforces its own smaller limits per route (REST 10 MiB, the rest of `/api/data` 15 MiB, os 15 MB, logic webhook 51 MiB), so the ingress limit is the largest |
| `proxy-read-timeout`, `proxy-send-timeout` | the largest of the five old hosts; an hour for `GET /api/data/objects/download-zip` | the zip stream and long uploads |
| `proxy-buffering` | `off` | `GET /api/data/objects/download-zip` streams; SSE and long polling |
| WebSocket / SSE | upgrade allowed (`Upgrade` and `Connection` headers kept) | `@seliseblocks/genesis-os` connects to `${BLOCKS_LOGIC_BASE_URL}/api/NotificationHub` and needs a WebSocket upgrade |
| `Host` header | kept, not rewritten | tenant by host |

Also on the os host: all of `/api/*` to the Api (no path rules to other services), everything else to the same service
(console). No ingress `add_header` for `Content-Security-Policy`, `Cache-Control` or `ETag` on `/api/*`: a function or
proxy response's own headers must reach the caller unchanged.

### Gateway retarget

`api.domain.com/<area>/v4/*` to `os.seliseblocks.com/api/<area>/*` for `<area>` in `os`, `data`, `logic`,
`localization`, `monitor`. Public URLs and request and response bodies are unchanged for clients. Done at rollout step 3
(prod: only after the compatibility gate of design §11.1 passed in stg).

### Order (summary; the full runbook with rollback is `docs/rollout.md`)

1. SES alias on the mailbox host, then confirm an SES event reaches the new Api.
2. Gateway retarget and the four old hosts' alias tables; old monitor console host redirected (old monitor Api scaled to 0).
3. Os host ingress to blocks-os-net-react with the settings above (the old os Api pod stops).
4. Old data, logic, localization Api pods keep running behind their aliases until the team decides.
5. Later, when the team decides: old console hosts redirect `/app/*` to `os.seliseblocks.com/app/go/<area>/*`.

### Data setup scripts (run by someone with database access, not devops)

`tools/allowlist-twins.js`, `tools/env-setup/health-ping-rows.js`, `tools/env-setup/localization-permissions.js`,
`tools/env-setup/preflight.js`: mongosh scripts, idempotent; the preflight is read-only. Their use and order are in
`docs/rollout.md`. Switch-over waits for `preflight clean`.

### Reference tables (generated from `tools/alias-table/examples/`, not from real ingress files)

These show the shape and the rules at work. Real tables come from today's ingress files, per environment. `ws` = WebSocket
upgrade, `perm` = permanent.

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
| logic | `/api/Workflow/Webhook` | `/api/logic/Workflow/Webhook` | | yes |
| logic | `/ping` | `/ping` | | yes |
| mailbox (logic) | `/SesEvents/Receive` | `/logic/SesEvents/Receive` | | yes |
| mailbox (logic) | `/ping` | `/ping` | | yes |
| localization | `/api` | `/api/localization` | | |
| localization | `/api/Key/GetUilmFile`, `/api/Key/GetCloudUilmFile`, `/api/Key/GetUilmManifest` | same under `/api/localization` | | yes |
| localization | `/ping` | `/ping` | | yes |
| monitor | `/api` | `/api/monitor` | | |
| monitor | `/health/databases` | `/api/monitor/health/databases` | | |
| monitor | `/ping` | `/ping` | | yes |

Open for the team: logic's `/csp-report` (a non-`/api` snapshot path) would map to `/api/logic/csp-report`; confirm the
logic area keeps that route there when it is folded in.
