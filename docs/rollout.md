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

## Database setup

Two mongosh scripts, run by someone with database access. The scripts are internal and not in this repository: get them from the
maintainers and put them in `db-scripts/` at the repository root (git-ignored). Details and the seed
file formats are in their `db-scripts/README.md`.

| Script | What |
|---|---|
| `db-scripts/seed-root.js` | the root database: `AllowedApis` entries, health-ping rows (and, later, `healthChecksOff`), managed services, and the secret document `blocks-secret-os-net-react`, merged inside the database from the five old ones |
| `db-scripts/seed-tenant-permissions.js` | inserts the missing permission rows into every tenant (insert only) |

The seed files are prepared per environment from exports of the root collections (`IdentityConfigurations`,
`BlocksServicesHealthConfigurations`, `BlocksManagedServices`) and kept in `db-scripts/seed/`, which git ignores. They
are never committed. **Connection strings go in environment variables only, never in a command line, an argument or a
file**: the scripts run as `mongosh --nodb --file <script>` and open `ROOT_MONGO_URI`/`ROOT_DB` themselves.

    read -rs -p "ROOT_MONGO_URI: " ROOT_MONGO_URI && export ROOT_MONGO_URI    # or: export ROOT_MONGO_URI="$(cat /run/secrets/<name>)"
    export ROOT_DB=<root database> SEED_FILE=db-scripts/seed/<env>-root.json
    mongosh --nodb --quiet --file db-scripts/seed-root.js

Read the connection string from a prompt or a secret file, never write it as `ROOT_MONGO_URI=mongodb://user:pass@... cmd`
on the command line: that puts the credentials in the shell history and in the process list (`ps`) for anyone on the machine.

- **Dry run by default.** A script writes only with `APPLY=true`, and then also needs `EXPECTED_DB=<the root database
  you mean to change>` and `EXPECTED_HOST=<a host of ROOT_MONGO_URI>`; a value that does not match is refused. The
  database name alone cannot tell dev from stg from prod (the same name may exist on each); the host does. Always do a
  dry run first and read it.
- Each item is printed on one line (`would add`, `added`, `already there`, `refused`, ...) followed by a totals line; any
  refusal exits 1. A second run reports everything as `already there`. Keep the output of each apply run in
  `db-scripts/output/` (ignored by git): it names every row and entry that was added or switched off.
- Everything the scripts add is additive and the old services ignore it, so there is no undo script. To take something
  back, remove it by hand by the names the saved output lists.
- `seed-tenant-permissions.js` only inserts. It never edits an existing row (roles, archived flags and edited
  descriptions stay) and it refuses tenants on another cluster unless `SKIP_TENANTS=<ids>` lists them (run it against
  that cluster instead).

## Preconditions (checklist, per environment; all ticked before step 1)

- [ ] All build-out steps of design §6.1 done and deployed to this environment; tests and endpoint parity green.
- [ ] `seed-root.js` applied in this environment (exit 0): the secret document `blocks-secret-os-net-react` written, the
      `api/<area>/` entries of the seed file in `IdentityConfigurations.AllowedApis` (old entries kept; there is exactly
      one `IdentityConfigurations` document), the health-ping row for `blocks-os-net-react` added.
- [ ] Tenant permissions seeded (`seed-tenant-permissions.js`, exit 0); tenants on other clusters done there or listed.
- [ ] **OIDC redirect URI checked:** the new console's exact redirect URI (os host, the console's callback path, as the
      built console sends it) is registered on the os OIDC client (`BLOCKS_OS_CLIENT_ID`). Confirm in the IAM client
      configuration, not by assuming the old os callback is the same.
- [ ] **LMT managed-service registration** (design §10.3): if the Api ships logs over the bus
      (`ServiceBusConnectionString` set), `blocks-os-net-react` is registered in `BlocksManagedServices` (topic
      `lmt-blocks-os-net-react`) through os's RegisterService flow. Skip when it is not set.
- [ ] `BLOCKS_VAULT_TYPE` on the Api and both workers is set as it is today.
- [ ] In-cluster callers inventoried and every k8s-name caller repointed (`docs/in-cluster-callers.md`, section 2 filled).
- [ ] `UserRateLimitPerSecond` on the Api set to the sum of today's five services' values, and checked against the data
      gateway's traffic: signed-in gateway calls (GraphQL, REST, batch) count against it too. Settings:
      `docs/devops-handoff.md`, "Data gateway rate limit".
- [ ] The database user of the secret's `DatabaseConnectionString` may create and write `blocks_logic_scheduler`
      (Hangfire's database, created on the worker's first start with the scheduler part; `docs/devops-handoff.md`, scheduler part).
