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

## Scheduler.Worker (Task 22)

Image `blocks-os-net-react-scheduler-worker` (`deploy/Dockerfile.scheduler-worker`), Genesis service name
`blocks-logic-scheduler-worker` (unchanged), values files at 0 replicas in all three clusters.

- **Storage:** Hangfire on Mongo (`Hangfire.Mongo` 1.16.1), database `blocks_logic_scheduler` on the cluster of the
  secret's `DatabaseConnectionString` (the root cluster). It is created on first start; nothing to seed. All its
  collections are `hangfire.*`. The old scheduler kept its jobs in memory and wrote nothing to Mongo, so this database
  is new and the old services never read or write it. One more collection, `scheduler.occurrences`, holds a claim
  per fired occurrence (TTL index, 6 h) so a job Hangfire requeues never sends twice.
- **Shutdown:** Hangfire waits up to 45 s for a running fire (webhook calls time out at 30 s) and the host up to
  60 s. Set the pod's `terminationGracePeriodSeconds` to at least 60.
- **Queued jobs:** change streams (`Watch`) when the cluster is a replica set or mongos, polling every 2 s otherwise.
- **Redis:** every schedule apply takes the lock `blocks:lock:scheduler:schedule:{tenantId}:{scheduleId}` through
  Genesis' cache connection. If Redis is down the apply does nothing and the message is retried by the queue; the
  startup reseed retries (2 s up to 60 s between attempts) and never stops the pod.
- **Replicas:** safe at more than one replica. At switch-over (design §10.2 step 4) stop the old
  `blocks-logic-scheduler-worker` **before** scaling this one up: the old one fires from its own in-memory copy, so
  running both would fire every schedule twice. Rollback: scale this one to 0 first, then start the old one.
- **Misfires:** an occurrence missed while no replica ran is skipped, not fired late (`MisfireHandlingMode.Ignorable`),
  and a run that starts more than `Scheduler:MaxStartDelay` (default 5 min) after its occurrence is skipped too.
  `Scheduler:WorkerCount` (default 10) is the number of Hangfire workers per replica.
- **Alert to set up (late skip):** a skipped late run is logged as a Warning, EventId 2201
  `SchedulerOccurrenceSkippedLate`, with the stable message `Scheduler occurrence skipped, started late: ...`
  (fields `RecurringJobId`, `Occurrence`, `DelaySeconds`). That occurrence never fired. Alert when it appears at all
  (page on more than a few in 10 min): it means the workers are saturated or the replicas were down. Raise
  `Scheduler:WorkerCount` or replicas, or `Scheduler:MaxStartDelay`, before the burst grows.
- **Time zones:** the image must have `tzdata` (it does: `apk add icu-libs tzdata`). If `Asia/Dhaka` does not resolve
  at startup, the worker logs an Error and refuses to reseed, add or remove any job, so a bad image cannot wipe the
  non-UTC schedules. The Api image has `tzdata` too (schedule zones are validated there).
- **Reconcile:** one replica (Redis lease `scheduler:reconcile`, key `blocks:lock:leader:scheduler:reconcile`) reapplies every schedule every 5 min
  (`Scheduler:Reconcile:Interval`), because Genesis acks a registry message even when its consumer failed. A consumer
  retries for about 1 min first.
- **Tenants:** a disabled or removed tenant's jobs are removed and never fire.
