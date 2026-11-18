# Follow-ups

Open items found in review that are not blocking the merge.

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
- **Owner: stg compat-run owner, to assign. A person must review the 23 conservative CompatReplay GET denials before the stg run.**
  `a1818db1` denied 23 GETs that the name-based write scan flags after the phase 5 merge (`tools/CompatReplay/read-allowlist.json`,
  `deniedGets`, reason "conservative: name collision in scan ... review before the stg run"). Most are probably name collisions, and
  several are client-hot reads; while denied they are not replayed, so the compatibility gate says nothing about them. For each,
  read the code that answers it in `server/src` and either keep it denied with the write it does, or move it to `getReviewedSafe`
  with the reason it does not write. Six of them were reviewed safe before the merge.
  - logic `GET api/Functions/Get`
  - logic `GET api/Language/Gets`
  - logic `GET api/Mail/GetMailBoxMail`
  - logic `GET api/Mail/Gets`
  - logic `GET api/Monitor/GetIncidentList`
  - logic `GET api/Monitor/GetMonitorDetails`
  - logic `GET api/Notification/Get`
  - logic `GET api/Notification/Gets`
  - logic `GET api/Notifier/devices/all`
  - logic `GET api/Notifier/push-status`
  - logic `GET api/Project/Get`
  - logic `GET api/Project/Gets`
  - logic `GET api/Secret/GetAll`
  - logic `GET api/Storage/GetFile`
  - logic `GET api/Template/Gets`
  - os `GET api/Actions/Gets`
  - os `GET api/Mail/GetMailBoxMails`
  - os `GET api/Mail/GetTemplates`
  - os `GET api/Notification/Get`
  - os `GET api/Secrets/tags`
  - os `GET api/Storage/Get`
  - os `GET api/Storage/Gets`
  - os `GET api/Webhooks/Gets`
- **Owner: stg compat-run owner, to assign. Review the 32 more conservative CompatReplay GET denials of Task 26 before the stg run.** Since Task 26
  the write scan reads every area in `server/src` (it read data, localization and monitor in their old `import/` copies; for
  data that stopped at the controller body). Its name-based hits put these on `deniedGets` with the reason "conservative: name
  collision in scan; flagged when the scan moved to server/src (Task 26) ..." (most reach a unique index only by name; reviewed
  reasons from before are kept in the text). They include client-hot reads: the UILM file GETs (`Key/GetUilmFile`,
  `Key/GetCloudUilmFile`, `Key/GetUilmManifest`), `Language/Gets`, `Module/Gets`, data's file and object GETs. Same review as above.
  - data `GET api/directory/get-directory`
  - data `GET api/files/DownloadFile`
  - data `GET api/files/GetFile`
  - data `GET api/files/GetFileVersions`
  - data `GET api/files/download-file`
  - data `GET api/files/get-file`
  - data `GET api/files/get-file-versions`
  - data `GET api/graph-log/analytics`
  - data `GET api/graph-log/history`
  - data `GET api/mock-data`
  - data `GET api/objects/get-access-policies`
  - data `GET api/objects/get-objects`
  - data `GET api/objects/get-shared-objects`
  - data `GET api/objects/get-trash`
  - data `GET api/objects/search-objects`
  - data `GET api/schemas/aggregation`
  - localization `GET api/Glossary/GetSuggestedGlossaries`
  - localization `GET api/Glossary/Gets`
  - localization `GET api/Language/GetLanguagesForCurrentTenant`
  - localization `GET api/Language/Gets`
  - localization `GET api/Module/GetModulesForCurrentTenant`
  - localization `GET api/Module/Gets`
  - monitor `GET api/Monitor/GetAlertRecipientSuggestions`
  - monitor `GET api/Monitor/GetAlertRecipients`
  - monitor `GET api/Monitor/GetIncidentList`
  - monitor `GET api/Monitor/GetMonitorDetails`
  - monitor `GET api/Monitor/GetMonitorDownTime`
  - monitor `GET api/Monitor/GetMonitorResponseTime`

  These 4 were on `getReviewedSafe` before Task 26 and are now denied (their earlier review is kept in the reason text);
  a reviewer can start from it:
  - localization `GET api/Key/GetCloudUilmFile`
  - localization `GET api/Key/GetUilmFile`
  - localization `GET api/Key/GetUilmManifest`
  - monitor `GET api/Monitor/ExportUptimeReport`

  With both lists, 55 GETs (23 + 32) are denied conservatively and not replayed until reviewed. Many of the 32 come from
  name collisions across areas that only exist now that one tree holds all five (for example `ExportUptimeReport`
  "reaches" `FunctionVersionRepository` and `ProxyRepository`); scoping the deep reach to the declared receiver type, or
  to the area's own domain services, before the review would shrink the list.