- [ ] A dry run of both scripts changes nothing: `seed-root.js` ends with `0 would change, ... 0 refused` (the secret
      document `already there (matches a fresh merge)`) and `seed-tenant-permissions.js` with `0 rows would be added`.
      Read-only, in the root database: `KeyValueStores` has the entry `actions`, and `LmtArchiveRestoreConfigurations`
      has a document (Api startup fails without it). **Do the dry runs again just before step 3.**
- [ ] Alias tables for the old hosts written from the route tables in `docs/devops-handoff.md`, checked against today's
      ingress files and reviewed; devops has the handoff.
- [ ] Compatibility checked by testing in dev and stg (design §11.1, `docs/compatibility.md`): required before prod step 3.
- [ ] Old logic Api heartbeat checker: the hotfix below is deployed to the old logic repo (logged in
      `docs/hotfix-log.md`), or the team has decided to keep the checker until step 7.2.

    **Old logic Api heartbeat checker.** The old logic Api pods run a heartbeat checker too: their package
    `SeliseBlocks.MonitorDriver.OS` 4.1.0 registers it (`RegisterBlocksObservabilityServices()` in the old logic
    `Api/Program.cs` calls `Alert.DomainService.ServiceRegistry.AddApplicationServices`, which adds the hosted service
    `HealthCheckBackgroundWorker`; checked in the 4.1.0 binaries). It loads every active monitor from Mongo, has no setting
    that turns it off, and never receives a ping (pings go to the monitor host), so it raises false "No ping" incidents
    today already (design §3.5), and keeps doing so while step 5 keeps those pods running. Deploy this hotfix to the old
    logic repo **before step 1** and log it in `docs/hotfix-log.md` (logic's monitor read routes do not use the hosted
    service):

        services.RegisterBlocksObservabilityServices();
        // Heartbeat checks run only in the monitor service (blocks-os-net-react rollout).
        var checker = services.FirstOrDefault(d => d.ServiceType == typeof(IHostedService)
            && d.ImplementationType == typeof(DomainService.Health.Services.HealthCheckBackgroundWorker));
        if (checker is not null) services.Remove(checker);

    If the team decides not to deploy it, the old logic pods stay a pre-existing source of false "No ping" incidents until
    step 7.2 stops them (`docs/compatibility.md`, "Known pre-existing behaviour").

- [ ] **Heartbeat ping URLs known:** devops reads the monitor's `AlertServiceUrl` per environment (the host the
      handed-out ping URLs `{AlertServiceUrl}/{id}` use) and today's os ingress for an `/api/Health` rule, and notes
      them for 3c. Every ping path form in the 3b table is moved in 3c and back in rollback step 2 whatever the answer;
      the note says which ones carry traffic.
- [ ] **Worker health rows seeded before 3c:** `blocks-os-net-react-worker` and `blocks-os-net-react-lmt-worker` rows in
      `BlocksServicesHealthConfigurations`, each copied from this environment's `blocks-data-worker` row with a new
      `ServiceName` and `ItemId` (`db-scripts/README.md`, "Worker health rows"). 3c starts the worker.
- [ ] **LMT managed-service registration for both worker names:** if logs go over the bus (`ServiceBusConnectionString`
      set), `blocks-os-net-react-worker` and `blocks-os-net-react-lmt-worker` are registered in `BlocksManagedServices`
      (topics `lmt-blocks-os-net-react-worker`, `lmt-blocks-os-net-react-lmt-worker`), as for the Api above. Skip when it
      is not set.
