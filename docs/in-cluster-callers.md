# In-cluster callers of the old services

Who calls the five old services by an internal name or a host name, and what each one calls after switch-over
(design §7.2: an alias on a public old host covers a caller that uses the public host; a k8s service name is covered by
no alias and must be repointed before switch-over).

Found by reading `import/blocks-*` at the cut-off (appsettings, Dockerfiles, scripts, workflows) and the merged
`server/`. **Not readable from this repo, so devops must fill the last column of section 2:** the old services' gitops
values (`l0-yml-argo-helm`, files `blocks-{os,data,logic,localization,monitor}-*.values.yaml`), their Kubernetes
`Service` and `Ingress` objects, and the live secret documents (`blocks-secret-os|data|logic|localization|monitor`,
read-only). No tool or note prints a secret value; only key names are listed here.

Target service: `blocks-os-net-react-api` (the Api; Genesis service name `blocks-os-net-react`), os host
`os.<domain>`. Area paths are `/api/<area>/...` (`os`, `data`, `logic`, `localization`, `monitor`).

## 1. Found in the repos

| # | Caller | Setting or place | Today points at | New target | Covered by an alias? |
|---|---|---|---|---|---|
| 1 | data Api and Worker | appsettings `DownloadFilesControllerUrl` (dev, stg; prod in secrets/gitops) | the os host: repointed in the Api and Worker appsettings (was `https://<env>-logic.<domain>/api/Files/DownloadFile`); prod value still in secrets/gitops | `https://<env>-os.<domain>/api/data/files/DownloadFile` (prod `https://os.seliseblocks.com/api/data/files/DownloadFile`): it is a data route. One root value: `SftpStorageService` reads the root configuration, and the secret merge in `db-scripts/seed-root.js` refuses `per-area` for this key (Task 20 ruling; `docs/devops-handoff.md`, data) | no: the logic host alias sends `/api/*` to logic, which has no such route; repoint it |
| 2 | data Api and Worker; localization Api and Worker; monitor | appsettings `NotificationServiceUrl` | the os host: repointed in the Api and Worker appsettings, all environments (was `https://<env>-logic.<domain>/api/Notifier/SendSecretNotification`); a secret value overrides it | `https://os.<domain>/api/logic/Notifier/SendSecretNotification` | yes, logic host alias |
| 3 | logic Functions (BlocksOsHttpSecretResolver) | setting `Functions:BlocksOsBaseUrl` | os host (`https://os.<domain>`), set in gitops or the secret document | unchanged value: the os host now is the merged Api (`/api/os/...` by legacy rewrite) | not needed: the os host itself moves |
| 4 | logic and localization Workers | `PeriodicPingConfiguration:PingUrl` (PeriodicPingBackgroundService) | the service's own host `/ping`, from secrets/gitops | `https://os.<domain>/ping` (one service; one `PeriodicPingConfiguration` in the merged document, design §7.5) | yes, `/ping` is a permanent alias |
| 5 | root `MonitorConfigurations` (seeded outbound monitors) | rows with `https://{data,logic,localization,monitor,os}.<domain>/ping` (script `blocks-monitor/scripts/monitor/change-monitor-configurations-name-url-bash.sh`) | old hosts' `/ping` | left as is | yes, `/ping` on each host (permanent) |
| 6 | Genesis health ping | root `BlocksServicesHealthConfigurations` rows | `blocks-os`, `blocks-data`, `blocks-logic`, `blocks-localization`, `blocks-monitor-api` | row `blocks-os-net-react` (`db-scripts/seed-root.js`, `healthRows`); old rows disabled after shutdown (`healthChecksOff`) | n/a |
| 7 | Consoles' runtime config | secret keys `FrontendRuntime:BLOCKS_{OS,DATA,LOGIC,LOCALIZATION,MONITOR}_BASE_URL` (also `BLOCKS_API_BASE_URL`, `BLOCKS_PUBLIC_API_BASE_URL`) | each old host | one console on the os host: the merged document keeps os's values; `@seliseblocks/genesis-os` uses `${BLOCKS_LOGIC_BASE_URL}/api/NotificationHub`, so `BLOCKS_LOGIC_BASE_URL` stays the logic host until its alias is removed, then the os host | yes |
| 8 | Workflow nodes saved per tenant | node setting `ApiBaseUrl`, stored in tenant data (AI Agent, IAM User; no longer read for Data Action, see row 13) | public gateway or old hosts | left as is | yes (aliases, gateway) |
| 9 | Stored webhook URLs | built from the logic console's own host: `/api/Workflow/Webhook/...` | old logic host | left as is | yes, **permanent** alias |
| 10 | AWS SNS | subscription on the mailbox host | `/SesEvents/Receive` | `/logic/SesEvents/Receive` | yes, **permanent** alias, added first |
| 11 | Container health checks | Dockerfile `HEALTHCHECK` (monitor: `http://127.0.0.1:5000/ping`) | the pod itself | unchanged (`/ping` stays on the Api) | n/a |
| 12 | monitor Api (HealthConfigurationService) | setting `AlertServiceUrl`, used as `{AlertServiceUrl}/{guid}` for the ping URLs it hands out; also saved in data (monitor health configurations) | monitor or os host, from gitops or the secret document | the os host (`https://<os host>/api/monitor/Health/Ping/...` is what the alias maps); keep the value, the monitor host alias covers it, and `/api/Health/Ping/{id}` stays a permanent alias | yes, **permanent** (`/api/Health/Ping`) |
| 13 | logic workflow node ActionDataV1 | server setting `FrontendRuntime:BLOCKS_PUBLIC_API_BASE_URL` + `/data/v4/gateway` (GraphQL), and in REST mode + `/data/v4/gateway/{entity}`, `/{entity}/{id}` or `/{entity}:{query,insertMany,updateMany,deleteMany}`, read on every run; the node no longer has a URL parameter and an `apiBaseUrl` saved on older nodes is ignored; missing setting fails the node | the public gateway | unchanged (gateway retargets `/data/v4/*` to the os host) | yes (gateway) |
| 14 | Old health rows | root `BlocksServicesHealthConfigurations.Endpoint` of `blocks-os`, `blocks-data`, `blocks-logic`, `blocks-localization`, `blocks-monitor-api` | each old host's `/ping` (copy of the `blocks-os` row: the os host `/ping`) | rows stay; the new row `blocks-os-net-react` (a `healthRows` entry of the root seed file) uses the `blocks-os` Endpoint (os host `/ping`); old rows switched off only after the old pods stop (`healthChecksOff`; switched back on by hand on rollback, `docs/rollout.md`) | yes, `/ping` permanent |
| 15 | Agents (consoles and logic) | `FrontendRuntime:BLOCKS_AGENTS_BASE_URL`, `AGENTS_BASE_URL`, `AGENTS_CALLBACK_URL` (code in `Api/Program.cs` and `ContentSecurityPolicy.cs` of data, logic, localization) | the agents service and the callback it calls back on (a logic or data host) | the agents base URL is not one of the five and stays; the **callback URL** must keep working: if it names an old host it is covered by the alias, otherwise repoint to the os host `/api/<area>/...` | yes for an old-host callback |
| 16 | CI gitops jobs | `.github/workflows/ci-*.yml` call `update-gitops-central.yml`, cluster values `aks-blocks-{dev,stg,prod}` | old service value files | `l0-yml-argo-helm` `<cluster>/blocks-os-net-react-<type>.values.yaml` (devops; rules in `docs/devops-handoff.md`); old repos' automatic deploys disabled at switch-over step 6 | n/a |

