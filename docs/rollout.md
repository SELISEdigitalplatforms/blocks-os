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
| `tools/env-setup/reverse.js` | the exact undo of an apply run, from its `CHANGE` lines (`CHANGES_FILE`) | mongosh |
| `tools/alias-table` | per old host alias table from today's ingress files | `dotnet run` |

All mongosh scripts:

    read -rs -p "ROOT_MONGO_URI: " ROOT_MONGO_URI && export ROOT_MONGO_URI    # or: export ROOT_MONGO_URI="$(cat /run/secrets/<name>)"
    export ROOT_DB=<root database> SNAPSHOT_DIR=server/tests/Api.Tests/Parity/snapshot
    mongosh --nodb --quiet --file tools/env-setup/preflight.js

Read the connection string from a prompt or a secret file, never write it as `ROOT_MONGO_URI=mongodb://user:pass@... cmd`
on the command line: that puts the credentials in the shell history and in the process list (`ps`) for anyone on the machine.

- **Dry run by default.** A script writes only with `APPLY=true`, and then also needs `EXPECTED_DB=<the root database
  you mean to change>` and `EXPECTED_HOST=<a host of ROOT_MONGO_URI>`; a value that does not match is refused. The
  database name alone cannot tell dev from stg from prod (the same name may exist on each); the host does. Always do a
  dry run first and read it.
- Every change is printed as a `CHANGE {json}` line (`applied` true or false): twin added, row inserted (with `_id`),
  health row switched on or off (by `ServiceName`). Keep the output of each environment with the change: `reverse.js` reads
  those lines (`CHANGES_FILE=<file>`) and undoes exactly them: removes the twins added, deletes the permission rows
  inserted (by database and `_id`), deletes the inserted health row, and re-enables exactly the health rows that were
  switched off. It is a dry run by default too. `ENABLE_OLD_SERVICES=true` is the blunt version (all five old rows on);
  `reverse.js` is the exact one.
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
- [ ] The database user of the secret's `DatabaseConnectionString` may create and write `blocks_logic_scheduler`
      (Hangfire's database, created on the scheduler worker's first start; `docs/devops-handoff.md`, Scheduler.Worker).
- [ ] `preflight.js` prints `preflight clean` (exit 0). **Run it again just before step 3.**
- [ ] Alias tables generated from today's ingress files and reviewed; devops has the handoff.
- [ ] The compatibility gate (Task 28, design §11.1) passed in stg: required before prod step 3.
- [ ] Old logic Api heartbeat checker: the step-3c hotfix is deployed to the old logic repo (logged in
      `docs/hotfix-log.md`), or the team has decided to keep it until step 7.2.
- [ ] Rollback steps below read by the people on call.

## Switch-over

1. **Deploy** blocks-os-net-react: Api up, all nine workers at 0 replicas. (gitops files are in `deploy/gitops/`.)
2. **SES alias first. (devops)** On the mailbox host add `/SesEvents/Receive` to `/logic/SesEvents/Receive`
   (SNS subscription unchanged). Send a test SES event and confirm it reaches the new Api, so no event is lost when
   MailBoxSyncService stops in step 4.