- [ ] **No per-area Identifier keys for os or logic (read-only):** the merged worker gives logic's Identifier services
      os's view (`WorkerComposition.SharedServiceOwners`): an `Areas:Logic:*` value for one of them would no longer be
      read, and an `Areas:Os:*` value would now apply to logic too. Check
      that `blocks-secret-os-net-react` has no `Areas:Os:*` or `Areas:Logic:*` key for an Identifier setting
      (`KbtclIdentifier`, `IamDomain`, `IamCookieDomain`, `RootTenantId`, `NotificationServiceUrl`, `FrontendRuntime:*`,
      `InvitationLifetimeInMinutes`, the LMT Azure settings). Key names only, in the root database:

          const d = db.KeyValueStores.findOne({ Key: "blocks-secret-os-net-react" });
          ["Os", "Logic"].forEach(a => print(a, Object.keys(((d.Value || {}).Areas || {})[a] || {})));

      If one is listed, decide with the team before step 4 (move it to the top level, or keep os's value).
- [ ] **Genesis 4.6.5 behaviour in dev (Api and workers):** the merged worker needs 4.6.5 (`MessageContext.Queue`), and
      one version per package moves every host to it. Besides the source queue it changes, for the Api: an access token
      issued before IAM took access away, disabled the organization or switched the session's organization is refused
      with 401 `access_changed` (the client refreshes); a tenant with no database routing gets 403
      `tenant_database_unavailable` from the quota check instead of a 500; a Mongo connection error on a request the
      client abandoned is a 499, not a 500; a Redis failure on the JWT certificate cache falls back to loading the
      certificate; data gateway nested list filters. In dev, sign in, switch organization once and use the console, and
      watch Rollbar for new 401/403s before step 3b.
- [ ] Rollback steps below read by the people on call.

## Switch-over

1. **Deploy** blocks-os-net-react: Api up, the two workers (`blocks-os-net-react-worker`, `blocks-os-net-react-lmt-worker`) at 0 replicas. (values files in `l0-yml-argo-helm`, both added before the merge; rules in `docs/devops-handoff.md`, "Worker hosts: two instead of nine".)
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

   - **3b. Only then. (devops)** Retarget the gateway for **os, data, logic and localization**: `api.domain.com/<area>/v4/*`
     to the os host's `/api/<area>/*`. Add the `/api/*` alias tables to the old data, logic and localization hosts
     (Host header kept, WebSocket allowed). A per-host table wins over any "forward `/api/*` unchanged" rule for that
     host. Alias ingresses keep at least the old host's annotations (body size, timeouts, buffering). **Leave monitor
     out**: `monitor/v4/*` and the monitor host keep pointing at the old monitor until 3c, because the heartbeat pings
     arrive there. **Hold every other heartbeat ping path on the old side too:** the gateway retarget of `os/v4/*`,
     `data/v4/*`, `logic/v4/*` and `localization/v4/*` gets the exception `<area>/v4/Health/Ping*` (still to the old
     host, as today), and the alias tables' `step: 3c` rules (`/api/Health/Ping` on the data, logic and localization
     hosts) are added pointing at the host's old backend. Otherwise the Api's gateway fallback would already send those
     pings to monitor's heartbeat store, where no checker runs yet. All ping path forms and when each moves:

     | Ping path form | Where it goes until 3c | 3c.1 (forward) | Rollback 2.3 |
     |---|---|---|---|
     | gateway `monitor/v4/Health/Ping*` | old monitor host (as today) | os host `/api/monitor/Health/Ping*` | old monitor host |
     | gateway `os/v4/`, `data/v4/`, `logic/v4/`, `localization/v4/Health/Ping*` | **held** on the old host, as today (an exception to 3b's retarget of that prefix) | os host `/api/<area>/Health/Ping*` (the Api's fallback sends it to monitor; logic serves its own copy, which writes to the same heartbeat store) | data, logic, localization: the old host again; `os/v4/Health/Ping*`: pointed at the old target noted in the precondition (`AlertServiceUrl` / the os-ingress `/api/Health` rule), not removed, until rollback step 4 (the `os/v4/` prefix still points at the new Api until then) |
     | `/api/Health/Ping*` on the monitor host | old monitor (as today) | monitor host alias table (step `3c`) | old monitor |
     | `/api/Health/Ping*` on the data, logic and localization hosts | **held** on the host's old backend: their alias tables list it as a `step: 3c` rule, added in 3b pointing at the old backend (it is longer than `/api`, so the blanket rule cannot take it) | the rule's target from the table | the old backend again |
     | `/api/Health/Ping*` on the os host (the monitor hands out `{AlertServiceUrl}/{id}`, which may be the os host, `docs/in-cluster-callers.md`) | whatever the os ingress does today (3a adds only `/api/<area>/` prefixes) | a rule `/api/Health/Ping` on the os host to `blocks-os-net-react-api`, same path (the legacy rewrite sends it to monitor) | the rule stays and is pointed at the old target noted in the precondition (`AlertServiceUrl` / the os-ingress `/api/Health` rule), until rollback step 4 (forward step 4 points the whole os host at the new Api, so removing the rule would leave these pings there) |

   - **3c. Monitor in one step: pings and checker move together. (devops)** The heartbeat checker must always run on the
     side that receives the pings, and only there. Today the old monitor **Api** runs a heartbeat checker, and the old
     monitor **worker** (`blocks-monitor-worker`) runs the outbound monitor scheduler (`MonitorSchedulerBackgroundWorker`,
     it pings every outbound monitor), a heartbeat checker (`HealthCheckBackgroundWorker`) and the monitor config-update
     consumer. The new worker's monitor part runs the scheduler and the heartbeat checker under one Redis lease; here the worker runs with `Worker__Modules=monitor`, so only that part starts. The old checkers
     learn of pings in-process, the new one only through Redis. A checker that runs where the pings do not arrive raises a
     false "No ping" incident (with alert mails) for every heartbeat monitor, and two running sides also ping every
     outbound monitor twice.

     **The time bound is the shortest grace period G of the active heartbeat monitors**, not interval plus grace. A
     client pings every interval I; a checker's deadline for a monitor is its last ping (or its own start) plus I plus
     the monitor's grace. When the pings move away from a running checker, its last ping was at most I ago, so its
     deadline is at most G away: if it still runs G later, it raises a false "No ping" (with alert mails). Read G just
     before 3c, read-only, in the root database:

         db.MonitorConfigurations.aggregate([{ $match: { IsActive: true, MonitorConfigurationType: 1 } },
           { $group: { _id: null, monitors: { $sum: 1 }, shortestGrace: { $min: "$GracePeriodInSeconds" } } }])

     Grace has no lower bound, and a gateway change plus `kubectl scale` takes minutes. Choose the order by G:

     **Route first (no ping is lost), only when 3c.1 to 3c.2 surely takes less than G:**
     1. move **every** ping path of the table in 3b to the new Api at once: retarget the gateway for monitor
        (`monitor/v4/*` to the os host's `/api/monitor/*`) and drop the `<area>/v4/Health/Ping*` exceptions (to
        `/api/<area>/Health/Ping*` on the os host), apply the monitor host's alias table and point the other hosts'
        `step: 3c` rules at their targets, add the os host's `/api/Health/Ping` rule, and redirect the monitor console
        host to the new console: pings now land in the new Api (Redis), and the old checkers still run;
     2. scale the **old monitor Api to 0** and the **old monitor worker to 0** (both), and check that neither has a pod
        (`kubectl -n <ns> get pods -l app=<old-monitor-api>` and `-l app=<old-monitor-worker>` print nothing);
     3. **switch off the old monitor worker's health row** (`blocks-monitor-worker` in `healthChecksOff`, `db-scripts/README.md`)
        right after 3c.2 confirms it has no pod, so it raises no "No ping" incident between now and step 4; then
        **start the new worker with `Worker__Modules=monitor`** (only its monitor part runs; the other parts wait for step 4). It reads the pings that
        arrived since 3c.1 from Redis and counts from its start.

     **Checkers first (no false incident), whenever G is shorter than the switch takes:** do 3c.2 (stop both old monitor
     deployments, check no pod) and **switch off `blocks-monitor-worker`'s health row right after 3c.2** confirms it has
     no pod, then 3c.1 (move the routes), then 3c.3 (start the worker with `Worker__Modules=monitor`). No checker runs while
     the pings move, and the new checker counts from its start, so no "No ping" is raised. The cost: heartbeat pings
     sent between 3c.2 and 3c.1 fail (the old monitor has no pod), so announce to the monitor users that pings may fail
     for those minutes; the clients' next pings succeed.

     Either way, at no time do two checkers or two schedulers run. If devops cannot retarget monitor separately from the
     other areas, do 3b and 3c in one change window with the checkers-first order (3c.2 right before the 3b change, which
     then includes 3c.1, and 3c.3 right after).
   Between 3b and step 4 the new Api publishes and the old workers consume. The message names and bodies are unchanged
   (`Workers.Tests/ReverseMessageCompatTests` checks that every member of each cut-off message type is still sent, with
   the same JSON kind), but keep this window short: go on to step 4 the same day.