## 2. To be inventoried by devops (not in the repos)

For each environment (dev, stg, prod), search the gitops values, `Service`/`Ingress`/`ConfigMap` objects and the live
secret documents for these names and note the new target. Anything that uses a **k8s service name** (for example
`http://blocks-logic`, `http://blocks-os.<namespace>.svc`) is not covered by an alias: repoint it to
`http://blocks-os-net-react-api.<namespace>.svc` and the `/api/<area>/...` path **before** switch-over.

| Search for | In | New target |
|---|---|---|
| `blocks-os`, `blocks-data`, `blocks-logic`, `blocks-localization`, `blocks-monitor` (service names, `.svc`, `.svc.cluster.local`) | all gitops values, ConfigMaps, secret documents | `blocks-os-net-react-api` + `/api/<area>/...` |
| `os.`, `data.`, `logic.`, `localization.`, `monitor.` hosts (also with `dev-`/`stg-`), including the mailbox host | same, and tenants' app settings | public host: covered by the alias, nothing to do; k8s name: repoint |
| `Functions:BlocksOsBaseUrl`, `NotificationServiceUrl`, `DownloadFilesControllerUrl`, `PeriodicPingConfiguration`, `FrontendRuntime:*` | the five old secret documents | the merged `blocks-secret-os-net-react` (`db-scripts/seed-root.js` and its merge rules) |
| Anything outside the cluster calling a raw old host (client projects, scripts, other Selise services such as blocks-release, IAM, UDS) | their config | covered by aliases; list them in `docs/rollout.md` follow-ups |

Record the result as a table per environment here (service name or host found, where, new target, repointed on
date). Switch-over waits until every k8s-name caller is repointed (precondition in `docs/rollout.md`).
