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
| Gateway | `api.<domain>/<area>/v4/...` | access-log importer (`/<area>/v4/...`) | no |
| Old area host through the alias, tenant by host, no `x-blocks-key` | `data.<old-host>/api/...` | snapshot rows with the old host as `--old-base` | no |
| os host legacy path | `os.seliseblocks.com/api/<x>` | access-log importer (legacy `/api/<x>`) | no |
| New path | `/api/<area>/...` | snapshot rows (`newUrl`) | no |

## Auth modes (one corpus row each)

| Auth mode | How the row authenticates | Covered |
|---|---|---|
| Bearer | `--bearer-env` | no |
| Host cookie from the console (no `Referer`) | `Cookie` header in the corpus row | no |
| `Origin`-domain cookie from a tenant's custom-domain app | `Cookie` plus `Origin` | no |
| Third-party `CookieKey` | row header from the client project | no |
| `Secret` header (HMAC) endpoints | row header; the key comes from the team | no |
| Anonymous endpoints | rows tagged `anonymous` (from the snapshot) | yes (snapshot) |
| CORS preflight from a tenant domain | `OPTIONS` row with `Origin` and `Access-Control-Request-Method` | no |

Header values for the cookie and `Secret` rows come from the team and are not committed: add them as corpus headers in
a local copy of the corpus that is not committed (the report never prints request headers).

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

Also accepted by design 11.1 but not seeded because the replay cannot see them: one shared rate-limit budget.

## Checklist (needs the team and stg)

- [ ] **Step 5a, client list.** The team fills the Client projects table (tenant, owner, own test suite).
- [ ] **Step 5b, access logs.** Devops or the team supplies stg and prod gateway and ingress access logs per client
  (paths only is enough; the importer drops everything else). Run `import-logs`, then `build-corpus --usage`. Review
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

## Results

| Date | Environment | Corpus | Compared | Unexpected | Report |
|---|---|---|---|---|---|
| (pending) | stg | | | | `docs/compat-stg.md` |