4. **Workers.** Stop the old workers that still run (all but the old monitor worker, which stopped in 3c) and
   MailBoxSyncService. Switch off the other old workers' health rows (`healthChecksOff`; `blocks-monitor-worker` was
   switched off in 3c) in the same step, once their pods are down, so they raise no "No ping" incidents (`db-scripts/README.md`; keep the output). On Azure Service Bus nothing is
   created, deleted or purged: the old and new workers share the topic subscriptions (`<topic>_sub_`, handoff "Azure
   Service Bus: topic subscriptions"). Stop the old scheduler fully first and **check it**
   before starting any new worker: (1) the old scheduler deployment has 0 replicas and no pod, for example
   `kubectl -n <ns> get pods -l app=<old-scheduler>` prints nothing and `kubectl get deploy <old-scheduler>` shows
   0/0; (2) its queue `blcoks_logic_scheduler_job_registry_listener` has 0 consumers in the broker (Service Bus: the
   subscription's active-consumer view or the portal; RabbitMQ: `rabbitmqctl list_consumers`). Only then **remove
   `Worker__Modules`** from the worker (restart it) so every part runs, the scheduler included (the monitor part has run
   since 3c), and start the LMT worker. **(devops)** Point the os host's ingress at blocks-os-net-react (apply the
   os-host ingress settings from the handoff); the old os Api pod stops here (no parallel run for os).
5. **Old Api pods stay.** The old data, logic, localization Api pods keep serving their old consoles (their `/api` is
   aliased) until the team decides to shut them down. Do not stop them now. (The old monitor Api and worker are already at 0, step 3c.)
6. **Old deploys off.** Disable the old repos' automatic deploys (manual, per the team).
7. **When the team decides** to shut the old services down, in this order:
   1. run `seed-root.js` (a dry run) **before** the old pods stop: it compares the secret document with a fresh merge of
      the old ones and names every key that drifted. Secret changes made to the old documents while they ran must be in
      the new one: copy them by hand, or run it with `REPLACE_SECRET_DOCUMENT=true` and `APPLY=true` (keys left to a
      person, the manual ones, are kept);
   2. stop the old Api pods **(devops)**, and redirect the old console hosts: `/app/*` to `<os host>/app/go/<area>/*`;
   3. only after the pods are down, list the old services in the seed file's `healthChecksOff` (`blocks-os`,
      `blocks-data`, `blocks-logic`, `blocks-localization`, `blocks-monitor-api`) and run `seed-root.js` with `APPLY=true`
      (old health rows off, not deleted; each is named in the output; keep it in `db-scripts/output/`). A row switched
      off while its pod still runs hides a real outage;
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
   - Set `Worker__Modules=monitor` on the new worker (restart it) before stopping it, so only its monitor part runs and the scheduler stops first; stop the LMT worker. Step 2 stops the worker itself.
   - Switch the other old workers' health rows back on (see "Health rows" below); `blocks-monitor-worker`'s goes back on with its restart in step 2.
   - On Azure Service Bus nothing is purged: the old os worker reads the same subscription the new worker consumed (`blocks_migration_topic_sub_`), and what the new worker handled is gone from it.
   - Start the old workers except the old monitor worker (step 2), the old scheduler last (after checking nothing else consumes its queue).
   - **Start MailBoxSyncService (old).** The SES alias on the mailbox host stays until step 4.
   - Start the old os Api pod; restart the old data, logic and localization Api pods.
