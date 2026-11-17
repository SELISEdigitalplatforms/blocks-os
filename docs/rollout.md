# Rollout: switch-over from the five services to blocks-os-net-react

Design §10.2 and §10.3. Order of environments: dev, then stg, then prod. Every step that touches an ingress, gateway or
DNS is marked **(devops)**; devops applies it from `docs/devops-handoff.md`. Until switch-over, hotfixes go to the old
repo (prod runs it) and to this repo, and are logged in `docs/hotfix-log.md`.

> **Design follow-up.** Design §10.2 retargets the gateway to `os.seliseblocks.com/api/<area>/` at step 3, but until the os
> host ingress moves (step 4) the os host still points at the old os service, which has no `/api/<area>/` routes. This
> runbook therefore adds a step 3a (prefix rules on the os host, checked with one request per area) before the gateway
> retarget. §10.2 should be amended to say so.

Hosts per environment (the os host in the steps below is the one of that environment):

| Environment | os host | Old hosts |
|---|---|---|
| dev | `dev-os.blocksdevelopers.com` | `dev-{data,logic,localization,monitor}.blocksdevelopers.com` |
| stg | `stg-os.blocksdevelopers.com` | `stg-{data,logic,localization,monitor}.blocksdevelopers.com` |
| prod | `os.seliseblocks.com` | `{data,logic,localization,monitor}.seliseblocks.com` |

(Confirm against the ingress files devops supplies; the table follows the hosts in the old repos' settings and tests.)

## Tools

Run by someone with database access. **Connection strings go in environment variables only, never in a command line,
an argument or a file**: the scripts run as `mongosh --nodb --file <script>` and open `ROOT_MONGO_URI`/`ROOT_DB`
themselves.

| Tool | What | Where |
|---|---|---|
| `SecretsMerge write`, `check` | writes / compares the secret document `blocks-secret-os-net-react` | `tools/SecretsMerge` |
| `tools/allowlist-twins.js` | adds the `api/<area>/` twins to `IdentityConfigurations.AllowedApis` | mongosh |
| `tools/env-setup/health-ping-rows.js` | health-ping row; `DISABLE_OLD_SERVICES=true` / `ENABLE_OLD_SERVICES=true` | mongosh |
| `tools/env-setup/localization-permissions.js` | inserts missing `blocks-localization::*` rows per tenant (insert only) | mongosh |
| `tools/env-setup/preflight.js` | read-only: lists what is missing | mongosh |
| `tools/alias-table` | per old host alias table from today's ingress files | `dotnet run` |

All mongosh scripts:

    ROOT_MONGO_URI=<from the secret store> ROOT_DB=<root database> \
    SNAPSHOT_DIR=server/tests/Api.Tests/Parity/snapshot \
      mongosh --nodb --quiet --file tools/env-setup/preflight.js

- **Dry run by default.** A script writes only with `APPLY=true`, and then also needs `EXPECTED_DB=<the root database
  you mean to change>`; a value that is not the `ROOT_DB` is refused. Always do a dry run first and read it.
- Every change is printed as a `CHANGE {json}` line (`applied` true or false): twin added, row inserted (with `_id`),
  health row switched on or off (by `ServiceName`). Keep the output of each environment with the change; a reverse
  script can read those lines.
- `localization-permissions.js` only inserts. It never edits an existing row (roles, archived flags and edited
  descriptions stay) and it refuses tenants on another cluster unless `SKIP_TENANTS=<ids>` lists them (run it against
  that cluster instead).

## Preconditions (checklist, per environment; all ticked before step 1)

- [ ] All build-out steps of design §6.1 done and deployed to this environment; tests and endpoint parity green.
- [ ] Secret document `blocks-secret-os-net-react` written and `SecretsMerge check` exits 0 in this environment.
- [ ] Allow-list twins added (`allowlist-twins.js` with `APPLY=true`, exit 0; old entries kept; the document's `_id`
      is in its output; there is exactly one `IdentityConfigurations` document).
- [ ] Health-ping row for `blocks-os-net-react` added (`health-ping-rows.js`).
- [ ] Localization permissions seeded (`localization-permissions.js`); tenants on other clusters done there or listed.
- [ ] **OIDC redirect URI checked:** the new console's exact redirect URI (os host, the console's callback path, as the
      built console sends it) is registered on the os OIDC client (`BLOCKS_OS_CLIENT_ID`). Confirm in the IAM client
      configuration, not by assuming the old os callback is the same.
