# AliasTable

Builds, for each old Api host (data, logic, localization, monitor, and the logic mailbox host), the table of ingress
aliases that keeps old URLs working after switch-over (design §7.2, §10.2). Devops runs it with today's ingress
definitions and applies the result from `docs/devops-handoff.md`.

    dotnet run --project tools/alias-table -- \
      --ingress <ingress-yaml-file-or-folder> \
      --snapshot server/tests/Api.Tests/Parity/snapshot \
      --out <out-folder>
    dotnet test tools/alias-table.Tests

Run it once per environment (dev, stg, prod) with that environment's ingress files.

## Input

Any number of `.yaml`/`.yml` files (a folder is read recursively), each with one or more documents:

1. **A Kubernetes `Ingress`**, as `kubectl get ingress -n <ns> -o yaml` prints it. One definition per `spec.rules[].host`;
   every `http.paths[].path` is a prefix rule (a regex path such as `/api(/|$)(.*)` counts as its literal start, `/api`).
   Other kinds (Service, ...) are skipped. Limits come from the nginx annotations `proxy-body-size`,
   `proxy-read-timeout`, `proxy-send-timeout`, `proxy-connect-timeout`, `proxy-buffering`, `websocket-services`.
2. **The simple form**, for a host whose ingress is not at hand:

       host: dev-data.example.com
       area: data
       paths:
         - /api/Log
         - path: /NotificationHub
           webSocket: true
       settings: { proxyBodySize: 101m, readTimeoutSeconds: 600 }

The **area** (which service the old host was) is the annotation `alias-table/area`, the simple form's `area`, or the
host's first label without `dev-`/`stg-`/`qa-`/`prod-`/`uat-` (`data`, `logic`, `localization`, `monitor`, `os`; `mail`,
`mailbox`, `ses` are logic's mailbox host). Anything else stops with a message naming the host.

The path rule `/` on a console host is the console and gets no alias; on a mailbox host (host `mail`/`mailbox`/`ses`,
a backend named `...mailbox...`, or `mailbox: true`) it expands to the MailBoxSyncService routes of the snapshot, and
generation fails if no `SesEvents/Receive` rule results. The logic console host always gets `/api/NotificationHub`
(capital N) and `/api/notificationHub` with WebSocket. `rewrite-target` and `use-regex` annotations produce a warning. The os host gets no alias file: the Api routes legacy os paths itself.

## What it decides

For each path rule, the backend service named in the ingress (`blocks-os`, `blocks-logic`, ...) gives the owner area and
the endpoint snapshot must agree (else generation stops); with no recognisable backend the owner is found in the endpoint snapshot (segment by segment, case-insensitive, `{parameters}`
match anything): the host's own area first, then os, then the one other area that has the path (so `/api/Log/*` on the
data host goes to `/api/os/Log/*`). A path that no snapshot endpoint owns, or that two other areas own, stops the run
and writes nothing. Targets:

- `/api/<x>` goes to `/api/<area>/<x>`; the rule keeps the old path's casing.
- `/NotificationHub` (SignalR outside `/api`) goes to `/api/logic/notificationHub`, WebSocket on.
- `/ping`, `/health/live`, `/health/ready`, `/swagger*` stay where they are (the Api serves them for the whole service), and so
  does logic's `/csp-report`: the Api serves `POST /csp-report` at the root (Task 20, `Composition/Logic/CspReportEndpoint.cs`).
- `/SesEvents/Receive` goes to `/logic/SesEvents/Receive`.
- `/health/databases` (monitor) goes to `/api/monitor/health/databases`; any other non-`/api` snapshot path goes to
  `/api/<area>/<path>`.
- `webSocket` is on for the notification hub or when the input says so.
- `permanent` is on for paths outside systems store (by the owning area): logic webhooks (`/api/Workflow/Webhook*`),
  the data zip download, localization UILM files and `/api/Language/Gets`, `/api/Module/Gets`, monitor
  `/api/Health/Ping/{id}`, `/ping`, SES. A blanket `/api` rule adds the permanent paths of the host's own area as
  explicit rules, so they are visible.

## Output

- `<host>.alias-table.yaml` per old host: `rules` of `pathPrefix`, `target`, `webSocket`, `permanent`.
- each alias file also holds that host's own `ingressSettings` (and `warnings`).
- `os-host-ingress-settings.yaml`: the largest body size and timeouts of all the old ingresses, with the floor the
  merged Api needs on the os host (data upload 105,906,176 bytes, read and send timeouts of at least 3600 s, response and
  request buffering off, WebSocket), and `osHostRulesToOtherServices` (os-host rules outside `/api` that point at another service).

Exit code 0 on success, 1 when input is wrong (message on stderr), 2 for bad arguments.

## The reference table is also read by the Api

`examples/*.yaml` is the documented old-ingress table. Besides this tool, two others read it, so it stays in one place:

- the Api embeds it (`server/src/Hosts/Api/Composition/OldHostIngressTable.cs`; `deploy/Dockerfile.api` copies the
  folder): a gateway path `/api/<area>/<x>` that the area does not serve goes where the old `<area>` host's rule under
  `/api/` sent `<x>` (`docs/devops-handoff.md`, "Gateway retarget");
- `tools/CompatReplay build-corpus` builds `entry:gateway` rows for those paths (`--old-ingress`).

A cross-service `/api/<x>` rule found in the real ingress files and missing here is added here, so the Api learns it.