2. **Monitor in one step: pings and checker move back together.** Do these back to back, in this order:
   1. stop the new worker (still with `Worker__Modules=monitor`) and check it has no pod (no checker runs now; pings still land in the new Api);
   2. scale the old monitor Api and the old monitor worker back up (both were stopped in 3c), switch the `blocks-monitor-worker`
      health row back on (as in "Health rows" below), and check them by their own
      pod or service address (`/ping`, `GET /api/Health/Ping/<any id>`); they load the monitors and start their checkers;
   3. **(devops)** move **every** ping path back (the table in 3b, last column): `monitor/v4/*` back to the old monitor,
      the `<area>/v4/Health/Ping*` exceptions back to the old hosts, the monitor host's alias table removed, the other
      hosts' `step: 3c` rules pointed at their old backends again, the os host's `/api/Health/Ping*` rule and the `os/v4/Health/Ping*` gateway path pointed at the old target recorded in
      the precondition (`AlertServiceUrl` / the os-ingress `/api/Health` rule), not removed (the os host still points at the
      new Api until step 4), and the monitor console redirect removed: pings land in the old monitor again.

   The bound is the shortest grace G again (read it as in 3c): the old checkers start at 2.2 and count from then, but
   pings reach them only after 2.3 (the next one at most an interval later), so 2.2 to 2.3 must take less than G. If it
   cannot, use the checkers-first order: 2.1, then 2.3 (route back; pings to the old monitor fail until it runs), then
   2.2 (start the old monitor Api and worker, which count from their start and get the pings), and check them by their
   pod address right after; announce the minutes of failing pings. If something fails at 2.2, start the new
   worker (`Worker__Modules=monitor`) again and stop (in the checkers-first order, move the routes forward again first). Monitor is done
   here and is left out of steps 3 and 4. The old logic Api pods keep the hotfix, if it was deployed: the old monitor
   services check heartbeats, as they did before.
3. **Verify the old services answer** before any switch: call one real route on each old service **by its own pod or
   service address** (not through the ingress that still points at the new one): the old os Api, and the old data, logic
   and localization Apis (for example `/ping`, plus `GET /api/Version` on os; monitor was checked in step 2), and
   confirm MailBoxSyncService is running. Stop here if any does not answer.
4. **Switch back. (devops)** Point the public gateway for os, data, logic and localization back to their old hosts first
   (monitor is back since step 2) and **verify** one gateway route per area. Only after that, point the os host ingress back to the old os service and remove the step-3a per-area prefix
   rules (otherwise the gateway still sends `<area>/v4/*` to the os host, which no longer serves `/api/<area>/*`), and
   **verify** that the os host answers from the old os (`GET /api/Version`). Then drop the explicit os-host
   `/api/Health/Ping*` rule and the `os/v4/Health/Ping*` gateway path from step 2.3 (the os host and the gateway now reach
   the old os themselves) and check that a ping through the os host still reaches the old monitor. Then remove the alias tables from the old data,
   logic and localization hosts. **Remove the SES alias last** (after MailBoxSyncService is running, step 1), and send a test
   SES event to confirm it still arrives.