- [ ] **LMT managed-service registration** (design §10.3): if the Api ships logs over the bus
      (`ServiceBusConnectionString` set), `blocks-os-net-react` is registered in `BlocksManagedServices` (topic
      `lmt-blocks-os-net-react`) through os's RegisterService flow. Skip when it is not set.
- [ ] `BLOCKS_VAULT_TYPE` on the Api and workers is set as it is today.
- [ ] In-cluster callers inventoried and every k8s-name caller repointed (`docs/in-cluster-callers.md`, section 2 filled).
- [ ] `UserRateLimitPerSecond` on the Api set to the sum of today's five services' values.
- [ ] `preflight.js` prints `preflight clean` (exit 0). **Run it again just before step 3.**
- [ ] Alias tables generated from today's ingress files and reviewed; devops has the handoff.
- [ ] The compatibility gate (Task 28, design §11.1) passed in stg: required before prod step 3.
- [ ] Rollback steps below read by the people on call.

## Switch-over

1. **Deploy** blocks-os-net-react: Api up, all nine workers at 0 replicas. (gitops files are in `deploy/gitops/`.)
2. **SES alias first. (devops)** On the mailbox host add `/SesEvents/Receive` to `/logic/SesEvents/Receive`
   (SNS subscription unchanged). Send a test SES event and confirm it reaches the new Api, so no event is lost when
   MailBoxSyncService stops in step 4.
3. **Gateway window.**
   - **3a. Prefix rules on the os host. (devops)** Before anything is retargeted, add rules on the os host ingress for
     `/api/os/`, `/api/data/`, `/api/logic/`, `/api/localization/` and `/api/monitor/`, each pointing at
     `blocks-os-net-react-api`; everything else on the os host still goes to the old os service. Then call one route
     per area on the os host (a cheap authenticated or anonymous GET such as `/api/<area>/...` from the snapshot, or
     `/ping` through the prefix) and confirm each answers from the new Api.
   - **3b. Only then. (devops)** Retarget the gateway: `api.domain.com/<area>/v4/*` to the os host's `/api/<area>/*`.
     Add the `/api/*` alias tables to the old data, logic, localization and monitor hosts (Host header kept, WebSocket
     allowed). A per-host table wins over any "forward `/api/*` unchanged" rule for that host. Alias ingresses keep at
     least the old host's annotations (body size, timeouts, buffering).
   - **3c. Monitor heartbeat on one side only. (devops)** The old monitor learns of pings in-process, the new one only
     through Redis; if both run their heartbeat checker, each raises false "No ping" incidents that the other side's pings
     resolve and then raise again. At the same moment the monitor ping URL moves to the new service (the monitor host's
     alias and the console redirect), scale the **old monitor Api to 0 (or switch its health loop off)**, and redirect
     the monitor console host to the new console. Do this before, or together with, starting the new Monitor.Worker in
     step 4; never leave both checkers running.
4. **Workers.** Stop all nine old workers and MailBoxSyncService. Stop the old scheduler fully first and **check it**
   before starting any new worker: (1) the old scheduler deployment has 0 replicas and no pod, for example
   `kubectl -n <ns> get pods -l app=<old-scheduler>` prints nothing and `kubectl get deploy <old-scheduler>` shows
   0/0; (2) its queue `blcoks_logic_scheduler_job_registry_listener` has 0 consumers in the broker (Service Bus: the
   subscription's active-consumer view or the portal; RabbitMQ: `rabbitmqctl list_consumers`). Only then start the new
   workers (the new scheduler included). **(devops)** Point the os host's ingress at blocks-os-net-react (apply the
   os-host ingress settings from the handoff); the old os Api pod stops here (no parallel run for os).
