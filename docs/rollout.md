# Rollout: switch-over from the five services to blocks-os-net-react

Design §10.2 and §10.3. Order of environments: dev, then stg, then prod. Every step that touches an ingress, gateway or
DNS is marked **(devops)**; devops applies it from `docs/devops-handoff.md`. Until switch-over, hotfixes go to the old
repo (prod runs it) and to this repo, and are logged in `docs/hotfix-log.md`.

Tools used (run by someone with database access; connection strings from environment variables, never in an argument or
a file):

| Tool | What | Where |
|---|---|---|
| `SecretsMerge write`, `check` | writes / compares the secret document `blocks-secret-os-net-react` | `tools/SecretsMerge` |
| `tools/allowlist-twins.js` | adds the `/api/<area>/` twins to `IdentityConfigurations.AllowedApis` | mongosh |
| `tools/env-setup/health-ping-rows.js` | health-ping row; with `DISABLE_OLD_SERVICES=true` turns the old rows off | mongosh |
| `tools/env-setup/localization-permissions.js` | the 30 `blocks-localization::*` rows per tenant | mongosh |
| `tools/env-setup/preflight.js` | read-only: lists what is missing | mongosh |
| `tools/alias-table` | per old host alias table from today's ingress files | `dotnet run` |

mongosh form: `mongosh "<connection string>/<root database>" --quiet --file <script>`; set `SNAPSHOT_DIR` to
`server/tests/Api.Tests/Parity/snapshot` for the scripts that need it (`allowlist-twins.js`, `preflight.js`).

## Preconditions (checklist, per environment; all ticked before step 1)

- [ ] All build-out steps of design §6.1 done and deployed to this environment; tests and endpoint parity green.
- [ ] Secret document `blocks-secret-os-net-react` written and `SecretsMerge check` exits 0 in this environment.
- [ ] Allow-list twins added (`allowlist-twins.js` exits 0; old entries kept).
- [ ] Health-ping row for `blocks-os-net-react` added (`health-ping-rows.js`).
- [ ] Localization permissions seeded (`localization-permissions.js`).
- [ ] OIDC callback unchanged: the os client's callback is already registered for the os host, which does not change.
- [ ] In-cluster callers inventoried and every k8s-name caller repointed (`docs/in-cluster-callers.md`, section 2 filled).
- [ ] `UserRateLimitPerSecond` on the Api set to the sum of today's five services' values.
- [ ] `preflight.js` prints `preflight clean` (exit 0).
- [ ] Alias tables generated from today's ingress files and reviewed; devops has the handoff.
- [ ] The compatibility gate (Task 28, design §11.1) passed in stg: required before prod step 3.
- [ ] Rollback steps below read by the people on call.

## Switch-over

1. **Deploy** blocks-os-net-react: Api up, all nine workers at 0 replicas. (gitops files are in `deploy/gitops/`.)
2. **SES alias first. (devops)** On the mailbox host add `/SesEvents/Receive` to `/logic/SesEvents/Receive`
   (SNS subscription unchanged). Send a test SES event and confirm it reaches the new Api, so no event is lost when
   MailBoxSyncService stops in step 4.
3. **Gateway and aliases. (devops)** Retarget the gateway: `api.domain.com/<area>/v4/*` to
   `os.seliseblocks.com/api/<area>/*`. Add the `/api/*` alias tables to the old data, logic, localization and monitor
   hosts (Host header kept, WebSocket allowed). The old monitor Api still runs its in-process health checker: scale it to 0
   here and redirect the monitor console host to the new console, so it raises no false incidents.
4. **Workers.** Stop all nine old workers and MailBoxSyncService. Stop the old scheduler fully first; only when it has stopped, start the new
   workers (the new scheduler included). **(devops)** Point the os host's ingress at
   blocks-os-net-react (apply the os-host ingress settings from the handoff); the old os Api pod stops here (no parallel
   run for os).
5. **Old Api pods stay.** The old data, logic, localization Api pods keep serving their old consoles (their `/api` is aliased)
   until the team decides to shut them down. Do not stop them now.
6. **Old deploys off.** Disable the old repos' automatic deploys (manual, per the team).
7. **When the team decides** to shut the old services down:
   - set `DISABLE_OLD_SERVICES=true` and run `health-ping-rows.js` (old rows off, not deleted);
   - run `SecretsMerge check` again **before** the old Api pods stop (secret changes made to the old documents while they
     ran must be in the new one);
   - **(devops)** redirect the old console hosts: `/app/*` to `os.seliseblocks.com/app/go/<area>/*` (when the team
     decides); stop the old Api pods;
   - keep the aliases. The permanent ones (paths outside systems store) must never be removed: logic webhooks
     (`/api/Workflow/Webhook*`), data zip download (`/api/objects/download-zip`), localization UILM files, `/ping`, SES.
     Function and proxy URLs go through the gateway (`/logic/v4/fn`, `/logic/v4/proxy`), which only retargets.

While the old services run:
- a secret changed goes to the old document and the new one (by hand, like hotfixes);
- no schema change may break the old Api pods (only additive changes: new indexes, the Hangfire database);
- the old five secret documents are never written to by this project; removing them is a follow-up once nothing reads
  them.

## Rollback (any time before the old services are shut down)

1. **(devops)** Remove the aliases; point the gateway back to the five old services; point the os host ingress back to
   the old os service; restore the old monitor console host.
2. Stop the new workers (all nine).
3. Start the old workers, the old scheduler last. Start the old os Api pod; restart the old Api pods.
4. Data, queues, Redis keys and permission strings are unchanged, so nothing is migrated back. Leave the new Api and the
   added rows (allow-list twins, health row, permissions) in place: they are additive and the old services ignore them.
   Set the new health row to `HealthCheckEnabled=false` if its alerts are unwanted.

## After switch-over

- Hotfixes go to blocks-os-net-react only (`docs/hotfix-log.md`).
- Follow-ups for the team: remove the five old secret documents; optional clean-up of `MonitorConfigurations` ping URLs,
  workflow nodes' `ApiBaseUrl`, vault `AllowedCorsOrigins`; remove non-permanent aliases when no caller remains.