5. **Secrets:** any secret changed only in `blocks-secret-os-net-react` since switch-over (the list kept above) is copied
   back into the old document(s) by hand; the old documents were never written to by the new service.
6. **Health rows:** if the old rows (the Api's and the nine old workers') were switched off (`healthChecksOff`), switch exactly the rows that run's saved
   output names back on, by hand: `db.BlocksServicesHealthConfigurations.updateMany({ ServiceName: { $in: [<names>] } },
   { $set: { HealthCheckEnabled: true } })`. Set the new row to `HealthCheckEnabled=false` if its alerts are unwanted.
7. Data, queues, Redis keys and permission strings keep their names, so nothing is migrated back. The allow-list entries,
   the health row and the added permission rows stay (or are removed by hand, by the names the saved output lists): the
   old services ignore them. Messages the new workers handled are gone from the queues, and documents they wrote are in the
   shared collections where the old services read them; check any scheduled work that ran on the new side once (jobs
   are not repeated by the old scheduler automatically).

## After switch-over

- Hotfixes go to blocks-os-net-react only (`docs/hotfix-log.md`).
- Follow-ups for the team: remove the five old secret documents; optional clean-up of `MonitorConfigurations` ping URLs,
  workflow nodes' `ApiBaseUrl` (AI Agent, IAM User; Data Action ignores it), vault `AllowedCorsOrigins`; remove non-permanent aliases when no caller remains.
- IAM's `TenantPermissionPropagator` writes `Type` and `PermissionSeverity` as strings, while its typed queries filter on
  ints. `seed-tenant-permissions.js` writes the ints Genesis reads; settle in IAM which form is right.
- Confirm the root tenant's `DBName` per environment (the scripts work from `Tenants`, including the root tenant, on the
  root's server).
- The permission rows prepared so far are for organisation `default` only; tenants with other organisations get no
  `blocks-localization::*` rows for them.

## Feature rollout: schema data export (#345, permission row and worker)

`POST /api/data/schema-exchange/export-data` (the Data Gateway schema data export) is protected by a new permission,
`blocks-data::schema-exchange::export-data`. No environment has its row yet, so **the endpoint answers 403 for everyone
until the row is seeded there.** The step belongs to whoever deploys to that environment with database access, and is
done once per environment (dev, stg, prod) before the feature is used there:

1. **Read the roles.** In that environment, read the `blocks-data::schema-exchange::export-schemas` row of the
   `Permissions` collection (the schema export's permission). The new row goes to exactly the same roles.
2. **Write the row** into that environment's tenant-permissions seed file (`db-scripts/seed/<env>-tenant-permissions.json`,
   not in git; format in `db-scripts/README.md`, "Tenant permissions seed"):
   - `Resource` `"blocks-data::schema-exchange::export-data"`, `Type` `"Endpoint"`;
   - `Roles`: the roles read in step 1;
   - `OrganizationId`, `PermissionSeverity` and the other descriptive fields copied from the `export-schemas` row;
   - a new `_id`/`ItemId`, and a `Name`/`Description` that name the schema data export.
3. **Dry run, then apply** `seed-tenant-permissions.js` as `db-scripts/README.md` section 3 describes (first without
   `APPLY`, then with `APPLY=true` and the `EXPECTED_*` guards). Keep the apply output in `db-scripts/output/`.
   - If the tenants of that environment give `export-schemas` to different roles, split the run with `TENANT_IDS`, one
     seed file per group of tenants.
   - The script only inserts: a row that already exists is left as it is. A later change to the roles is made by an
     admin, not by running the script again.
4. **On dev only:** the test account of the `e2e/data` suite must hold one of those roles, or the post-merge E2E
   (`schema-data-export-220.spec.ts`) reports "blocked: permission row not seeded (Rule 8)" instead of running.

**Deploy the worker together with the Api.** The export runs as a job in the merged worker (`SchemaDataExportEvent` on
`blocks_uds_import_export_listener`, heavy-job gate `SchemaDataExport`, at most `Worker:HeavyJobs:SchemaDataExport:Max`
jobs at once per worker process, default 2). A worker without the new consumer drops the event: the user gets no file
and no notification for exports started in that window.

## Feature rollout: API Verification (#633, story #617 phase 3)

Captcha and MFA per named API. The code never writes the feature, the permissions or the catalog: **a person with
database access adds them, only by adding**, first on dev, then on stg, then on prod. Steps 2, 4 and 5 are that person's.