5. **Old Api pods stay.** The old data, logic, localization Api pods keep serving their old consoles (their `/api` is
   aliased) until the team decides to shut them down. Do not stop them now. (The old monitor Api is already at 0, step 3c.)
6. **Old deploys off.** Disable the old repos' automatic deploys (manual, per the team).
7. **When the team decides** to shut the old services down:
   - stop the old pods first, **then** set `DISABLE_OLD_SERVICES=true` and run `health-ping-rows.js` with `APPLY=true`
     (old health rows off, not deleted; each is named in the output). Never before the pods are down: a disabled row
     while its pod still runs hides a real outage;
   - run `SecretsMerge check` again **before** the old Api pods stop (secret changes made to the old documents while
     they ran must be in the new one);
   - **(devops)** redirect the old console hosts: `/app/*` to `<os host>/app/go/<area>/*`; stop the old Api pods;
   - keep the aliases. The permanent ones (paths outside systems store) must never be removed: logic webhooks
     (`/api/Workflow/Webhook*`), data zip download (`/api/objects/download-zip`), localization UILM files and
     `/api/Language/Gets`, `/api/Module/Gets`, monitor `/api/Health/Ping/{id}`, `/ping`, SES. Function and proxy URLs go
     through the gateway (`/logic/v4/fn`, `/logic/v4/proxy`), which only retargets.

While the old services run:
- a secret changed goes to the old document and the new one (by hand, like hotfixes); keep a list of what changed
  where, for the rollback;
- changes to shared data must stay readable by the old Api pods (new indexes and the Hangfire database are additive;
  the new Api and workers also write documents and queue messages that use the same names as before, which the old
  services must keep reading: that is the reason queue, topic, collection and message names are unchanged);
- the old five secret documents are never written to by this project; removing them is a follow-up once nothing reads
  them.

## Rollback (any time before the old services are shut down)

Do these in order.

1. **(devops)** Remove the aliases. Point the os host ingress back to the old os service and remove the 3a prefix rules.
   Point the gateway back to the five old services.
2. Stop the new workers (all nine). **Stop the new Monitor.Worker before the old monitor comes back** (one heartbeat
   checker only, see step 3c).
3. Start the old workers, the old scheduler last (after checking nothing else consumes its queue). Start the old os Api
   pod; restart the old Api pods. **Scale the old monitor Api back up** and **remove the monitor console redirect**.
4. **SES:** start MailBoxSyncService (old) **before** removing the SES alias from the mailbox host, so no SES event arrives
   with nobody listening; then remove the alias.
5. **Secrets:** any secret changed only in `blocks-secret-os-net-react` since switch-over (the list kept above) is copied
   back into the old document(s) by hand; the old documents were never written to by the new service.
6. **Health rows:** if `DISABLE_OLD_SERVICES` was run, run `health-ping-rows.js` with `ENABLE_OLD_SERVICES=true` and
   `APPLY=true`. Set the new row to `HealthCheckEnabled=false` if its alerts are unwanted.
7. Data, queues, Redis keys and permission strings keep their names, so nothing is migrated back. The allow-list twins,
   the health row and the added permission rows stay: the old services ignore them. Messages the new workers handled
   are gone from the queues, and documents they wrote are in the shared collections where the old services read them;
   check any scheduled work that ran on the new side once (jobs are not repeated by the old scheduler automatically).

## After switch-over

- Hotfixes go to blocks-os-net-react only (`docs/hotfix-log.md`).
- Follow-ups for the team: remove the five old secret documents; optional clean-up of `MonitorConfigurations` ping URLs,
  workflow nodes' `ApiBaseUrl`, vault `AllowedCorsOrigins`; remove non-permanent aliases when no caller remains.
