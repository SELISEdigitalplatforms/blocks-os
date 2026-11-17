# CompatReplay

Live-client compatibility gate (design 11.1). Sends the same requests to an old service and to blocks-os-net-react and
compares status, the headers clients depend on and the normalised JSON body. Exit 0 when every difference is listed in
`accepted-differences.json`, 1 on any other difference, 2 on a usage error.

    dotnet test tools/CompatReplay.Tests --disable-build-servers

All commands: `dotnet run --project tools/CompatReplay --disable-build-servers -- <args>`.

## 1. Corpus

    build-corpus --snapshot server/tests/Api.Tests/Parity/snapshot --out corpus.json [--fixtures fixtures.json] [--usage usage.json]

One request per (method, route) of the snapshots: `oldUrl` as served today, `newUrl` under `api/<area>/` (SES at
`logic/SesEvents/Receive`, monitor `health/databases` at `api/monitor/health/databases`), route parameters filled with
fixtures. Per area it adds probes tagged `unknown-path`, `wrong-verb` and `console`. Every request has `mutates`:
false for GET/HEAD/OPTIONS and for POSTs whose action name starts with Get, List, Query, Search, Count, Find or Exists
and holds no write word; everything else is true (a wrong guess only skips a read). SES is tagged `manual` and never sent.

`fixtures.json` (optional, values for the compatibility tenant only, never secrets):

    { "params": { "id": "..." },
      "bodies": { "POST os api/Project/Create": { "name": "compat" } },
      "mutates": { "POST os api/Project/Search": true } }

Keys of `bodies` and `mutates` are `"METHOD area template"`.

## 2. Access logs (team supplies them later)

    import-logs --snapshot <dir> --out usage.json [--top 50] --log acme=ingress-acme.log --log gateway.log

Each `--log` is `[client=]path` (client defaults to the file name). One request per line, any mix of:

1. nginx / ingress-nginx "combined" lines. Only the quoted request line (`"GET /x?q HTTP/1.1"`) is read.
2. Plain `METHOD /path`, optionally with a leading count as `sort | uniq -c` writes it (`12 GET /api/Key/Gets`).
3. JSON lines with `method` (or `request_method`, `verb`) and `path`, `uri`, `request_uri`, `url` or `request`.

Only method and path are kept: query strings, headers, bodies, addresses and tokens are dropped. A path maps to an area
as `/<area>/v4/<route>` (gateway, assumed to forward to `api/<route>`), `/api/<area>/<route>` (new) or legacy
`/api/<route>` (os first, else the single other area serving it, else unmatched). The output lists the top N
(client, area, method, template) by count, plus unmatched paths with id-like segments masked. Pass it to `build-corpus
--usage` to tag rows `client:<name>`. If the gateway maps `/<area>/v4/...` differently, change `Resolve` in
`AccessLogImporter.cs`.

## 3. Replay

    --corpus corpus.json --old-base https://old-host --new-base https://new-host \
    --tenant-key-env COMPAT_TENANT_KEY [--bearer-env COMPAT_BEARER] --report docs/compat-stg.md [--include-mutating]

- The tenant key (header `x-blocks-key`) and the bearer token come from the named environment variables. They are never
  written to the report or the console; the report scrubs any occurrence of their values, redacts credential headers
  (`Authorization`, `Cookie`, `Set-Cookie`, `x-blocks-key`, `Secret`) and token-like query values, and lists JSON paths
  of body differences, never body values.
- Requests with `mutates: true` are skipped unless `--include-mutating`; use that only against the compatibility tenant.
- `--rules` and `--accepted` override the `rules.json` and `accepted-differences.json` next to the tool.

`rules.json`: `default` and per-endpoint (`method`, `pathRegex`) `ignoreKeys` (dropped wherever they appear),
`valuePatterns` (two strings that both match one pattern are equal) and `ignoreBody`.

`accepted-differences.json`: each entry has an `id`, a `description` and any of `areas`, `methods`, `pathRegex`,
`requestHeaders`, `kinds`, `nameRegex`, `oldStatus`, `newStatus`, `oldValueRegex`, `newValueRegex`; all present
conditions must hold. The `graph-log-request-line` and `log-categories` name patterns are guesses at field names;
confirm them on the first stg run.
