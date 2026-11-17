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

Image `blocks-os-net-react-mailboxsync-worker` (`deploy/Dockerfile.mailboxsync-worker`), Genesis service name
`blocks-logic-mailboxsync` (unchanged from the old MailBoxSyncService), secret document `blocks-secret-os-net-react`
(area `logic`). No HTTP port, no service, no ingress: the old `SesEvents/Receive` endpoint moves to the Api's logic area
(`/api/logic/SesEvents/Receive`, with the SES alias of design §10.2 step 2), not to this worker. Replicas 0 until
switch-over; any number afterwards.

- **Scale-out.** Each mailbox is synced under a Redis lock `blocks:lock:mailboxsync:{tenantId}:{configId}` (ttl
  5 min, extended every minute). While Redis is down every mailbox is skipped (nothing syncs unlocked) and the next
  30 s tick retries. A pass whose lock cannot be extended stops before its next message.
- **Index, created by the worker.** On first sync of a tenant with inbound mailboxes it creates, in that tenant's
  `MailBoxEntitys`, the partial unique index `MessageId_1_MailServerConfigurationId_1_inbound_unique`
  (`{MessageId: 1, MailServerConfigurationId: 1}`, `partialFilterExpression {IsInbound: true}`). Additive only: no row
  is changed. If a tenant already has the same mail stored twice for one mailbox, the build is refused by MongoDB,
  the worker logs one Warning (`... index ... is not created there ...`) and syncs that tenant without the index.
  Nothing to seed; an operator can list such tenants from those Warnings.
- **Switch-over order (step 4).** Stop the old MailBoxSyncService, then start this worker. If this worker starts
  first, both poll for a while: the old service checks "already stored?" across the whole tenant, so it does not add
  copies the new worker stored; a racing insert by the old service now fails on the index with a duplicate-key error
  that it logs as an Error and recovers from on its next poll. No mail is stored twice for one mailbox and no trigger
  is published twice for one stored mail. The cost is noise in the old service's logs, so keep the overlap short.
- **Behaviour change to expect.** Dedup is now per mailbox (as the index): a mail delivered to two mailboxes of one
  tenant is stored and triggers once per mailbox. The old service stored it once per tenant, so on the first passes
  after switch-over a second mailbox can store (and trigger) mail that is still in its inbox but was only stored for
  the other mailbox before.
