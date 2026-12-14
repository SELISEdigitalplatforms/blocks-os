# Live-client compatibility (gate before prod)

Design 11.1. Before prod step 3 of the switch-over (design 10.2), testing in dev and stg must show that every live
client gets the same answers from blocks-os-net-react as from the old services. Compatibility is checked by that
testing: the client projects' own suites and the consoles run against the new Api, through every entry point and auth
mode below. This page holds the client list, the entry points and auth modes to cover, the accepted differences and the
results.

Status: the client list and the dev and stg test runs need the team (checklist at the end).

## Client projects

Fill one row per live client project. Do not put tokens or keys here.

| Client | Tenant | Owner | Areas called | Entry points used | Auth modes used | Own test suite (repo, command) | Suite green on stg |
|---|---|---|---|---|---|---|---|
| (name) | (tenant id) | (person) | os, data, ... | (rows below) | (rows below) | (repo + command, or "none") | (date, run link) |

## Entry points (test each, per area that serves it)

| Entry point | Example | Tested |
|---|---|---|
| Gateway | `api.<domain>/<area>/v4/...` | |
| Gateway, path of another area (the old hosts' default rule) | `api.<domain>/os/v4/Key/Gets`, `api.<domain>/data/v4/Log/GetLogs` (the Api's fallback sends it to the owning area) | |
| Old area host through the alias, tenant by host, no `x-blocks-key` | `data.<old-host>/api/...` | |
| os host legacy path | `os.seliseblocks.com/api/<x>` (non-os routes the Api's legacy rule reaches) | |
| New path | `/api/<area>/...` | |

## Auth modes (test each)

| Auth mode | Tested |
|---|---|
| Bearer | |
| Host cookie from the console (no `Referer`) | |
| `Origin`-domain cookie from a tenant's custom-domain app | |
| Third-party `CookieKey` | |
| `Secret` header (HMAC) endpoints (logic `Notifier/Notify` and `SendSecretNotification`) | |
| Anonymous endpoints | |
| CORS preflight from a tenant domain | |

## Accepted differences (not failures)

A test that sees one of these has not found a regression; note in the results which ones occurred.

| Id | Difference |
|---|---|
| `sec-fetch-site-cross-site-cookie` | Host cookie not promoted to a bearer when `Sec-Fetch-Site` is cross-site or same-site |
| `wrong-verb-405` | Known path, wrong verb: 405 instead of the console HTML 200 (os, localization, monitor) |
| `unknown-api-path-404` | Unknown `/api` path: 404 instead of the console HTML 200 (os, localization, monitor) |
| `merged-console-csp` | One console CSP: monitor's sources added, `object-src 'none'` |
| `graph-log-request-line` | Graph Log history text shows `/api/data/gateway` |
| `log-categories` | Log and metric collections and service names under `blocks-os-net-react` |
| `people-search-regex-escape` | Logic's `People/Gets` escapes the search term (`Regex.Escape`): a term with regex metacharacters is matched as text (`.*` no longer matches everyone, `(a+)+$` no longer reaches the database). Normal terms answer the same. Rows tagged a search term with regex metacharacters only; `docs/decisions-phase5-b1.md` |

Also accepted by design 11.1: one shared rate-limit budget.

Also accepted (no client can see it): the SES receiver (`POST logic/SesEvents/Receive`) takes at most 1 MiB
(`[RequestSizeLimit]`), where the old MailBoxSyncService took Kestrel's 30,000,000-byte default; SNS caps a message at
256 KiB.

## Mail list paging (story #373)

1. `GET /api/os/Mail/GetTemplates` and `GET /api/os/Mail/GetMailBoxMails` page from 1. A `pageNumber` /
   `PageNumber` of 0 or below returns 400 with
   `{ "isSuccess": false, "errors": { "PageNumber": "PageNumber must be 1 or greater." } }`, and an omitted page
   returns page 1. The bare os-host paths `/api/Mail/GetTemplates` and `/api/Mail/GetMailBoxMails` are served by
   the same os actions and follow the same 1-based rule.
2. The logic area's routes `/api/logic/Mail/GetMailBoxMails` and `/api/logic/Template/Gets` (also bare
   `/api/Template/Gets`, which has no os twin) keep 0-based paging (story #373 D18), and `Notifier/GetNotifications`
   is unchanged (D27).
3. In-group callers change in the same release with no deprecation window: the web console (this change),
   blocks-studio and blocks-agents' MCP catalog (D29, released by its own owner). The break for outside callers was
   signed off by Anubis308 (D7).
4. Minimum CLI for `blocks pull`: the first `@seliseblocks/cli-os` release after 0.12.0 whose CHANGELOG lists the
   1-based mail template pull (story #373). An older CLI's `blocks pull` sends page 0 and gets 400 once this change
   is live.

## Unchanged behaviour (not a difference)

- **Logic webhook body over 40 MiB answers 400, not 413**, the same as the old logic service. The body is
  `"Failed to read the request form"`: ASP.NET Core reads the form before the action runs, and the old controller and
  its setup are identical to the new ones (seen in Task 26's replicas run: a 52 MiB webhook got 400). Any old guide
  that promises 413 for this route is wrong; a test that sees 400 here has not found a regression.

## Not a client-visible difference, but note it

- **Swagger documents.** `/swagger/v1/swagger.json` still answers, with every area. Since the per-area Swagger documents
  were added, its operations are tagged `<area> / <Controller>` (was `<Controller>`) and every operation has an
  `operationId` (`<area>_<Controller>_<Action>`, made unique). Anyone who generates a client from v1 gets different
  class and method names; the paths had already changed with the merge (`/api/<area>/...`). Generate from the area's own
  document (`/swagger/<area>/swagger.json`) instead.

## Known pre-existing behaviour (not caused by the switch-over)

- **False "No ping received" incidents from the old logic Api pods.** `SeliseBlocks.MonitorDriver.OS` 4.1.0, which the old
  logic Api uses, registers the heartbeat checker `HealthCheckBackgroundWorker` in every host that calls
  `RegisterBlocksObservabilityServices()`. The old logic Api pods never receive heartbeat pings, so their checker raises
  "No ping" incidents (and alerts) that the monitor side's pings then resolve. This happens today. It ends when the
  hotfix in the `docs/rollout.md` preconditions is deployed to the old logic repo, or when the old logic Api pods stop (step 7.2).

## Checklist (needs the team, dev and stg)

- [ ] **Client list.** The team fills the Client projects table (tenant, owner, own test suite).
- [ ] **Routes real clients use.** Stg and prod gateway and ingress access logs (method and path are enough) show which
  routes each client calls; make sure the tests below reach them.
- [ ] **dev, then stg prepared.** Gateway and aliases point at the new service, the old services still deployed beside
  it, a test tenant exists for writes (never a tenant with live customer data).
- [ ] **Client suites.** Each client project's own suite green against dev, then stg, after the gateway retarget.
- [ ] **Consoles.** Every old console and the new console used through each entry point and auth mode above; tick the
  Tested columns.
- [ ] **Special surfaces** (design 11.1): SignalR hub through the old logic host and the new path; uploads at each limit
  (os 15 MB, data 101 MB, REST 10 MB, logic webhook 51 MiB) and the zip download ticket; stored webhook URLs on the old
  logic host; SES/SNS; monitor pings to the old `/ping` URLs; error bodies per area; per-user rate limit.
- [ ] **Results.** Fill the table below (and commit it with `test: live-client compatibility results`).

## Results

| Date | Environment | What was tested | Unexpected differences | Notes |
|---|---|---|---|---|
| (pending) | dev | | | |
| (pending) | stg | | | |
