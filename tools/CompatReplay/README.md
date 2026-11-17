# CompatReplay

Live-client compatibility gate (design 11.1). Sends the same requests to an old service and to blocks-os-net-react and
compares status, the headers clients depend on and the normalised JSON body. Exit 0 when every difference is listed in
`accepted-differences.json`, 1 on any other difference, 2 on a usage error.

    dotnet test tools/CompatReplay.Tests -m:3 --disable-build-servers

All commands: `dotnet run --disable-build-servers --project tools/CompatReplay -- <args>`.

## 1. Corpus

    build-corpus --snapshot server/tests/Api.Tests/Parity/snapshot --source-root <repo root> --out corpus.json [--fixtures fixtures.json] [--usage usage.json]
    build-corpus --snapshot server/tests/Api.Tests/Parity/snapshot --skip-scan --out corpus.json     # no scan: every GET not reviewed safe is mutating

One request per (method, route) of the snapshots: `oldUrl` as served today, `newUrl` under `api/<area>/` (SES at
`logic/SesEvents/Receive`, monitor `health/databases` at `api/monitor/health/databases`), route parameters filled with
fixtures. Extra rows, tagged so the replay and the accepted differences can tell them apart:

- `entry:gateway`: `/<area>/v4/<route>` for every api route (sent to the `gateway` bases, see below). Also, tagged
  `gateway-via:<host>`, `/<host>/v4/<route>` through every other area's gateway prefix that the Api's gateway fallback
  sends to the route's area (the old hosts' default rule: a route the host does not serve goes to os when os serves it,
  else to the one other area; logic yields to one other): new URL `/<host>/v4/<route>` (`/os/v4/Key/Gets`,
  `/data/v4/Log/GetLogs`), old URL the owner's own gateway path (`/localization/v4/Key/Gets`, `/os/v4/Log/GetLogs`),
  which is what the old gateway served for that request. A row so checks that the fallback answers as the owner did,
  with no expected differences. Never a route the host serves.
- `entry:os-legacy`: for a non-os route that the Api's legacy rule would reach from `/api/<route>` (os has no such route and no other area
  serves it): old URL on the old area host, new URL the plain `/api/<route>` on the new service.
- `entry:host-tenant` (also `no-tenant-key`): one read per area sent without `x-blocks-key`, the tenant found by host.
- Probes per area: `unknown-path`, `wrong-verb`, `console`; tags `graph-log-history` and `log-services` on the rows the
  Graph Log and log-service accepted differences need. SES is tagged `manual` and never sent.

**Deny by default.** `build-corpus` runs the GET write scan itself. `--source-root <repo root>` is the folder that holds `server/src`: every area's GETs are scanned in the merged code (the Api's `Controllers/<Area>` and the domain services behind them), which is the code that answers the replay.
The scan runs over every snapshot GET; the command exits 2 and writes no corpus, listing the GETs, while a flagged or unresolved
GET that is not framework (health, swagger, ping) is on neither the deny list (`deniedGets` and the name rules) nor the
reviewed-safe list (`getReviewedSafe`). A GET that reaches a unique index (`EnsureIndexes*` that creates one) or the Uilm
`MarkLiveAsync` must be denied; review is not enough. Unresolved GETs are handed to the builder as mutating. Without
`--source-root` the command refuses, unless `--skip-scan` is given: it then prints a warning, does not scan, and marks every
GET that is not on the reviewed-safe or read list as mutating (framework GETs too).

