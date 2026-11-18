# Live-client compatibility (gate before prod)

Design 11.1. Before prod step 3 of the switch-over (design 10.2), stg must show that every live client gets the same
answers from blocks-os-net-react as from the old services. The tool is `tools/CompatReplay` (see its README); this page
holds the client list, the entry points and auth modes to cover, the accepted differences and the results.

Status: tool, corpus builder, log importer and accepted-differences seed are done. The client list, the access logs and
the stg run need the team and stg (checklist at the end).

## Client projects

Fill one row per live client project. Do not put tokens or keys here; the compatibility run reads them from
environment variables.

| Client | Tenant | Owner | Areas called | Entry points used | Auth modes used | Own test suite (repo, command) | Suite green on stg |
|---|---|---|---|---|---|---|---|
| (name) | (tenant id) | (person) | os, data, ... | (rows below) | (rows below) | (repo + command, or "none") | (date, run link) |

## Entry points (one corpus row each, per area that serves it)

| Entry point | Example | Corpus source | Covered |
|---|---|---|---|
| Gateway | `api.<domain>/<area>/v4/...` | builder rows tagged `entry:gateway` (every api route); sent to the `gateway` bases | rows built; needs the gateway bases |
| Gateway, path of another area (the old hosts' default rule) | `api.<domain>/os/v4/Key/Gets`, `api.<domain>/data/v4/Log/GetLogs` | `entry:gateway` rows also tagged `gateway-via:<host>`: every api route through each other area's gateway prefix that the Api's fallback sends to it (new URL), compared with the owner's own gateway path on the old side (old URL), so they add no expected differences | rows built; needs the gateway bases |
| Old area host through the alias, tenant by host, no `x-blocks-key` | `data.<old-host>/api/...` | builder rows tagged `entry:host-tenant` (one read per area, no tenant key) with `--old-base <area>=<old host>` | rows built; needs the old hosts |
| os host legacy path | `os.seliseblocks.com/api/<x>` | builder rows tagged `entry:os-legacy` (non-os routes the Api's legacy rule reaches) | rows built |
| New path | `/api/<area>/...` | snapshot rows (`newUrl`) | yes |

## Auth modes (one corpus row each)

| Auth mode | How the row authenticates | Covered |
|---|---|---|
| Bearer | `--bearer-env` | yes (all rows) |
| Host cookie from the console (no `Referer`) | `auth-templates.json`, tag `auth:host-cookie`, `${COMPAT_HOST_COOKIE}` | template; needs the cookie |
| `Origin`-domain cookie from a tenant's custom-domain app | tag `auth:origin-cookie`, `${COMPAT_ORIGIN_COOKIE}`, `${COMPAT_CUSTOM_DOMAIN_ORIGIN}` | template; needs both |
| Third-party `CookieKey` | tag `auth:cookie-key`, `${COMPAT_COOKIEKEY_COOKIE}` | template; adapt to the client |
| `Secret` header (HMAC) endpoints | tag `auth:secret-hmac` on logic `Notifier/Notify` and `SendSecretNotification`, `${COMPAT_SECRET_HMAC}` | template; mutating |
| Anonymous endpoints | rows tagged `anonymous` (from the snapshot), sent without a bearer | yes (snapshot) |
| CORS preflight from a tenant domain | tag `auth:cors-preflight`, `OPTIONS` with `${COMPAT_TENANT_ORIGIN}` | template |

`auth-templates.json` holds only environment placeholders, never values; a corpus file with a literal credential header
fails to load. Export the variables on the machine that runs the tool and pass the file as a second `--corpus`.

## Accepted differences (not failures)

Seeded in `tools/CompatReplay/accepted-differences.json`; the report lists each one that occurred.

| Id | Difference |
|---|---|
| `sec-fetch-site-cross-site-cookie` | Host cookie not promoted to a bearer when `Sec-Fetch-Site` is cross-site or same-site |
| `wrong-verb-405` | Known path, wrong verb: 405 instead of the console HTML 200 (os, localization, monitor) |
| `unknown-api-path-404` | Unknown `/api` path: 404 instead of the console HTML 200 (os, localization, monitor) |
| `merged-console-csp` | One console CSP: monitor's sources added, `object-src 'none'` |
| `graph-log-request-line` | Graph Log history text shows `/api/data/gateway` |
| `log-categories` | Log and metric collections and service names under `blocks-os-net-react` |
| `people-search-regex-escape` | Logic's `People/Gets` escapes the search term (`Regex.Escape`): a term with regex metacharacters is matched as text (`.*` no longer matches everyone, `(a+)+$` no longer reaches the database). Normal terms answer the same. Rows tagged `regex-metachar-search` only (add such a row by hand); `docs/decisions-phase5-b1.md` |

Also accepted by design 11.1 but not seeded because the replay cannot see them: one shared rate-limit budget.

Also accepted, not seeded (no client can see it): the SES receiver (`POST logic/SesEvents/Receive`) takes at most 1 MiB
(`[RequestSizeLimit]`), where the old MailBoxSyncService took Kestrel's 30,000,000-byte default; SNS caps a message at
256 KiB.

## Unchanged behaviour (not a difference)

- **Logic webhook body over 40 MiB answers 400, not 413**, the same as the old logic service. The body is
  `"Failed to read the request form"`: ASP.NET Core reads the form before the action runs, and the old controller and
  its setup are identical to the new ones (seen in Task 26's replicas run: a 52 MiB webhook got 400). Any old guide
  that promises 413 for this route is wrong; a replay that sees 400 here is not a regression.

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

## Checklist (needs the team and stg)

- [ ] **Step 5a, client list.** The team fills the Client projects table (tenant, owner, own test suite).
- [ ] **Step 5b, access logs.** Devops or the team supplies stg and prod gateway and ingress access logs per client
  (paths only is enough; the importer drops everything else). Run `import-logs`, then `build-corpus --source-root <repo root> --usage` (it runs the GET write scan and refuses to write a corpus while a flagged or unresolved GET is on neither the deny nor the reviewed-safe list; `--skip-scan` builds without the scan, warns, and marks every GET that is not reviewed safe as mutating). Review
  the unmatched paths in `usage.json`.
- [ ] **Step 5c, fixtures.** Write `fixtures.json` with bodies from the moved tests and the compatibility tenant's ids.
- [ ] **Step 5d, rows.** Add one corpus row per entry point and auth mode above; tick the Covered columns.
- [ ] **Step 6a, stg prepared.** Gateway and aliases point at the new service, the old services still deployed beside it,
  a dedicated compatibility tenant exists.
- [ ] **Step 6b, replay.** Reads on shared data, then writes on the compatibility tenant only (`--include-mutating`):
  `COMPAT_TENANT_KEY=... dotnet run --project tools/CompatReplay -- --corpus corpus.json --old-base <old> --new-base <new> --tenant-key-env COMPAT_TENANT_KEY --report docs/compat-stg.md`.
  Expected: exit 0 (every difference accepted).
- [ ] **Step 6c, client suites.** Each client project's own suite green against stg after the gateway retarget.
- [ ] **Step 6d, special surfaces** (design 11.1): SignalR hub through the old logic host and the new path; uploads at
  each limit (os 15 MB, data 101 MB, REST 10 MB, logic webhook 51 MiB) and the zip download ticket; stored webhook URLs
  on the old logic host; SES/SNS (corpus row is tagged `manual`); monitor pings to the old `/ping` URLs; error bodies per
  area; per-user rate limit.
- [ ] **Step 7.** Commit results as `docs/compat-stg.md` with `test: live-client compatibility suite and stg results`.

## Running writes safely

Writes (`mutates: true`: PUT, PATCH, DELETE and every POST not in `read-allowlist.json`) are sent only with
`--include-mutating --write-tenant-key-env <VAR> --compat-tenant-id <id> --allow-host <pattern>`. The write key is the
compatibility tenant's own key (never the shared one); every old and new base host must match an allowed pattern such as
`*.stg.example.com` (`*` is one DNS label; after the last `*` the pattern must have at least three literal labels, so `*.example.com` is refused; an exact host with no `*` is also accepted). The replay runs the corpus in snapshot order, one request at a time, old then new, so state written by one
request is visible to the next. Order and clean-up:

1. Run the reads first, without `--include-mutating`. Be aware that first-pass "reads" may write audit rows (append-only) and
   lazily create indexes: a text scan cannot prove that GETs do not write. Run the replay against a compat tenant where
   possible, not a tenant with live customer data. The scan ignores in-memory names (`Add`, `Append*`, `AddDays`, ...) only on
   a receiver that does not match `/repo|store|collection|db|database|context|cache|ledger|publisher/i`; a bare call counts as a
   write. A GET that reaches `EnsureIndexes*` (indexes are created lazily on first use) is denied if the index is unique,
   otherwise reviewed safe. The SignalR `notificationHub` is denied and checked by hand (design 11.1); the GraphQL
   `api/gateway` is replayed as a read (queries only over GET).
2. Run the writes on the compatibility tenant. Deletes and updates act on ids that creates made earlier in the same corpus,
   so put creates before the updates and deletes that need them (`fixtures.json` supplies the ids).
3. Tear down: delete what the run created on the compatibility tenant (or reset the tenant) before the next run, on both
   the old and the new service, so both start from the same state; keep a note of what was left behind in the report.
4. Never point `--allow-host` at a production host.

## Results

| Date | Environment | Corpus | Compared | Unexpected | Report |
|---|---|---|---|---|---|
| (pending) | stg | | | | `docs/compat-stg.md` |
