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

## MailBoxSync.Worker (Task 23)

Image `blocks-os-net-react-mailboxsync-worker` (`deploy/Dockerfile.mailboxsync-worker`). Genesis service name
`blocks-logic-mailboxsync`, unchanged from the old MailBoxSyncService. Secret document `blocks-secret-os-net-react`
(area `logic`).

No HTTP port, no service, no ingress. The old `SesEvents/Receive` endpoint moves to the Api's logic area
(`/logic/SesEvents/Receive`, outside `/api`, not `/api/logic/...`, with the SES alias of design §10.2 step 2), not to
this worker. Replicas: 0 until switch-over, any number afterwards.

- **Precondition for stopping the old service.** The old MailBoxSyncService also hosts the SES webhook. Do not stop it
  until the Api's `/logic/SesEvents/Receive` endpoint and its old-host alias are live and one SES event has been
  confirmed to arrive there.
- **Scale-out.** Each mailbox is synced under a Redis lock `blocks:lock:mailboxsync:{tenantId}:{configId}`. The ttl
  is 5 min and the lock is extended every minute. While Redis is down, every mailbox is skipped (nothing syncs
  unlocked) and the next 30 s tick retries. A pass whose lock cannot be extended stops before its next message.
- **Same behaviour as today for clients.**
  - A mail already stored for the tenant (same `MessageId`) is not stored again, whichever mailbox it arrives in.
    This is the old service's check, unchanged.
  - A mail delivered to two mailboxes of one tenant is stored once and fires one email trigger, as before.
  - Mail the old service stored before switch-over is not stored or triggered again.
  - The plan's per-mailbox dedup was dropped for this parity (controller ruling, 2026-11-17).
- **Index, created by the worker.** The first time it syncs a tenant that has inbound mailboxes, the worker creates
  the partial unique index `MessageId_1_inbound_unique` (`{MessageId: 1}`, `partialFilterExpression {IsInbound: true}`)
  in that tenant's `MailBoxEntitys`.
  - It is additive only: no row is changed or deleted.
  - If a tenant already has one mail stored twice as inbound, MongoDB refuses the build. The worker logs one Warning
    (`... index ... is not created there ...`) and syncs that tenant without the index.
  - An identical index under another name is left alone, with one Warning.
  - SES outgoing status rows (`IsInbound: false`) are outside the index.
  - Any other refusal of the build (a permission error, code 13, say) is treated the same way: one Warning, synced
    without the index.
  - A skipped tenant (any of the above) is remembered only for the life of the process: it is rescanned at every
    process start, with one new Warning per tenant per process. It is not retried within a process.
  - Nothing to seed. An operator can list the affected tenants from those Warnings.
  - **The first pass builds each tenant's index inline**, so a large tenant delays its first sync until the build
    ends. To avoid that, pre-create the index before switch-over, per tenant database (same name and options as the
    worker, so it is left alone):

    ```js
    db.MailBoxEntitys.createIndex(
      { MessageId: 1 },
      { name: "MessageId_1_inbound_unique", unique: true, partialFilterExpression: { IsInbound: true } })
    ```
- **Switch-over order (step 4): stop the old MailBoxSyncService first, then start this worker.** If both run for a
  while:
  - Both check the whole tenant before inserting, so normally neither adds a copy.
  - In a true race, the second insert fails on the index with a duplicate-key error. The new worker ignores it. The
    old service logs it as an Error and moves on at its next poll.
  - Where the index exists, no mail is stored twice and no trigger fires twice. The cost is Error noise in the old
    service's logs.
  - Tenants without the index (skipped because of existing duplicates, or because of an index-option conflict, or
    another refusal) keep the old race risk: a true race there can store a mail twice.
  - Keep the overlap at zero. If overlap happens, list the Warning tenants (those without the index) and check them
    for duplicates.
