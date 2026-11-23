# Follow-ups

Open items found in review that are not blocking the merge.

- **A handler's `IConfiguration` depends on how many parts consume (minor).** With several consuming parts the router
  builds each handler that takes `IConfiguration` with its part's area view; with one consuming part
  (`Worker__Modules=os`, say) the part's own registration is kept and gets the root configuration, as in the old host.
  Only os's `MigrationCompletionConsumer` takes `IConfiguration`, and it reads `RootTenantId`, a top-level key, so it
  gets the same value either way unless someone adds `Areas:Os:RootTenantId`. If more handlers take `IConfiguration`,
  give the one-part path the area view too (`QueueRouting.RestoreHandlers`).
- **Service Bus topic subscriptions are shared across hosts (pre-existing).** Genesis names a subscription
  `<topic>_sub_<MessageConfiguration.ServiceName>` and leaves `ServiceName` empty, and no host here sets it, so every host
  (and any Genesis service elsewhere) that declares a topic uses `<topic>_sub_`, and those that consume it compete for its
  messages. Consider setting `ServiceName` per host in a separate change; that would then need a subscription migration
  (create the per-host subscriptions, switch the consumers, drain and delete the shared one).

- **Sandbox VM deploy workflow not carried over.** The old logic repo deployed the sandbox runner to a VM with its own
  workflow (next to its `sandbox-ci`). Only the CI part came over (the `pr-backend` job now runs the sandbox runtime
  `node --test` tests and the Redis-backed dotnet tests). The VM deploy workflow is not in this repo and has no owner yet:
  someone has to decide whether it is ported, replaced by the image/GitOps flow, or retired.
- **Workflow import is not redelivery-safe (Task 21).** `WorkflowImportConsumer` (Logic.Worker) imports again on every
  delivery of a `WorkflowImportEvent` and creates the workflows with new ids, as the old logic worker did, so a redelivered
  message duplicates them. Fix: a Redis done-key per event (`logic:workflow-import:done:{TenantId}:{FileId}:{MessageCoRelationId}`,
  set after a successful import, checked first, with a lock around the import so two replicas cannot both run it), and a
  test that delivers one event twice, also concurrently, and finds one set of workflows. Behaviour change for clients: none.
- **Unique partial index on the function run `IdempotencyKey`.** A run started by an event is keyed
  `{EventId}-{FunctionId}` (`FunctionInvocationService`), but the runs collection has no unique index on it: the event start
  lock in Redis is the only guard, so a run can be stored twice if that lock is lost (Redis restart, expiry during a slow
  start). Add a unique index on `IdempotencyKey` with `partialFilterExpression {IdempotencyKey: {$exists: true}}` (older run
  documents may have none; the retry path rewrites the key on the same document to `{runId}-{attempt}`, still unique), created additively by the worker as the
  MailBoxSync index is (skip and warn per tenant when existing duplicates refuse the build), and catch the duplicate-key
  error as "already started".
- **Owner: stg testing owner, to assign. Compatibility testing in dev and stg writes only to a test tenant.** Some GET
  routes may write (audit rows, lazily created indexes), so the dev and stg compatibility testing (`docs/compatibility.md`)
  runs on a test tenant, never one with live customer data.
- **The 7 `MailController` cases of `MailTemplateTextSendPathTests`: none remain.** Task 26 moved them to
  `Api.Tests/Logic/Controllers/MailTemplateTextSendPathTests` (see docs/test-exclusions.md); nothing to do.
