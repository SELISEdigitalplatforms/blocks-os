# GitOps values files for devops

Copy each `<cluster>/<file>` into the same folder of `SELISEdigitalplatforms/l0-yml-argo-helm`. The CI gitops job
(`update-gitops-central.yml`) looks for `<cluster>/<service>-<SERVICE_TYPE>.values.yaml` and fails if it is missing.
It then sets `image.repository` and `image.tag` and nothing else. Container name is
`<env>-blocks-os-net-react-<type>`; the file name has no env prefix.

Chart keys other than `image.*` are a starting point. Compare them with the existing `blocks-os` values files and
adjust. Api replicas (2) is a placeholder for os's normal count. Workers stay at 0 replicas and nothing has an ingress
until switch-over.

| Cluster | File | Replicas |
|---|---|---|
| aks-blocks-dev | blocks-os-net-react-api.values.yaml | 2 |
| aks-blocks-dev | blocks-os-net-react-os-worker.values.yaml | 0 |
| aks-blocks-dev | blocks-os-net-react-data-worker.values.yaml | 0 |
| aks-blocks-dev | blocks-os-net-react-lmt-managedservice-worker.values.yaml | 0 |
| aks-blocks-dev | blocks-os-net-react-lmt-archiverestore-worker.values.yaml | 0 |
| aks-blocks-dev | blocks-os-net-react-localization-worker.values.yaml | 0 |
| aks-blocks-dev | blocks-os-net-react-monitor-worker.values.yaml | 0 |
| aks-blocks-dev | blocks-os-net-react-logic-worker.values.yaml | 0 |
| aks-blocks-dev | blocks-os-net-react-scheduler-worker.values.yaml | 0 |
| aks-blocks-dev | blocks-os-net-react-mailboxsync-worker.values.yaml | 0 |
| aks-blocks-stg | blocks-os-net-react-api.values.yaml | 2 |
| aks-blocks-stg | blocks-os-net-react-os-worker.values.yaml | 0 |
| aks-blocks-stg | blocks-os-net-react-data-worker.values.yaml | 0 |
| aks-blocks-stg | blocks-os-net-react-lmt-managedservice-worker.values.yaml | 0 |
| aks-blocks-stg | blocks-os-net-react-lmt-archiverestore-worker.values.yaml | 0 |
| aks-blocks-stg | blocks-os-net-react-localization-worker.values.yaml | 0 |
| aks-blocks-stg | blocks-os-net-react-monitor-worker.values.yaml | 0 |
| aks-blocks-stg | blocks-os-net-react-logic-worker.values.yaml | 0 |
| aks-blocks-stg | blocks-os-net-react-scheduler-worker.values.yaml | 0 |
| aks-blocks-stg | blocks-os-net-react-mailboxsync-worker.values.yaml | 0 |
| aks-blocks-prod | blocks-os-net-react-api.values.yaml | 0 (until switch-over) |
| aks-blocks-prod | blocks-os-net-react-os-worker.values.yaml | 0 |
| aks-blocks-prod | blocks-os-net-react-data-worker.values.yaml | 0 |
| aks-blocks-prod | blocks-os-net-react-lmt-managedservice-worker.values.yaml | 0 |
| aks-blocks-prod | blocks-os-net-react-lmt-archiverestore-worker.values.yaml | 0 |
| aks-blocks-prod | blocks-os-net-react-localization-worker.values.yaml | 0 |
| aks-blocks-prod | blocks-os-net-react-monitor-worker.values.yaml | 0 |
| aks-blocks-prod | blocks-os-net-react-logic-worker.values.yaml | 0 |
| aks-blocks-prod | blocks-os-net-react-scheduler-worker.values.yaml | 0 |
| aks-blocks-prod | blocks-os-net-react-mailboxsync-worker.values.yaml | 0 |

Adding an image later: add one line to `.github/images.json`, and add its values file for the three clusters.

## Environment, secrets and shutdown (set in every file)

| Key | Where | Value | Why |
|---|---|---|---|
| `env: ASPNETCORE_ENVIRONMENT`, `env: DOTNET_ENVIRONMENT` | every file | `dev`, `stg`, `prod` (the cluster's) | the host loads `appsettings.<env>.json`. The images default to `Production`, and there is no `appsettings.Production.json`: without it the Api starts on `appsettings.json` alone (no `FrontendRuntime`, IAM domains, root tenant, per-area URLs). The Api and Genesis read `ASPNETCORE_ENVIRONMENT`, the workers' generic host `DOTNET_ENVIRONMENT`, so both are set |
| `terminationGracePeriodSeconds` | scheduler worker | 90 | Hangfire waits up to 45 s for a running fire and the host up to 60 s |
| `terminationGracePeriodSeconds` | other workers | 60 | the generic host's 30 s shutdown timeout for in-flight work; Kubernetes' default 30 s would kill the pod at the same moment |
| `BLOCKS_VAULT_TYPE` | Api and every worker | as on the old services today | which vault Genesis reads (`docs/rollout.md` preconditions) |
| `UserRateLimitPerSecond` | Api | the sum of the five old services' values | one shared per-user budget (`docs/rollout.md` preconditions) |

`env` is written as a list of `name`/`value` pairs; if the chart uses another key form, convert it on copy and keep the
values. Keep the other `env` entries the old `blocks-os` values files carry (vault, rate limit).
`server/tests/Workers.Tests/Deploy/ValuesFileTests` checks the environment in every file, that a host with
per-environment appsettings files has the one for that environment, and the grace periods.