**What mutates.** Reads are an allow-list. A GET/HEAD/OPTIONS is a read unless it is on the deny-list: any name with
`Ping` or `Token`, `download-zip`, catch-all routes (they run functions and proxies), the git hosting calls that use stored
OAuth tokens, migration status, pending deploy. A POST is a read only if it is in `read-allowlist.json`, each entry
reviewed against the controller and the service code; the file also lists the read-sounding POSTs found to write
(`GetPreSignedUrlForUpload`, `Functions/Test`, `Migration/Verify`, ...) with the reason. PUT, PATCH, DELETE always mutate.
Add an entry only after reading the service method; each has a `review` note naming it. GETs the write scan flags (`GetWriteScanTests`: it follows every snapshot GET's controller action two service levels deep and flags claim, insert, update, delete, save, write, record, audit and similar calls; `GetWriteScanner` lives in the tool, `build-corpus` uses it) must be in `deniedGets` (not sent as reads) or `getReviewedSafe` with a reason ("audit only: writes an append-only audit row" for audit rows). A GET whose action the scan cannot find is on a list or is a framework endpoint (health, swagger, ping, `CorpusBuilder` treats any other unresolved GET as mutating. The SignalR `notificationHub` is always denied (a GET there is negotiate or a long-poll; SignalR is checked manually per design 11.1). The GraphQL `api/gateway` is a read, reviewed safe: GraphQL over GET executes queries only and the server refuses mutations over GET. `fixtures.json` can override either way.

**Receiver rule.** In-memory names (`Add`, `AddRange`, `Append*`, `AddDays` and the other date adders, `Remove*`, `Set`, `Create`, `Consume` and similar) are ignored only when the call has a receiver whose name does not match `/repo|store|collection|db|database|context|cache|ledger|publisher/i` (`names.Add(x)` is ignored, `_repository.Add(x)` and `_dbContext.Set.Add(x)` are flagged). A bare call with no receiver (or `this.`/`base.`) is a write. A receiver that is a call is judged by that call's name (`db.GetCollection<T>("x").Add(y)` is flagged). Helper names that exist only as response or key builders (`SetSuccess`, `SetErrorMessage`, `StoreKey` ...) may be called bare but are flagged on a store-like receiver. `MarkLiveAsync` and `EnsureIndexes*` are never ignored: `EnsureIndexes*` creates indexes lazily on first use (schema change on shared data), so every GET that reaches one (followed at any depth, calls resolved by the declared type of the receiver) is denied if it creates a unique index, and otherwise reviewed safe with that reason. A test fails if an ignored name is ever ignored on a store-like receiver anywhere in `server/src`.

**First-pass "reads" are not guaranteed read-only.** A GET or reviewed POST read may still write append-only audit rows and may lazily create indexes the first time it runs. A text scan cannot prove that GETs do not write: it follows names two levels deep and can miss a write behind an interface, a dynamic call or a deeper layer. Run the replay against a compat tenant where possible, not against a tenant with live customer data. GETs that create a unique index on first use (localization `Key/GetTimeline` and friends) are denied because that is a schema change on shared data. `POST Service/GetAll` (os and logic) is not a read: it writes a secret-read audit row for each referenced connection string.

`fixtures.json` (optional, values for the compatibility tenant only, never secrets):

    { "params": { "id": "..." },
      "bodies": { "POST os api/Project/Create": { "name": "compat" } },
      "mutates": { "POST os api/Project/Search": false } }

Keys of `bodies` and `mutates` are `"METHOD area template"`.

**A corpus holds relative paths only** (a single leading slash; the base URLs come from the command line, and the replay refuses any request whose host is not the configured base host). **Credentials never live in a corpus file.** Loading a corpus fails if `Authorization`, `Cookie`, `x-blocks-key`, `Secret`
or the like holds a literal value. A header may be an environment placeholder, `"Cookie": "${COMPAT_HOST_COOKIE}"`, resolved
at run time. `auth-templates.json` holds such rows for the auth modes that need secrets: host cookie (no bearer, no tenant
key), `Origin`-domain cookie, CookieKey, `Secret` (HMAC) endpoints and a CORS preflight. Set the variables it names, adapt
the rows to the client, and pass it as another `--corpus`. Rows tagged `no-bearer` or `anonymous` are sent without a bearer.

## 2. Access logs (team supplies them later)

    import-logs --snapshot <dir> --out usage.json [--top 50] --log acme=ingress-acme.log --log gateway.log

Each `--log` is `[client=]path` (client defaults to the file name). One request per line, any mix of:

1. nginx / ingress-nginx "combined" lines. Only the quoted request line (`"GET /x?q HTTP/1.1"`) is read.
2. Plain `METHOD /path`, optionally with a leading count as `sort | uniq -c` writes it (`12 GET /api/Key/Gets`).
3. JSON lines with `method` (or `request_method`, `verb`) and `path`, `uri`, `request_uri`, `url` or `request`.

Only method and path are kept: query strings, headers, bodies, addresses and tokens are dropped. A path maps to an area
as `/<area>/v4/<route>` (gateway, assumed to forward to `api/<route>`), `/api/<area>/<route>` (new) or legacy
`/api/<route>` (os first, else the single other area serving it, else unmatched); if an area-looking first segment
finds no route (`/api/Monitor/GetMonitorList`), the legacy reading is tried. The output lists the top N
(client, area, method, template) by count, plus unmatched paths with everything after the first two segments masked as `{x}`.
Pass it to `build-corpus --usage` to tag rows `client:<name>`. If the gateway maps `/<area>/v4/...` differently, change
`Resolve` in `AccessLogImporter.cs`.

## 3. Replay

    --corpus corpus.json [--corpus auth-templates.json] \
    --old-base os=https://old-os --old-base data=https://old-data --old-base logic=... --old-base gateway=https://api.stg \
    --new-base https://new-host [--new-base gateway=https://api.stg-new] \
    --tenant-key-env COMPAT_TENANT_KEY [--bearer-env COMPAT_BEARER] --report docs/compat-stg.md [--area data,logic]

- `--old-base` and `--new-base` are repeatable: `area=url` for one area (or `gateway`), a plain `url` for all. A row with
  no base is skipped and counted ("Skipped (no base)"). `--area` limits the run to those areas.
- The tenant key (header `x-blocks-key`) and the bearer token come from the named environment variables. They are never
  written to the report or the console; the report scrubs any occurrence of their values, redacts credential headers and
  token-like query values (also in `Location` and `Link`), shows `Set-Cookie` as name and attributes only, and lists JSON
  paths of body differences, never body values.
- **Writes** (`mutates: true`) are skipped unless `--include-mutating`, which needs all of: `--write-tenant-key-env` (the
  compatibility tenant's own key, different from the shared one), `--compat-tenant-id`, and `--allow-host` patterns
  (repeatable; `*` matches exactly one DNS label and after the last `*` a pattern needs at least three literal labels, for example `*.stg.example.com`; `*.stg.*` is refused) that every old and new base host matches. Otherwise the run is refused
  before anything is sent. Reads use the shared key, writes the compat key (and `--write-bearer-env` if given).
  Each run also needs the writes' order and clean-up planned: see `docs/compatibility.md`.
- `--rules` and `--accepted` override the `rules.json` and `accepted-differences.json` next to the tool.

`rules.json`: `default` and per-endpoint (`method`, `pathRegex`) `ignoreKeys` (the value is skipped; the key must still be
present on both sides with the same JSON kind), `valuePatterns` (two strings that both match one pattern are equal;
`keys` limits a pattern to those property names) and `ignoreBody`. Numbers compare by raw text, so `1` and `1.0` differ.

`accepted-differences.json`: each entry has an `id`, a `description` and any of `areas`, `methods`, `pathRegex`,
`requestHeaders`, `requestTags`, `oldHeaders` (old response header regexes), `kinds`, `nameRegex`, `oldStatus`, `newStatus`,
`oldValueRegex`, `newValueRegex`, `newPolicySupersetOfOld`; all present conditions must hold. The 404 and 405 entries need
the row tag and an old `text/html` answer, so a real endpoint turning 200 into 404 is still a failure. `graph-log-request-line`
and `log-categories` are pinned to exact JSON paths; log and trace item names are not covered yet: add their paths after
the first stg run.