| # | Step | Check |
|---|---|---|
| 1 | `SeliseBlocks.Genesis.OS` 4.7.9 (blocks-genesis-net#255) is published and blocks-iam#819 is deployed in this environment | blocks-iam runs the new Genesis version |
| 2 | Add the seed below: the feature and the three endpoint entries in `project-feature-guards:blocks-os-net-react`, then the three permission rows in the root tenant, in every existing environment (`db-scripts/seed-tenant-permissions.js`, first as a dry run) and in the template for new environments. Compare before and after | Only additions; every existing feature, group and row is unchanged. The project access page lists API Verification. After the deployment the API log does not name the rule APIs as missing |
| 3 | Check that the blocks-os API has `BLOCKS_IAM_BASE_URL` for this environment, then deploy blocks-os | The API starts; the list is empty; existing calls work |
| 4 | Compare the 19 blocks-os names below with the 23 names of the blocks-iam#819 table, ignoring case | No name appears twice |
| 5 | Add the catalog under the root key `api-verification-apis` (below) | API Verification lists 19 blocks-os APIs and the 23 blocks-iam APIs |
| 6 | Check the menu and the page as an owner, a member with only `view`, a member with `view` and `save`, and a member who holds only Permissions | Change; view only; change, but not the last check off; no entry |
| 7 | On dev: with a normal test user, a working captcha and MFA, protect one API of each service (blocks-iam: `iam.user.deactivate`), call it without and with the values, repeat the last call. Run a workflow with the IAM user step against the blocks-iam API with "Background work" off, then on. Delete both rules | `403`, success, `403` for the repeated call. The workflow is refused with `background_not_allowed`, then succeeds. After deletion the calls work as before within 1 minute |

The menu entry ships with step 3. On stg and prod, deploy this only when a person is ready to do step 5 right after it.

**Feature** (one new entry in `features` of the root document `project-feature-guards:blocks-os-net-react`; copy
`group` exactly from the existing entry `captcha` and `order` from the existing entry `mfa`):

```json
{ "id": "api-verification", "label": "API Verification", "group": "<group of captcha>", "order": <order of mfa>,
  "operations": [
    { "id": "view", "label": "View settings" },
    { "id": "save", "label": "Switch checks and options on or off" },
    { "id": "delete", "label": "Switch off the last check" }
  ] }
```

**Endpoints** (three new entries in `endpoints` of the same document):

```json
"blocks-os::api-verification::view": ["api-verification::view"],
"blocks-os::api-verification::save": ["api-verification::save"],
"blocks-os::api-verification::delete": ["api-verification::delete"]
```

**Permissions** (three new rows of type `Endpoint` in `Permissions`; roles, organizations and the other fields copied
from the named row; new ID, name and description; existing rows unchanged):

| `Resource` of the new row | Same roles and organizations as |
|---|---|
| `blocks-os::api-verification::view` | `blocks-os::secret-config::get` |
| `blocks-os::api-verification::save` | `blocks-os::secret-config::save` |
| `blocks-os::api-verification::delete` | `blocks-os::secret-config::delete` |

**Catalog** (root database, `KeyValueStores`, key `api-verification-apis`, in the same document form as the key
`actions`; this is its value):

```json
{
  "apis": [
    {
      "name": "os.secret.get-value",
      "service": "blocks-os-net-react",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "os.secret.get-values",
      "service": "blocks-os-net-react",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "os.secret.set",
      "service": "blocks-os-net-react",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "os.secret.set-many",
      "service": "blocks-os-net-react",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "os.secret.update",
      "service": "blocks-os-net-react",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "os.secret.rotate",
      "service": "blocks-os-net-react",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "os.secret.delete",
      "service": "blocks-os-net-react",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "os.secret.purge",
      "service": "blocks-os-net-react",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "os.secret.update-access",
      "service": "blocks-os-net-react",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "os.object.share",
      "service": "blocks-os-net-react",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "os.object.share-many",
      "service": "blocks-os-net-react",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "os.object.grant-access",
      "service": "blocks-os-net-react",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "os.object.update-access",
      "service": "blocks-os-net-react",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "os.object.revoke-access",
      "service": "blocks-os-net-react",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "os.object.delete-from-trash",
      "service": "blocks-os-net-react",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "os.download.prepare",
      "service": "blocks-os-net-react",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "os.directory.delete",
      "service": "blocks-os-net-react",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "os.mail.send",
      "service": "blocks-os-net-react",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "os.mail.send-to-any",
      "service": "blocks-os-net-react",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "iam.user.list",
      "service": "blocks-iam",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "iam.user.create",
      "service": "blocks-iam",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "iam.user.update",
      "service": "blocks-iam",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "iam.user.activate",
      "service": "blocks-iam",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "iam.user.deactivate",
      "service": "blocks-iam",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "iam.user.import",
      "service": "blocks-iam",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "iam.user.reset-password",
      "service": "blocks-iam",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "iam.user.update-access",
      "service": "blocks-iam",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "iam.user.revoke-access",
      "service": "blocks-iam",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "iam.user.change-roles",
      "service": "blocks-iam",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "iam.account.update",
      "service": "blocks-iam",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "iam.account.change-password",
      "service": "blocks-iam",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "iam.session.revoke",
      "service": "blocks-iam",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "iam.role.update",
      "service": "blocks-iam",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "iam.role.archive",
      "service": "blocks-iam",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "iam.permission.create",
      "service": "blocks-iam",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "iam.permission.update",
      "service": "blocks-iam",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "iam.permission.archive",
      "service": "blocks-iam",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "iam.organization.create",
      "service": "blocks-iam",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "iam.organization.update",
      "service": "blocks-iam",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "iam.signup-link.create",
      "service": "blocks-iam",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "iam.signup-link.revoke",
      "service": "blocks-iam",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    },
    {
      "name": "iam.signup-link.revoke-by-configuration",
      "service": "blocks-iam",
      "supportsCaptcha": true,
      "supportsMfa": true,
      "isPublic": false
    }
  ]
}
```

**Rollback:** delete the rules on the page; within 1 minute all calls work as before. Then deploy the previous version
if needed; it ignores the collection `ApiVerificationRules`, the catalog, the feature, its endpoint entries and the
permission rows, which can stay. While blocks-iam still runs the new version, rules for blocks-iam APIs stay active, so
delete them before the rollback.

## Feature rollout: reCAPTCHA v3 (#653, story #590 phase 3)

reCAPTCHA v3 settings on the Captcha page (key `captcha-v3` in each environment's `KeyValueStores`) and the v3 check of
the protected blocks-os APIs through `SeliseBlocks.Genesis.OS` 4.8.0.

**Correction of the story:** the story says that nothing has to be added to the database by hand. For blocks-os that
is not right: the three new endpoints need entries in the member access list. Without them, owners and members with
full access can use v3, but members with limited access are refused.

First on dev, then on stg, then on prod. A person with access to the root database does step 2.

| # | Step | Who | Check |
|---|---|---|---|
| 1 | S1 is released (`SeliseBlocks.Genesis.OS` 4.8.0, blocks-genesis-net#259) and S2 (blocks-iam#827) is deployed in this environment | The people named in S1 and S2 | blocks-iam runs the new Genesis version |
| 2 | Before the deployment, add the three entries below to `project-feature-guards:blocks-os-net-react`. First check that the feature `captcha` has the operations `view`, `manage` and `delete`. Compare the document before and after | A person with database access | Only three additions. The running version may log them as entries without an endpoint until step 3 |
| 3 | Deploy API and worker of blocks-os | As usual | The API starts. Its log does not name the three endpoints as missing |
| 4 | Open the Captcha page as an owner, as a member with only `captcha::view`, and as a member with `captcha::view` and `captcha::manage` | The person of step 2, or a maintainer | All see the section. Only the first and third can set up v3. Only the owner can delete |
| 5 | Update the apps that call protected APIs, then switch v3 on | The project's maintainer | Only after step 3 has finished on every instance. Apps that use the SDK wait for the version with S4, which is published after this is in production. Apps that send the token with plain HTTP need not wait |
| 6 | **On dev, before v3 is used in production:** with real v3 keys, a rule on `os.secret.get-value` and a normal test user, call the API with a real token for the action `os_secret_get_value` (from a small test page on a domain registered for the keys), once with threshold 0.0 and once with 1.0. Do the same once for a protected blocks-iam API, for example `iam.user.deactivate` with a throwaway user (action `iam_user_deactivate`). Use an environment that the E2E suite does not use. Then delete the rules and the v3 settings | A person with real v3 keys | The first call passes. The second gets `captcha_invalid`, unless Google gives the full score. The logs of both services show the scores. Note on the issue whether the scores can be seen on the console's Logs page |

**Member access entries** (three new entries in `endpoints` of the root document
`project-feature-guards:blocks-os-net-react`; the existing feature `captcha` and its three operations, no new feature,
operation or permission row; route entries, because `blocks-os::secret-config::*` also protects other settings):

```json
"GET /api/os/captcha-v3/get": ["captcha::view"],
"POST /api/os/captcha-v3/save": ["captcha::manage"],
"DELETE /api/os/captcha-v3/delete": ["captcha::delete"]
```

**Known limit:** archiving, purging or locking the v3 secret is not refused. The protected APIs then answer `503
verification_unavailable` until v3 has an active secret again or is switched off.

**Rollback:** before blocks-os or blocks-iam goes back to an older version, switch v3 off in every environment that uses
it. To find them, look for a `captcha-v3` row with `IsEnable` true in the environments' `KeyValueStores`. If rules need
captcha, first enable a usable reCAPTCHA v2 or hCaptcha configuration, or switch captcha off for these APIs. Then deploy
the older version. It ignores the v3 settings; the rows, secrets and access entries can stay.
