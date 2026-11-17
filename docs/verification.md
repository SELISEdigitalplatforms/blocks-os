# Verification against the plan and the design (Task 29)

Branch `feat/phase-5-6-final` = `feat/task-26-parity` + `origin/dev` (`6e387ec2`, PR #3), run on 2026-11-18.
Plan: `vaultS/projects/blocks-os-net-react/plans/2026-11-16-blocks-os-net-react.md` (Global Constraints, Tasks 1–29).
Design: `vaultS/projects/blocks-os-net-react/specs/2026-11-16-blocks-os-net-react-design.md` (§5–§11.1). The
controller's ledger (`progress.md` in the SDD folder) holds every ruling; where a ruling overrides the plan it is named.

Every line below names the command or test that proves it and a summary of its output. Logs of the runs are not
committed (they were in the worktree's ignored `.superpowers/logs/`).

## The dev merge

| Step | Command | Result |
|---|---|---|
| Branch | `git checkout -b feat/phase-5-6-final feat/task-26-parity` | from `5af343f6` |
| Merge | `git merge --no-ff --no-edit origin/dev` | merge commit `59caf43e`, **no conflicts**; the only change it brought is `f06d5064` (`FakeSmtpServerTests`: wait for the stalled-client fault), 7 lines |
| Storage factory fix | `git ls-files \| grep StorageServiceFactory` | one copy, `server/src/DomainServices/Storage.DomainService/Providers/StorageServiceFactory.cs`, line 34 `GetService<ILogger<SftpStorageService>>() ?? NullLogger<SftpStorageService>.Instance`. dev's `ad73e1e9` (old path `Storage/`) and the branch's `56cc08a0` (`Providers/`) are the same change; git's rename detection merged them into the one file |
| Build | `dotnet build server/Blocks.slnx -m:3 --disable-build-servers` | **0 errors**, 38,361 warnings (analyzer warnings, as before: `TreatWarningsAsErrors` is off as in the five old repos, ledger Task 1), 5 min |
| Doc commits after the merge | Task 26 re-review N1, N2 | `7d6975f8` (compatibility.md: logic webhook over 40 MiB answers 400 as before), `6cdd22cd` (local replicas proxy buffers bodies; production ingress does not) |

The merge touched no Api, worker, `deploy/`, or `e2e/` file (only `server/tests/Monitor.DomainService.Tests/Alert/FakeSmtpServerTests.cs`;
the N1 change to `deploy/replicas/nginx.conf` is a comment). So the two-replica Playwright suite was **not rerun**: its last
run, 35/35 on a fresh stack on `feat/task-26-parity` (`5af343f6`), stands.

## Step 1: Global Constraints

| Constraint | Command or test | Output summary |
|---|---|---|
| Repo `blocks-os-net-react`; no project, namespace, image or service name contains "One" | `git ls-files '*.csproj' \| grep -E '(^\|/)One\|One[A-Z.]'`; `git ls-files '*.cs' \| xargs grep -ahE '^\s*namespace ' \| grep -cE '\bOne\b\|\.One\b\|One\.'`; `<AssemblyName\|RootNamespace\|PackageId>` grep over every csproj; `grep -rhoE 'blocks-os-net-react[a-z-]*' deploy .github` | 67 projects, 0 match; 484 distinct namespaces, 0 match; 0 assembly/package names match; images are `blocks-os-net-react-api` and `blocks-os-net-react-<worker>` (9), plus the local test images `blocks-os-net-react-workers:replicas` and `-os-worker:replicas` |
| No endpoint removed: every (method, route) of the cut-off snapshot at `api/<area>/<route>`; SES at `logic/SesEvents/Receive` | `Api.Tests` `EndpointParityTests.Area_matches_snapshot` (os, data, logic, localization, monitor), `Total_endpoints_equal_the_sum_of_the_snapshots_less_documented_merges`, `No_duplicate_method_and_template` | all 7 passed (trx of the solution run): the five areas match their cut-off snapshots, total = sum of the snapshots less the 24 documented host-level merges, no duplicate (method, template) |
| `<area>` is exactly one of `os`, `data`, `logic`, `localization`, `monitor` | `Shared.Tests` `AreaRouteConventionTests` (no-area controller throws, ledger Task 3); `Api.Tests` `LegacyOsRouteRewriteTests`, `LegacyRouteCoverageTests` | passed in the solution run (see Step 3) |
| Host `os.seliseblocks.com`; console reuses os's OIDC client | `docs/rollout.md` hosts table (prod `os.seliseblocks.com`); `grep BLOCKS_OIDC_CLIENT_ID client/app` | the console uses os's own client id token (`BLOCKS_OIDC_CLIENT_ID`, `refresh-oidc-session.ts`), unchanged os console code (ledger Task 8: `lib/http/http-client.ts` byte-identical); its value comes from os's `FrontendRuntime` (§7.5). Redirect URI check is a rollout precondition (devops) |
| Public `api.domain.com/<area>/v4/...` URLs and bodies unchanged | gateway retarget only (`docs/devops-handoff.md` "Gateway retarget"); `tools/alias-table.Tests` (65); `tools/CompatReplay.Tests` (256); `Api.Tests` `PipelineParityTests`, `PackagedParityTests`, `IdentifierParityTests`, `DedupeParityTests` | tools green (Step 3). The live proof is the stg compatibility gate (devops, below) |
| Queue/topic names, message class names, Mongo databases/collections, Redis keys, permission strings unchanged | `Workers.Tests` `ConsumerTableTests` (os), `LogicConsumerTableTests`, `MonitorConsumerTableTests`, `SchedulerConsumerTableTests`, `MessageCompatTests`, `DataMessageCompatTests`, `LogicMessageCompatTests`, `MonitorMessageCompatTests`, `SchedulerMessageCompatTests`; `grep` | `blcoks_logic_scheduler_job_registry_listener` in `SchedulerConstants.cs` and `Scheduler.Worker/Program.cs`; `eurolm_*` in `Localization.DomainService/Shared/Utilities/Constants.cs`; `PermissionService = "blocks-localization"` (literal); `blocks-os::` in 35 files, `blocks-logic::` in 16 |
| Api Genesis service name `blocks-os-net-react`; workers keep their names; images named as planned | `grep -rnE 'serviceName\|ServiceName' server/src/Hosts --include=Program.cs` | Api `const string serviceName = "blocks-os-net-react"`; workers `blocks-os-worker`, `blocks-data-worker`, `blocks-logic-worker`, `blocks-localization-worker`, `blocks-monitor-worker`, `blocks-logic-scheduler-worker`, `blocks-logic-mailboxsync`, `blocks-lmt-managedservice-worker`, `blocks-os-lmt-cold-archive-restore-worker` (today's names, ledger Tasks 7, 13, 15, 17, 21–23) |
| Domain services and shared libraries as listed | `ls server/src/DomainServices server/src/Shared` | the 13 `<Name>.DomainService` projects; `Blocks.Hosting`, `Blocks.Distributed`, `Blocks.DataAccess`, `Blocks.Notifications`, `Blocks.Secrets`, `Blocks.Lmt` (+ `DataGateway.GraphQL`, `DataGateway.Rest` per design §5). The temporary `Logic.*` homes of Phase 5 are gone |
| One driver package `SeliseBlocks.Driver.OS` 5.0.0; Storage surface = `StorageDriver.OS` 4.2.0; Secrets separate; no dependency on Distributed/Notifications/Hosting; old driver packages get no new version | `Drivers.Tests`: `StoragePublicApiTests`, `LocalizationPublicApiTests`, `MonitorPublicApiTests`, `PackageDependencyTests`, `DriverRegistrationTests`, `NoStorageDriverPackageTests`; `Blocks.Driver.csproj` | `PackageId SeliseBlocks.Driver.OS`, `Version 5.0.0`; `SeliseBlocks.Secrets.OS` 4.2.0 from `Blocks.Secrets`. Ledger rulings (Task 11, driver layout): umbrella `Blocks.Driver` bundles `Storage.Driver`, `Eurolm.Driver`, `Observability.Driver` with their old assembly names |
| One secret document `blocks-secret-os-net-react`; every host loads only it; no host reads the five old documents; no tool or log prints a value | `Api.Tests` `HostSecretTests` (10 rows: Api + 9 workers, Task 26 `f9264c50`), `Workers.Tests` `HostSecretTests`, `Shared.Tests` `ServiceSecretDocumentTests`; `SecretsMerge.Tests` `OutputTests`; `grep -rnE '"blocks-secret-(os\|data\|logic\|localization\|monitor)"' server/src` | grep: 0 hits; `ServiceSecretDocument.Key = "blocks-secret-os-net-react"`; `AddServiceSecretDocument` called by all 10 host `Program`s |
| One version per NuGet package (central management); one `package.json` and lockfile for the client | `server/Directory.Packages.props` (`ManagePackageVersionsCentrally` true, 57 `PackageVersion`, no duplicates); `tools/Directory.Packages.props` imports it; `git grep '<PackageReference [^>]*Version='` (0 inline versions); `git ls-files \| grep package.json` | client: one `client/package.json` + `client/package-lock.json`. `e2e/` has its own (Playwright), as planned. **Finding F2:** `sandbox/src/Directory.Packages.props` is a second central file with two version deltas against server: `SeliseBlocks.Genesis.OS` 4.5.7 (server 4.6.4) and `Microsoft.Extensions.Hosting` 10.0.0 (server 9.0.2); its header comment still says the shared versions are equal and names Genesis 4.2.2 |
| No schema change breaks the old services (additive only) | `Workers.Tests` `InboundMailIndexTests` (partial unique index, duplicate fallback), `Monitor` `AtomicIncidentTests` (upsert, no new index), `SchedulerStorageTests` (own Hangfire database), `tools/env-setup.Tests` (insert-only permissions, twins added, old entries kept) | passed (Step 3) |
| Cut-off 2026-11-16 SHAs | `docs/import.md` | os `2405f4c1`, data `cc09fab2`, logic `cc53d938`, localization `4e776e76`, monitor `a01fd4f6`; `import/` deleted in `29586c9c` (`git log --diff-filter=D -- import`; `test -d import` → absent) |
| Ingress and gateway changes applied by devops; no task changes them | `docs/devops-handoff.md`; `deploy/gitops/` holds this repo's values files only (ledger Task 9 ruling: no commit to `l0-yml-argo-helm`) | no ingress or gateway file of another repo changed |
| Only main gitops pipelines (`ci-dev`, `ci-stg`, `ci_prod`) at switch-over | `ls .github/workflows`; actionlint | `ci-dev.yml`, `ci-stg.yml`, `ci_prod.yml`, plus `replicas-e2e.yml` (manual `workflow_dispatch`, test-only, deploys nothing) |

## Step 2: design sections and the tests that implement them

Test names are classes (C# `Class`, client `file.test.ts`, e2e `spec`). "Green" means passed in the Step 3 runs on this branch.

| § | What | Tasks | Tests | Status |
|---|---|---|---|---|
| 5 | Target layout | 1, 5–24 | build of `server/Blocks.slnx` (67 projects); `Api.Tests` `ServiceProviderTests`, `HostTests`; `ls` of `Hosts/`, `DomainServices/`, `Shared/`, `Drivers/`, `client/`, `e2e/`, `sandbox/`, `deploy/`, `tools/`, `docs/` | green. Ruling (ledger, Task 8): os console code stays at `client/app/*`, not `modules/os` |
| 6.1 | Order of the fold | phases 0–5 | per-phase PRs #1, #2, #3 merged into `dev`; per-area counts (ledger Task 26): os 2792, data 3779, logic 4968, localization 2409, monitor 825 = cut-off | green |
| 6.2 | Renames | 5, 10, 15, 16, 18 | build; message/queue names: `MessageCompatTests` (+ data, logic, monitor, scheduler); `StoragePublicApiTests` (Storage keeps its namespaces); `MailBoxSyncPollerTests` (renamed class) | green |
| 6.3 | Duplicates | 5, 10, 18, 19, 20 | `IdentifierParityTests`, `DedupeParityTests`, `PackagedParityTests` (logic `Deployment/*` on `IReleaseDriverService` 4.0.5), `SenderParityTests`, `SenderThrottleTests`, `SenderPublishFailureTests`, `AddBlocksDataAccessOnceTests`, `BlocksDataAccessKeepHiddenTests`, `LogicSchemasTests`, `KeepHiddenSetTests` | green |
| 6.4 | Build | 1, 9 | one `Directory.Packages.props` (Step 1), one `.editorconfig`; every Dockerfile has `icu-libs` and `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false` (`grep`, 10/10), `tzdata` in Api, logic, scheduler; `LogicWorkerDeployTests`, `SchedulerGuardTests` | green; sandbox version deltas (F2) |
| 6.5 | Published packages | 11, 15, 16 | `Drivers.Tests` (`StoragePublicApiTests`, `LocalizationPublicApiTests`, `MonitorPublicApiTests`, `PackageDependencyTests`, `DriverRegistrationTests`, `NoStorageDriverPackageTests`) | green |
| 7.1 | Routes | 3, 6, 12, 15, 16, 20, 26 | `EndpointParityTests`, `AreaRouteConventionTests`, `LegacyOsRouteRewriteTests`, `LegacyAreaRouteRewriteTests`, `LegacyRouteCoverageTests`, `DataGatewayRestRouteTests`, `HubTests`, `SesTests`, `SnsEventProcessorTests`, `AllowedApisTwinsTests` | green. **Finding F1:** Swagger "one document per area (fallback: a tag per area), operation ids unique per area" is not built: the Api serves Genesis's one `swagger/v1/swagger.json`, and the only test is that the Swagger paths answer without 404/5xx (`EndpointParityTests`) |
| 7.2 | How callers reach it | 3, 6, 27 | `LegacyOsTests`, `LegacyOsRouteRewriteTests`, `LegacyRouteCoverageTests`, `HostCookieTests`; `tools/alias-table.Tests` (`AliasTableGeneratorTests`, `AliasTableReviewTests`, `IngressInputTests`, `CliTests`) | green; the real alias tables wait for today's ingress files (devops) |
| 7.3 | Startup | 3, 6, 12, 15, 16, 20 | `ApiStartupTests`, `ServiceProviderTests`, `HostSecretTests`, `ApiMessagingTests` (Api binds no consumer), `HostTests` (tenant validation covers controllers, hub, GraphQL), `LogicAreaTests` (`Workflow:ExecutionLogs` collections), `tools/env-setup.Tests` (health-ping row) | green |
| 7.4 | Per-area HTTP behaviour | 3, 6, 12, 15, 16, 20, 26 | `AreaHeadersTests`, `AreaFormLimitsTests`, `PipelineParityTests`, `SpaFallbackTests`, `SpaFallbackGuardTests`, `ForwardedHeadersSetupTests`, `HostCookieTests`, `CspReportEndpointTests`, `WebhookRequestLimitsTests`, `LocalUploadRequestLimitTests`, `RuntimeConfigRewriterTests`, `LocalizationAreaTests` (Brotli/Gzip), `GraphQLDeprecationHeaderTests`, `ContentSecurityPolicyTests`; e2e `replicas/limits.spec.ts` (real Kestrel, Task 26) | green. The rate-limit item (`UserRateLimitPerSecond` = sum of the five) is a deployment value with no test: rollout precondition |
| 7.5 | Secret document | 3, 3b | `ServiceSecretDocumentTests`, `HostSecretTests` (Api + Workers), `AreaConfigurationTests`; `SecretsMerge.Tests` (`SecretsMergerTests`, `SourceReaderTests`, `DocumentWriterTests`, `OutputTests`) | green; `SecretsMerge write`/`check` per environment are devops/DB-owner runs |
| 7.6 | Settings from appsettings | 6, 12, 15, 16, 20 | `ConfigParityTests` (appsettings-only pass incl. Development), `AreaConfigurationTests` | green |
| 8.1 | Frontend stack | 8 | `client/package.json`: React ^19.2.8, TypeScript ~5.7, Vite ~6.4.3, Tailwind ^4.3.3, react-router ^8, TanStack Query ^5, zustand ^5, nuqs ^2.9, genesis-os ^4.5, Vitest ^4.1.5, MSW ^2; `@xyflow/react` and Monaco lazy (ledger Task 24); client typecheck | typecheck exit 0 |
| 8.2 | Layout | 8, 14, 15, 17, 24 | `lib/http-client.test.ts`, `lib/http/legacy-urls.test.ts` (unmocked URLs), `lib/runtime-env.test.ts`, `modules/*/nav.test.ts` | green |
| 8.3 | Routes | 14, 15, 17, 24, 25 | `router.coverage.test.ts` (every old console route has a new route and a resolver redirect, `old-routes.json`), `router.test.tsx`, `shell/go-route.test.tsx`, `modules/data/routes.routed.test.tsx`, `modules/logic/routes.test.tsx` | green except one flaky case in `modules/logic/routes.test.tsx` (F4). Ruling (ledger): area routes spread under `:itemId` with old relative paths; monitor under `/monitor` |
| 8.4 | Auth and runtime config | 8, 25 | `shell/launcher.test.tsx`, `shell/app-launcher.i18n.test.tsx`, `Api.Tests` `AllowedServicesTests`, `RuntimeConfigRewriterTests`, `RuntimeConfigTemplateTests`, `FrontendRuntimeValuesTests` | green. Ruling (ledger Task 25): launcher = 5 in-app area tiles; external apps through genesis's switcher |
| 8.5 | Frontend tests | 8, 14, 15, 17, 24 | the whole Vitest suite (Step 3); e2e suites moved to `e2e/<area>/` | Vitest 13,265 passed, 1 failed (flaky, F4), 4 skipped. The UI e2e suites need dev-IAM credentials and have not run against the new host (open item) |
| 9.1 | The nine worker hosts | 7, 13, 15, 17, 21–23 | `ConsumerTableTests` (os) and the logic/monitor/scheduler tables, `WorkerMessageConfigurationTests`, `LmtConsumerRegistrationTests`, `LmtWorkerHostTests`, `MailBoxSyncHostTests`, `MonitorHostProgramTests`, `Workers.Tests` `HostSecretTests`, `MessageCompatTests` | green |
| 9.2 | Scale-safe hosts | 4, 16, 17, 21–23, 26 | `Shared.Tests` `DistributedLockTests`, `LeaderLeaseTests`, `LeaderLeaseSafetyTests`, `DistributedSemaphoreTests`, `ClusterSignalTests`, `RedisOutageTests`; `HeartbeatTests`, `CrossProcessHeartbeatTests`, `MonitorLeaderServiceTests`, `HeartbeatConfigSignalTests`; `HangfireScaleOutTests`, `HangfireOccurrenceTests`, `ScheduleApplyTests`, `ScheduleWriteFenceTests`, `SchedulerReseedRetryTests`; `MailBoxSyncLockTests`, `MailBoxSyncRedisOutageTests`, `InboundMailIndexTests`; `DistributedAssistantConcurrencyGateTests`, `SenderThrottleTests`; `LmtRabbitMqQueueTests`; `BlocksActionIdempotenceTests`; e2e `replicas/concurrency.spec.ts` (state-based, Task 26) | green. Ruling (ledger Task 23): mailbox dedup stays tenant-wide as today (index `{MessageId}` partial `IsInbound`), not per mailbox |
| 10.1 | Cut-off and build-out | 1 | `docs/import.md` (five SHAs), `tools/import.sh`; `import/` deleted (`29586c9c`, counts reconciled in `9de6cedc`); `docs/hotfix-log.md` | done; no test applies (record) |
| 10.2 | Switch-over | 27 | `docs/rollout.md` (steps, rollback, preconditions); `tools/env-setup.Tests` `ReverseTests`, `HostGuardTests`; prod Api at 0 replicas until switch-over (`e9c76fb`) | tool tests green; the switch-over itself is devops/team |
| 10.3 | Data to set up | 27 | `tools/env-setup.Tests` (`AllowedApisTwinsTests`, `HealthPingRowsTests`, `LocalizationPermissionsTests`, `PreflightTests`, `HostGuardTests`, `ReverseTests`: the scripts and the read-only `preflight.js` against a `mongo:8` container) | green; stg/prod runs are DB-owner items |
| 10.4 | Hotfixes | — | `docs/hotfix-log.md` | process only, no test possible (F3) |
| 11 | Testing | 2, 26, each task | `EndpointParityTests`; host tests above; parity tests above; scale tests above; route coverage; two-replica e2e `e2e/replicas/*.spec.ts` 35/35 (local compose, Task 26) | green; "e2e against dev, all five areas, two replicas" not run (needs a dev deploy and dev-IAM credentials; open item) |
| 11.1 | Live-client compatibility gate | 28 | `tools/CompatReplay.Tests` (`ComparerTests`, `ReplayTests`, `CorpusBuilderTests`, `BuildCorpusScanTests`, `GetWriteScanTests`, `GetWriteScannerReceiverTests`, `AccessLogImporterTests`, `AcceptedDifferencesFileTests`, `RouteExtractorTests`) | tool green; the stg run is the gate (devops/team) |

### Findings

- **F1 (§7.1 Swagger).** One Swagger document per area (or one tag per area) with operation ids unique per area is not
  implemented or tested. The Api serves Genesis's single `swagger/v1/swagger.json`; `EndpointParityTests` only checks
  that `/swagger`, `/swagger/index.html` and `/swagger/v1/swagger.json` answer without 404 or a server error. No ledger
  ruling covers it.
- **F2 (Global Constraint "one version per NuGet package", §6.4).** `sandbox/src/Directory.Packages.props` pins
  `SeliseBlocks.Genesis.OS` 4.5.7 and `Microsoft.Extensions.Hosting` 10.0.0, against 4.6.4 and 9.0.2 in
  `server/Directory.Packages.props`. The sandbox is logic's separately deployed FunctionRunner (design §5) and its file
  documents the Hosting delta, but not the Genesis one; its header comment is stale (says Genesis 4.2.2 and "the same
  version" as server).
- **F3 (§10.4 Hotfixes).** A manual process; `docs/hotfix-log.md` exists. Nothing to test; listed only because the rule
  says every section without a passing test is listed.
- **F4 (§8.3, client test flake).** `client/app/modules/logic/routes.test.tsx` › "schedule list row opens the
  schedule's page" failed in the full Vitest run and 3 of 8 runs of the file alone: at line 199 the element
  `findByText("0 2 * * *")` returned is no longer in the document when `toBeInTheDocument()` checks it (likely a re-render
  of the detail page in between; not investigated further). Unchanged since `116b1f70` (Task 24), so it predates this
  merge; in the full run the route assertions before it (href and route branch) passed. Test-only fix needed (for example assert inside `waitFor`).
- Sections whose tests pass here but whose final proof needs an environment (not findings, they are in the checklist):
  §7.2 real alias tables, §7.5 `SecretsMerge check`, §10.2/§10.3 preflight and switch-over, §8.5/§11 e2e against dev,
  §11.1 stg compatibility gate.

## Step 3: tasks, commits and runs

### Tasks 1–28 and their commits

Every SHA below is in this branch's history (`git log --format=%H HEAD`, checked one by one). Ranges are from the ledger.

| Task | Commits / branch | Review |
|---|---|---|
| 1 Repo, import, root build files | `d0ac395..7a5c15c` (`001db59`, `7a5c15c`) | clean |
| 2 Endpoint snapshot | `7a5c15c..4cc5341` (`795aef1`, fix `4cc5341`) | clean after 1 fix round |
| 3 Blocks.Hosting | `4cc5341..0f87431` (`4b2aa8f`, `c4dd106`, fix `0f87431`) | clean after 1 fix round |
| 3b SecretsMerge | `0f87431..67ad48d` | clean |
| 4 Blocks.Distributed | `67ad48d..38fc9c4` (`96afce3`, fix `38fc9c4`); CI flake fix `fd86570` | clean after 1 fix round |
| 5 os domain services | `38fc9c4..7b3955d`; finishing `6654aa2` | Phase 1 combined review |
| 6 Api host, os area, parity | `7b3955d..16bb42e` (`d5f2a7f`, `4ad00ed`, `7a87e31`, `086dc97`, `a203482`, `85514a0`; fix `054d1f8`, `3090363`, `8076b41`, `16bb42e`); later `09b57aa` (area config precedence), `616ef37` (legacy resolver), `9a359c6` | clean after 1 fix round |
| 7 os workers | `feat/phase-1-workers` `7b3955d..eeb8a1a` (`8e7a3ed`, fix `eeb8a1a`) | clean after 1 fix round |
| 8 Console base, e2e base | `feat/phase-1-client` `38fc9c4..c952a20` (`6593769`, fix `c952a20`) | clean after 1 fix round |
| 9 CI pipelines | `feat/phase-1-ci` `90e7962`; `06a07b8` (images.json), `e9c76fb` | Phase 1 combined review |
| 10 DataGateway and Storage | `ccbe835` | Phase 2 combined review |
| 11 Driver + Secrets packages | `208643e`, `9a5b8dd`; fix `af68768`, `ddd177c`, `2af23c2` | clean after 1 fix round |
| 12 Data area | `feat/phase-2-data-b` `7e1f7e3..7c5004b`; fix to `f69f8f2` | clean after 1 fix round |
| 13 Data.Worker | same branch (`7e1f7e3..7c5004b`) | Phase 2 B review |
| 14 Data console, e2e | same branch; fix `f69f8f2` | Phase 2 B review |
| 15 Localization | stage A `feat/phase-3-localization` `76eaec1`, fix `cc52e34`; stage B `b801f61..d7b3864`, fix `d3baf43`, `9bf08d8`, `55b8b24`, `fa70530`, `e9e79c4` | approved after 1 fix round |
| 16 Monitor domain + area | stage A `aef0011`, fix `4c52234`; stage B `feat/phase-4-monitor-b` to `4866a29` | approved |
| 17 Monitor.Worker, console, e2e | `feat/phase-4-monitor-b` (`d00ef94`, ..`4866a29`); fix `fa0fb99..047edc9` | approved (Opus) |
| Phases 2–4 combined | `feat/phase-2-4` `bd582cc`; fix `cb8e580`, `70d3784`, `b1cbaac`, `934b9f8`, `b63eb93`; CI `ad73e1e9`, `f06d5064`; PR #3 `6e387ec2` | approved (Opus) |
| 18 Logic domain services, Common split | stage A `feat/phase-5-logic` (`1ff40e4`, `895a021`, `cd503d7`, `8145d68`, `41fec27`); B1 `feat/phase-5-logic-b` (`c77f1a2`..`e333876`) | combined review; B1 approved after fix |
| 19 Dedupe CloudConfiguration, Identifier | B1 fix `6ebed9b`, `fe0fdee`, `cbb02bc`, `2f95a9a` | approved |
| 20 Logic area | `feat/phase-5-logic-area` (`836eb27`, `d59a930`, `fb85443`, `c4aa52b`, `4d86a77`); fix `feat/phase-5-logic-area-r2` (`51bd66a3`, `fffbdc7a`, `94530d9b`, `305fc2d7`, `1cc78a04`, `5588873b`) | approved after 1 fix round |
| 21 Logic.Worker | `feat/task-21-logic-worker` `532bf36..8878159` | approved (Opus) |
| 22 Scheduler.Worker | `feat/task-22-scheduler` (`74b8043`, `ba310c2`), fix `9d550a1..4f0eb0f`, r2 `3786398a`, `211a3094`, `7dd9eac1` | approved after 2 fix rounds |
| 23 MailBoxSync.Worker | `feat/task-23-mailboxsync` (`0d678d5`, `e68e72e`, `588575d`, `7c83450`, ruling `b51c359`), r2 `4da8615`, `4b3e7c1`, `8694c8b` | approved |
| 24 Logic console, e2e, sandbox | `feat/task-24-logic-console` (`207fc2c`, `881f83c`, `9f88f6e`, `279bafb`), r2 `6d235d9..116b1f7`, r3 `e3fa409` | approved after 2 fix rounds |
| 25 Old console URLs, launcher | `feat/task-25-launcher` `3bfc7da`, fix `5512cef`, `647c3db`, `7ea335e` | approved |
| Phase 5/6 integration | `feat/phase-5-6` `a1818db1` (9 merges + fix list) | reviewed (Opus); findings R1–R5 done in Task 26 |
| 26 Full parity, host tests, two-replica e2e, delete import/ | `feat/task-26-parity`: `3d2799e3`, `31156968`, `32b3e3e6`, `f27a35ca`, `e1b0311b`, `f9264c50`, `6b87a7e6`, `f0fdd866`, `29586c9c`, `9de6cedc`; fix `f7adc239`, `f19e9d13`, `d535c87d`, `5af343f6` | approved (Opus re-review) |
| 27 Switch-over tooling, runbook | `feat/phase-6-switchover` (`14a7526`, `e941f40`, `aa69d92`, `0fb2e10`), fix `f650411`, `da48f0e`, `a1efea1`, `670df65`, `f4878be`, r3 `3b7044d` | approved after 3 fix rounds |
| 28 Compatibility suite | `feat/phase-6-compat` (`e776ac6`, `46fbaff`, `4f5d74d`), fixes `7113c25..5b32630`, `5278aec`, `09afd7b`, r3 `f9e722a`, `00b8fc4`, `664ca35`, r4 `047a964`, `61b93cd`, `0833521`, `312c4f2`, `0e95a29` | accepted after 4 fix rounds (ledger ruling) |

The plan's per-step checkboxes live in the vault plan; the ledger records each task's completion with the commits above.

### Runs on this branch

Environment for every run: `TMPDIR` inside the worktree, rootless Docker (`DOCKER_HOST=unix:///run/user/1000/docker.sock`,
`TESTCONTAINERS_DOCKER_SOCKET_OVERRIDE`), `docker volume prune -f` after (423.7 MB reclaimed), free disk 8.0 GB before,
9.2 GB after.

**1. Server solution.** `dotnet test server/Blocks.slnx -m:3 --disable-build-servers --logger trx` → exit 0.
**23 projects, 16,670 tests: 16,570 passed, 0 failed, 100 skipped.**

| Project | Passed | Failed | Skipped |
|---|---|---|---|
| `Api.Tests` | 2124 | 0 | 0 |
| `Workers.Tests` | 585 | 0 | 0 |
| `Shared.Tests` | 794 | 0 | 0 |
| `Drivers.Tests` | 21 | 0 | 0 |
| `Cloud.DomainService.Tests` | 15 | 0 | 0 |
| `Configuration.DomainService.Tests` | 1077 | 0 | 0 |
| `Identifier.DomainService.Tests` | 713 | 0 | 0 |
| `DataGateway.DomainService.Tests` | 2443 | 0 | 0 |
| `Storage.DomainService.Tests` | 769 | 0 | 0 |
| `Localization.DomainService.Tests` | 2117 | 0 | 0 |
| `Monitor.DomainService.Tests` | 646 | 0 | 0 |
| `Workflow.DomainService.Tests` | 1394 | 0 | 3 |
| `Functions.DomainService.Tests` | 1116 | 0 | 0 |
| `Mail.DomainService.Tests` | 380 | 0 | 1 |
| `Notification.DomainService.Tests` | 300 | 0 | 0 |
| `Proxy.DomainService.Tests` | 699 | 0 | 0 |
| `Scheduler.DomainService.Tests` | 197 | 0 | 0 |
| `Blocks.FunctionRunner.Tests` (sandbox) | 752 | 0 | 96 |
| `AliasTable.Tests` | 65 | 0 | 0 |
| `CompatReplay.Tests` | 256 | 0 | 0 |
| `EndpointSnapshot.Tests` | 16 | 0 | 0 |
| `EnvSetup.Tests` | 55 | 0 | 0 |
| `SecretsMerge.Tests` | 36 | 0 | 0 |

The 100 skipped are opt-in tests: 96 sandbox tests that need a Docker engine set up for the runner or are
performance runs (`EventRunQueueTests`, `FleetCapacityTests`, `FunctionConcurrencyTests`, `ArtifactResolutionTests`, ...),
and 4 performance tests (`LogicFilterV2PerformanceTests` 2, `ActionIamUserV2PerformanceTests` 1,
`MailMappingPerformanceTests` 1). None of the test classes named in Steps 1 and 2 was skipped; every class named there
appears in the trx results (checked by name).

**2. Every `tools/*Tests` project, alone.** `dotnet test tools/<project> -m:3 --disable-build-servers` → each exit 0:
`AliasTable.Tests` 65/65, `CompatReplay.Tests` 256/256, `EndpointSnapshot.Tests` 16/16, `EnvSetup.Tests` 55/55 (mongosh
through a `mongo:8` container), `SecretsMerge.Tests` 36/36. (They are also in `Blocks.slnx`, so run 1 counts them too.)

**3. Client.** `npm --prefix client test -- --maxWorkers=2` → exit 1: **1,222 files, 13,270 tests: 13,265 passed,
1 failed, 4 skipped.** The failure is `app/modules/logic/routes.test.tsx` › "schedule list row opens the schedule's
page" (line 199, `expect(await screen.findByText("0 2 * * *")).toBeInTheDocument()`: "element could not be found in the
document"). Alone, that file failed 3 of 8 runs (`npm --prefix client test -- --maxWorkers=2
app/modules/logic/routes.test.tsx`), so it is flaky, not load-only. The file has not changed since Task 24's fix round
(`116b1f70`) and this merge touched no client file: a pre-existing flake (finding F4).

**4. Client typecheck.** `npm --prefix client run type-check` (`tsc -b --noEmit`) → exit 0, no errors.

**5. actionlint.** `docker run --rm -v <worktree>:/repo -w /repo rhysd/actionlint:latest -verbose` (actionlint 1.7.12)
→ exit 0, "Found 0 errors in 4 files" (`ci-dev.yml`, `ci-stg.yml`, `ci_prod.yml`, `replicas-e2e.yml`).

**6. Two-replica Playwright suite.** Not rerun (see "The dev merge"): 35/35 on a fresh stack at `5af343f6` (ledger,
Task 26 fix round).

### Not run from here (devops / database owner)

No stg access and no credentials here, and none may be entered. Exact commands, from `docs/rollout.md` ("Tools") and
`tools/SecretsMerge/Cli.cs`:

- **`SecretsMerge check` in stg** (connection string from a prompt or a secret file, never on the command line):

      read -rs -p "SECRETS_MERGE_MONGO: " SECRETS_MERGE_MONGO && export SECRETS_MERGE_MONGO
      export SECRETS_MERGE_ROOT_DB=<root database>
      dotnet run --project tools/SecretsMerge -- check

  Exit 0 = clean; 1 = drift, unresolved keys or missing document; 2 = usage or connection. Prints key names only.

- **`preflight.js` in stg** (read-only):

      read -rs -p "ROOT_MONGO_URI: " ROOT_MONGO_URI && export ROOT_MONGO_URI
      export ROOT_DB=<root database> SNAPSHOT_DIR=server/tests/Api.Tests/Parity/snapshot
      mongosh --nodb --quiet --file tools/env-setup/preflight.js

  Must print `preflight clean` (exit 0), and again just before rollout step 3.

## Before switch-over

One list; details live in [follow-ups](follow-ups.md), [devops handoff](devops-handoff.md),
[compatibility](compatibility.md) and [rollout](rollout.md).

- [ ] **Repo Actions secrets.** blocks-os-net-react has no Actions secrets; the dev pipeline fails at Azure login. An
      org/repo admin adds the repo secrets and grants the org secrets (ledger, after PR #2), then re-runs `ci-dev`.
- [ ] **CSP storage hosts in stg/prod.** Set `Csp__ExtraFrameSrc` and `Csp__ExtraMediaSrc` to the real storage origin
      per environment; stg/prod files carry `""`, so file previews are blank until set ([devops handoff](devops-handoff.md), data section, switch-over blocker).
- [ ] **CompatReplay denials review.** A person reviews the 55 conservative GET denials (23 + 32) before the stg run
      ([follow-ups](follow-ups.md), owner to assign).
- [ ] **e2e suites need dev-IAM credentials.** The os/data/logic/localization/monitor UI suites have not run against the
      new host ([follow-ups](follow-ups.md), owner to assign).
- [ ] **Full-real-image replicas run.** The manual `replicas-e2e.yml` workflow (real image per worker) has never run
      (Task 26 used compose-only worker images except Os.Worker).
- [ ] **N3: replicas workflow runner.** The runner's disk and memory for `replicas-e2e.yml` are unverified.
- [ ] **Logic hub and `Language/Gets` client base URLs.** genesis-os builds these URLs itself: the hub at
      `${BLOCKS_LOGIC_BASE_URL}/api/NotificationHub` (WebSocket) and `/api/Key/GetUilmFile` and `/api/Language/Gets` on
      the localization origin (its i18n `baseUrl`). Per environment, set `FrontendRuntime` `BLOCKS_LOGIC_BASE_URL` and
      `BLOCKS_LOCALIZATION_BASE_URL` to the os host (the Api's legacy rewrite routes the paths to logic and
      localization), or keep them on the old hosts with those paths in their alias tables and WebSocket allowed
      ([devops handoff](devops-handoff.md): "Legacy os-host paths", "Logic area in the Api", "Permanent aliases").
- [ ] **`SecretsMerge write` then `check` clean** in each environment (commands above).
- [ ] **`preflight.js` clean** in each environment, again before step 3 (commands above).
- [ ] **stg compatibility gate** (design §11.1): zero unexpected differences and every live client suite green before
      prod step 3 ([compatibility](compatibility.md) checklist).
- [ ] **Ingress files and alias tables** from today's ingress definitions; gateway retarget; os-host ingress floors
      ([devops handoff](devops-handoff.md), "Switch-over: what devops applies"). `DownloadFilesControllerUrl` and data's
      `NotificationServiceUrl` repointed ([devops handoff](devops-handoff.md), data section).
- [ ] **Rollout preconditions** in [rollout](rollout.md): OIDC redirect URI, LMT registration, `BLOCKS_VAULT_TYPE`,
      in-cluster callers ([in-cluster callers](in-cluster-callers.md)), `UserRateLimitPerSecond` = sum of the five.
- [ ] **F4: fix the flaky client test** `modules/logic/routes.test.tsx` (schedule row case) so `npm test` is green in CI.
- [ ] **Findings F1, F2** above: decide (build per-area Swagger or accept one document; align or document the sandbox
      Genesis version).
- [ ] **M1: history note.** `import/` was deleted in `29586c9c` (titled as two test fixes), and the commit titled
      "remove import/" (`9de6cedc`) only reconciles docs and counts; the tests of `29586c9c` fail on their own. History
      was kept as it is (no rewrite); a bisect across these commits may stop there.
- [ ] Remaining follow-ups in [follow-ups](follow-ups.md) (workflow import redelivery, function `IdempotencyKey` index,
      SNS TopicArn pin, sandbox VM deploy workflow, genesis `AppSwitcher` upstream proposal) and accepted differences in
      [compatibility](compatibility.md).