- **The 7 `MailController` cases of `MailTemplateTextSendPathTests`: none remain.** Task 26 moved them to
  `Api.Tests/Logic/Controllers/MailTemplateTextSendPathTests` (see docs/test-exclusions.md); nothing to do.
- **Owner: _(to assign)_. The existing e2e suites need dev-IAM credentials.** Every UI suite in `e2e/` (os, data,
  localization, logic, monitor) signs in through the external dev-IAM OIDC login with `E2E_USERNAME`/`E2E_PASSWORD`
  (`e2e/support/login-helper.ts`), and the "API" specs (`logic/05-api`, `localization/08-uilm-storage`) reuse that
  session, so none of them runs against a local stack or in CI without a real account. Task 26's two-replica suite
  (`e2e/playwright.replicas.config.ts`) mints its own tokens instead and stubs IAM's session calls. To decide: give
  the feature suites the same minted-token login for local runs, or a dedicated test account in a secret store for CI.

## Monitor uptime report PDF in the real Api image

The Api image's build fails without Liberation Sans and `Asia/Dhaka` (`deploy/Dockerfile.api`), and the replicas
workflow checks the font in the built image. No test calls `GET /api/monitor/Monitor/ExportUptimeReport` inside the real
image, so a missing glyph or another PdfSharp runtime dependency would still show only at run time. Follow-up: in the
two-replica e2e (`e2e/replicas`, real images), seed one monitor through the Api, call `ExportUptimeReport` and expect
`application/pdf` with a `%PDF` body. Not done in the final review rounds: it needs a seeded monitor and the full
ten-image run (about 15 minutes, manual workflow).

## Upstream proposal: genesis `AppSwitcher` with in-app items and a hide list

Proposal only. The change belongs in the `@seliseblocks/genesis-os` repository; nothing is committed there.

**Today (genesis-os 4.5).** `DashboardHeader` and `ConsoleHeader` render `AppSwitcher` with no slot and no prop to hide it.
Every tile of `APP_SWITCHER_DATA` calls IAM `/api/idp/initiate` with that app's client id and leaves the page. The only
filter is the runtime key `BLOCKS_ALLOWED_SERVICES` (a comma list of service ids such as `blocks-agents`).

**Why it matters here.** The merged console is one app: os, data, logic, localization and monitor are routes, not hosts.
A tile for them should navigate inside the app (no IAM call, no reload). Until genesis can do that, the console has its own
launcher for the five areas (`client/app/shell/app-launcher.tsx`), fixed in the bottom-right corner so it does not cover
the header controls. `BLOCKS_ALLOWED_SERVICES` defaults (in the Api, `FrontendRuntimeValues.AllowedServices`) to the external apps, so
genesis's switcher shows only those. Two grid buttons exist, in two places, which is the cost of the workaround.

**Proposal.**
1. `AppSwitcher` (and the headers that render it) accepts `items`: entries with `to` (an in-app path, followed with the
   router, no IAM call) next to the existing external entries (client id and callback). `to` may be a function of the
   current environment id, and falls back to the project list when none is selected.
2. A `hiddenServices` prop (or the existing `BLOCKS_ALLOWED_SERVICES`, documented as a deny list too) so a host can drop tiles
   that do not apply.
3. A way to place the switcher: either a header slot or `hideAppSwitcher`, so the host can render it where it wants.

**When it lands.** Delete `client/app/shell/app-launcher.tsx`, pass the five area entries to the header, and drop the
`BLOCKS_ALLOWED_SERVICES` default from the Api.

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
