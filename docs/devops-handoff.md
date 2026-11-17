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

## Compatibility replay inputs (stg gate)

`tools/CompatReplay` replays a request corpus against an old service and the new one and compares the answers
(`docs/compatibility.md`, `tools/CompatReplay/README.md`). To build the corpus from real usage, devops supplies stg and
prod gateway and ingress access logs, one file per client project where possible: nginx or ingress-nginx combined
lines, plain `METHOD /path` lines, or JSON lines with a method and a path field. Only method and path are read (query
strings, headers, bodies and addresses are dropped), so logs may be pre-filtered to those two fields. For the run itself
the team needs a dedicated compatibility tenant on stg and its tenant key in an environment variable on the machine that
runs the tool.