3. **Gateway window.**
   - **3a. Prefix rules on the os host. (devops)** Before anything is retargeted, add rules on the os host ingress for
     `/api/os/`, `/api/data/`, `/api/logic/`, `/api/localization/` and `/api/monitor/`, each pointing at
     `blocks-os-net-react-api`; everything else on the os host still goes to the old os service. Then call one real route
     per area on the os host and confirm each is answered by the new Api (a 200, or a 401/403 for an authenticated route;
     a 404 or the old console HTML means the rule is wrong):

     | Area | Route (from the endpoint snapshot) |
     |---|---|
     | os | `GET /api/os/Version` (anonymous) |
     | data | `GET /api/data/gateway-options` (needs a token) |
     | logic | `GET /api/logic/Health/Ping/<any id>` (anonymous) |
     | localization | `GET /api/localization/Module/Gets` (anonymous) |
     | monitor | `GET /api/monitor/Health/Ping/<any id>` (anonymous) |

   - **3b. Only then. (devops)** Retarget the gateway: `api.domain.com/<area>/v4/*` to the os host's `/api/<area>/*`.
     Add the `/api/*` alias tables to the old data, logic, localization and monitor hosts (Host header kept, WebSocket
     allowed). A per-host table wins over any "forward `/api/*` unchanged" rule for that host. Alias ingresses keep at
     least the old host's annotations (body size, timeouts, buffering).
   - **3c. Monitor checks on one side only. (devops)** Every monitor check must run in exactly one place. Today the old
     monitor **Api** runs a heartbeat checker, and the old monitor **worker** (`blocks-monitor-worker`) runs the outbound
     monitor scheduler (`MonitorSchedulerBackgroundWorker`, it pings every outbound monitor), a heartbeat checker
     (`HealthCheckBackgroundWorker`) and the monitor config-update consumer. The new Monitor.Worker runs the scheduler and
     the heartbeat checker under one Redis lease. The old checkers learn of pings in-process, the new one only through
     Redis: if both sides run, every outbound monitor is pinged twice, and each side raises false "No ping" incidents
     (with alert mails) that the other side's pings resolve and then raise again. So, at the same moment the monitor ping
     URL moves to the new service (the monitor host's alias and the console redirect):
     1. scale the **old monitor Api to 0** and the **old monitor worker to 0** (both; the worker is not left for step 4),
        and check that neither has a pod (`kubectl -n <ns> get pods -l app=<old-monitor-api>` and
        `-l app=<old-monitor-worker>` print nothing);
     2. redirect the monitor console host to the new console;
     3. **start the new Monitor.Worker at once** (it is the first new worker; the others wait for step 4). Between 1 and 3
        no monitor is checked at all, so do them back to back.

     Never leave both sides running. **Old logic Api pods:** they also run a heartbeat checker. Their package
     `SeliseBlocks.MonitorDriver.OS` 4.1.0 registers it: `RegisterBlocksObservabilityServices()` (old logic
     `Api/Program.cs`) calls `Alert.DomainService.ServiceRegistry.AddApplicationServices`, which adds the hosted service
     `HealthCheckBackgroundWorker` (checked in the 4.1.0 binaries). It loads every active monitor from Mongo, has no
     setting that turns it off, and never receives a ping (pings go to the monitor host), so it raises false "No ping"
     incidents today already (design §3.5). It keeps doing so while step 5 keeps those pods running. To stop it, deploy
     this hotfix to the old logic repo **before step 3** and log it in `docs/hotfix-log.md`; logic's monitor read routes
     do not use the hosted service:

         services.RegisterBlocksObservabilityServices();
         // Heartbeat checks run only in the monitor service (blocks-os-net-react rollout step 3c).
         var checker = services.FirstOrDefault(d => d.ServiceType == typeof(IHostedService)
             && d.ImplementationType == typeof(DomainService.Health.Services.HealthCheckBackgroundWorker));
         if (checker is not null) services.Remove(checker);

     If the team does not deploy it, the old logic pods stay a pre-existing source of false "No ping" incidents until
     step 7.2 stops them (`docs/compatibility.md`, "Known pre-existing behaviour").
   Between 3b and step 4 the new Api publishes and the old workers consume. The message names and bodies are unchanged
   (`Workers.Tests/ReverseMessageCompatTests` checks that every member of each cut-off message type is still sent, with
   the same JSON kind), but keep this window short: go on to step 4 the same day.
4. **Workers.** Stop the old workers that still run (all but the old monitor worker, which stopped in 3c) and
   MailBoxSyncService. Stop the old scheduler fully first and **check it**
   before starting any new worker: (1) the old scheduler deployment has 0 replicas and no pod, for example
   `kubectl -n <ns> get pods -l app=<old-scheduler>` prints nothing and `kubectl get deploy <old-scheduler>` shows
   0/0; (2) its queue `blcoks_logic_scheduler_job_registry_listener` has 0 consumers in the broker (Service Bus: the
   subscription's active-consumer view or the portal; RabbitMQ: `rabbitmqctl list_consumers`). Only then start the other new
   workers (the new scheduler included; Monitor.Worker already runs, 3c). **(devops)** Point the os host's ingress at blocks-os-net-react (apply the
   os-host ingress settings from the handoff); the old os Api pod stops here (no parallel run for os).
5. **Old Api pods stay.** The old data, logic, localization Api pods keep serving their old consoles (their `/api` is
   aliased) until the team decides to shut them down. Do not stop them now. (The old monitor Api and worker are already at 0, step 3c.)
6. **Old deploys off.** Disable the old repos' automatic deploys (manual, per the team).
7. **When the team decides** to shut the old services down, in this order:
   1. run `SecretsMerge check` **before** the old pods stop (secret changes made to the old documents while they ran must
      be in the new one);
   2. stop the old Api pods **(devops)**, and redirect the old console hosts: `/app/*` to `<os host>/app/go/<area>/*`;
   3. only after the pods are down, set `DISABLE_OLD_SERVICES=true` and run `health-ping-rows.js` with `APPLY=true` (old
      health rows off, not deleted; each is named in the output; keep the output for `reverse.js`). A row switched off
      while its pod still runs hides a real outage;
   4. keep the aliases. The permanent ones (paths outside systems store) must never be removed: logic webhooks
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

The rule: bring the old services up and check they answer **before** any ingress or gateway rule is switched back, so
no path is ever left without an owner. Do these in order.

1. **Start the old services, with the aliases still in place.**
   - Stop the new workers except the new Monitor.Worker (step 2 stops it); stop the new scheduler first.
   - Start the old workers except the old monitor worker (step 2), the old scheduler last (after checking nothing else consumes its queue).
   - **Start MailBoxSyncService (old).** The SES alias on the mailbox host stays until step 4.
   - Start the old os Api pod; restart the old data, logic and localization Api pods.
2. **Monitor, in this order:** stop the new Monitor.Worker and check it has no pod, **then** scale the old monitor Api and
   the old monitor worker back up (both were stopped in step 3c; one scheduler and one set of heartbeat checkers only, as
   before switch-over). Do not remove the monitor console redirect yet. The old logic Api pods keep the 3c hotfix, if it
   was deployed: the old monitor services check heartbeats, as they did before.
3. **Verify the old services answer** before any switch: call one real route on each old service **by its own pod or
   service address** (not through the ingress that still points at the new one): the old os Api, and the old data, logic,
   localization and monitor Apis (for example `/ping`, plus `GET /api/Version` on os), and confirm MailBoxSyncService is
   running. Stop here if any does not answer.
4. **Switch back. (devops)** Point the public gateway back to the five old hosts first and **verify** one gateway route per
   area. Only after that, point the os host ingress back to the old os service and remove the step-3a per-area prefix
   rules (otherwise the gateway still sends `<area>/v4/*` to the os host, which no longer serves `/api/<area>/*`), and
   **verify** that the os host answers from the old os (`GET /api/Version`). Then remove the alias tables from the old
   hosts and remove the monitor console redirect. **Remove the SES alias last** (after MailBoxSyncService is running, step 1), and send a test
   SES event to confirm it still arrives.
5. **Secrets:** any secret changed only in `blocks-secret-os-net-react` since switch-over (the list kept above) is copied
   back into the old document(s) by hand; the old documents were never written to by the new service.
6. **Health rows:** if `DISABLE_OLD_SERVICES` was run, undo exactly that with `reverse.js` on the saved output (or
   `ENABLE_OLD_SERVICES=true` for all five old rows), with `APPLY=true`. Set the new row to `HealthCheckEnabled=false` if
   its alerts are unwanted.
7. Data, queues, Redis keys and permission strings keep their names, so nothing is migrated back. The allow-list twins,
   the health row and the added permission rows stay (or `reverse.js` removes them from the saved output): the old
   services ignore them. Messages the new workers handled are gone from the queues, and documents they wrote are in the
   shared collections where the old services read them; check any scheduled work that ran on the new side once (jobs
   are not repeated by the old scheduler automatically).

## After switch-over

- Hotfixes go to blocks-os-net-react only (`docs/hotfix-log.md`).
- Follow-ups for the team: remove the five old secret documents; optional clean-up of `MonitorConfigurations` ping URLs,
  workflow nodes' `ApiBaseUrl`, vault `AllowedCorsOrigins`; remove non-permanent aliases when no caller remains.
- IAM's `TenantPermissionPropagator` writes `Type` and `PermissionSeverity` as strings, while its typed queries filter on
  ints. `localization-permissions.js` writes the ints Genesis reads; settle in IAM which form is right.
- Confirm the root tenant's `DBName` per environment (the scripts work from `Tenants`, including the root tenant, on the
  root's server).
- Only organisation `default` permission rows are seeded; tenants with other organisations get no
  `blocks-localization::*` rows for them.