- **Owner: _(to assign)_. The existing e2e suites need dev-IAM credentials.** Every UI suite in `e2e/` (os, data,
  localization, logic, monitor) signs in through the external dev-IAM OIDC login with `E2E_USERNAME`/`E2E_PASSWORD`
  (`e2e/support/login-helper.ts`), and the "API" specs (`logic/05-api`, `localization/08-uilm-storage`) reuse that
  session, so none of them runs against a local stack or in CI without a real account. To decide: a minted-token
  login for local runs (as `Api.Tests`' `ApiFactory` does), or a dedicated test account in a secret store for CI.

## Worker messages: one message per action (option 2), not planned

Recorded 2026-11-22 with the two-worker change (`vaultS/projects/blocks-os-net-react/specs/2026-11-22-two-workers-design.md`,
section 3). `BlocksAction` and `PublishScheduleCommand` each have two consumers in the merged worker, so the worker picks
the consumer by the queue a message came from (option 1, with a small Genesis change). Option 2 would have Genesis send
one message per action to one queue. **Not planned.** Every sending service (IAM, agents, utilities, release, studio, the
Api) would need the new Genesis and a per-environment switch, for little gain over option 1 (fewer small messages).

## Monitor uptime report PDF in the real Api image

The Api image's build fails without Liberation Sans and `Asia/Dhaka` (`deploy/Dockerfile.api`). No test calls `GET /api/monitor/Monitor/ExportUptimeReport` inside the real
image, so a missing glyph or another PdfSharp runtime dependency would still show only at run time. Follow-up: against
the real Api image, seed one monitor through the Api, call `ExportUptimeReport` and expect `application/pdf` with a
`%PDF` body. Not done: it needs a seeded monitor and a running image.

## Upstream proposal: genesis `AppSwitcher` with in-app items and a hide list

Proposal only. The change belongs in the `@seliseblocks/genesis-os` repository; nothing is committed there.

**Today (genesis-os 4.5).** `DashboardHeader` and `ConsoleHeader` render `AppSwitcher` with no slot and no prop to hide it.
Every tile of `APP_SWITCHER_DATA` calls IAM `/api/idp/initiate` with that app's client id and leaves the page. The only
filter is the runtime key `BLOCKS_ALLOWED_SERVICES` (a comma list of service ids such as `blocks-agents`).

**Why it matters here.** The merged console is one app: os, data, logic, localization and monitor are routes, not hosts.
A tile for them should navigate inside the app (no IAM call, no reload). The five areas are reached through the
environment's left menu (Data, Logic, Localization, Monitor groups next to os's pages); the floating launcher that also
listed them was removed as redundant. `BLOCKS_ALLOWED_SERVICES` must list only the external apps so genesis's switcher
does not send the five areas to their old hosts: the Api defaults to them when the key is empty
(`FrontendRuntimeValues.AllowedServices`), and the merged secret document's value (copied from the old consoles, which
name the five areas) is set to them by hand in each environment.

**Proposal.**
1. `AppSwitcher` (and the headers that render it) accepts `items`: entries with `to` (an in-app path, followed with the
   router, no IAM call) next to the existing external entries (client id and callback). `to` may be a function of the
   current environment id, and falls back to the project list when none is selected.
2. A `hiddenServices` prop (or the existing `BLOCKS_ALLOWED_SERVICES`, documented as a deny list too) so a host can drop tiles
   that do not apply.
3. A way to place the switcher: either a header slot or `hideAppSwitcher`, so the host can render it where it wants.

**When it lands.** Pass the five area entries to the header, and drop the `BLOCKS_ALLOWED_SERVICES` default from the Api.

Note: `blocks-iam` is in the Api default for forward compatibility; genesis 4.5 has no IAM tile in `APP_SWITCHER_DATA`, so
IAM is in the console itself, not a separate app: the side-nav group "Identity Access" of an environment, at
`/app/:itemId/iam/...` (`settings`, `users`, `roles`, `organizations`, `permissions`; the old `/app/:itemId/idp/*` paths
redirect there, see `client/app/router.tsx`). There is no `/app/iam` route without an environment id.

## Logic area

- **Pin the SNS TopicArn(s) in configuration.** The SES receiver (`POST /logic/SesEvents/Receive`) checks the SNS signature, but not
  which topic signed it. Any AWS account can subscribe the endpoint and publish genuinely signed notifications, which become
  `MailBoxEntitys` rows for the tenant named by the mail's `X-Tenant-Id` header. No worse than before (before, no signature was
  needed). Accept only the configured topic ARN(s).
- **Bind logic's options from the view before adding any per-area key.** `WebhookUploadOptions`, `ScheduleExecutionHistoryOptions`,
  `MailAttachmentOptions` and `MailStatusEventOptions` are bound with `BindConfiguration`, which reads the root configuration, not
  `Areas:Logic` (only `ExecutionLogOptions` is bound again from logic's view). Nothing differs today, because no such key is under
  `Areas:Logic`; a future per-area key there would be missed. Bind them from the view (as `ExecutionLogOptions` is) first.
