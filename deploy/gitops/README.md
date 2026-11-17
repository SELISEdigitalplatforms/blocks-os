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
