# Test exclusions

No test is excluded for reading old repo files.

The os Api-side host-level tests moved to `server/tests/Api.Tests` in Task 6 (`Os/**`; the console security tests
for `StyleNonce`, `ContentSecurityPolicy` and `SpaFallbackGuard`, which now live in `Blocks.Hosting`, in `Hosting/`).

Moved in Task 7 to `server/tests/Workers.Tests/`: every worker-side os test (`Worker/**` except
`PeriodicPingBackgroundServiceTests`, which `Shared.Tests/Hosting` already covers for the one shared
`Blocks.Hosting` copy of the service; the worker halves of `WebhookWiringTests`, `BuiltInNotificationActionTests`
(`MigrationFailedNotificationTests`) and `OsRepositoryDenialTests` (`UpdateResourceUsageConsumer`)).

## Localization (Phase 3 stages A and B)

Cut-off count (`import/blocks-localization/server/XUnitTest`, run on a copy): 2409 tests. Stage A moved 2069 to
`Localization.DomainService.Tests`; the other 340 were host-level and are accounted for here (stage B):

| Where | Tests | Result |
|---|---|---|
| `Api/Controllers/*` (8 controller test files + helper) | 194 | moved to `Api.Tests/Localization/Controllers` (same tests, namespaces renamed) |
| `Worker/ConsumerTests`, `DuplicatePreventionConsumerTests`, `EuroLMEnvironmentDataMigrationEventConsumerTests`, `GenerateUilmFilesWebhookBodyTests` | 36 | moved to `Workers.Tests/Localization` |
| 3 permission tests inside `DuplicateKeyHandlingTests`, `UilmContentMigrationTests.Endpoint_PassesTheBodysTask_6_5` | 4 | moved to `Api.Tests/Localization/Controllers/KeyControllerRoutesTests` |
| `UilmMaintenanceServiceTests.Consumer_PassesTheSchedulePayloadToTheService` | 1 | moved to `Workers.Tests/Localization/MaintenanceConsumerTests` |
| `Api/ServiceRegistryTests` (1), `Worker/ServiceRegistryTests` (1) | 2 | excluded: the two drifted registries became one `AddLocalizationServices`, covered by `AddLocalizationServicesTests` (stage A) |
| `Api/GlobalApiRoutePrefixConventionTests` | 2 facts | excluded: the class is gone (the area route convention in `Blocks.Hosting` plus Genesis's `api/` prefix replace it; `EndpointParityTests` row `localization` covers the routes) |
| `Worker/PeriodicPingBackgroundServiceTests` | 20 (12 facts + 8 rows) | excluded: `Shared.Tests/Hosting` already covers the one shared `Blocks.Hosting` copy |
| `Api/Middleware/SpaShellTests` (14 = 6 facts + 8 rows), `Api/Middleware/SecurityHeadersMiddlewareTests` (5), `Api/Security/StyleNonceTests` (32 = 11 + 21), `Api/Security/ContentSecurityPolicyTests` (32 = 24 + 8) | 83 | excluded: they test localization's own copies of the console security classes, which no longer exist; the one shared copy in `Blocks.Hosting` has its tests in `Shared.Tests/Hosting` and `Api.Tests/Hosting` |

Arithmetic: the moved tests are 194 + 36 + 4 + 1 = 235 (counted by running them). The excluded files hold 2 + 1 + 1 + 20 + 14 + 5 + 32
+ 32 = 107 (every `[Fact]` is 1, every `[InlineData]` row is 1; no `[MemberData]`, `[ClassData]`, `Skip` or commented-out
attribute in them). 235 + 107 = 342 against 340 (2409 - 2069): 2 tests more than the stage A figure.

**Settled in Task 26 by running the cut-off suite** (`git archive 001db596`, built and run with a Mongo on
localhost:27017 and the `testdata/glossary` vectors next to it): 2,409 results, of which the host-level files above
give exactly 342 (controllers 194, worker 36, the 4 + 1 single tests, registries 2, route convention 2, ping 20,
console security 83). So the other 2,409 - 342 = **2,067** moved to `Localization.DomainService.Tests`, not 2,069: the
stage A figure was the new project's run count, 2 higher than the old tests it took. Every one of the 2,067 is found by
class and test name (or, for renamed classes, by test name) among the new solution's results. Final row:
**2,409 = 2,067 + 235 moved + 107 excluded.** (Without the vectors file the old suite reports 2,367: its
`ValidationVectorTests` theory gives 2 results instead of 44.)

## Os (Tasks 6 and 7; counted in Task 26)

Cut-off count (`import/blocks-os/server/XUnitTest` at `001db596`, built and run in Task 26): **2,792** results, all
passing. (`dotnet test --list-tests` shows 2,773 because it lists a non-serializable `[MemberData]` theory once; a
static count gives 2,714 cases plus 28 data-driven theories.)

| Where | Tests | Result |
|---|---|---|
| everything except the row below | 2,772 | moved (domain service test projects, `Api.Tests/Os`, `Api.Tests/Hosting`, `Workers.Tests`) |
| `Worker/PeriodicPingBackgroundServiceTests` | 20 | excluded: `Shared.Tests/Hosting` covers the one shared `Blocks.Hosting` copy |

Check: 2,725 of the 2,792 results match a new result by class and test name; the other 67 are theory rows whose
arguments name old types (`typeof(BlocksOs.Api.Controllers.…)`, `LmtColdArchiveRestoreWorker.Consumers.…`) and run
under the new names with the same row counts: `NamedPermissionProtectionTests` 58 (60 in both), `LmtConsumerRegistrationTests`
5 (8 in both), `ProjectPolicyCoverageTests` 3 (3 in both), and `OsRepositoryDenialTests.UpdateResourceUsageConsumer_Denied_DoesNotWrite`,
now `Workers.Tests` `UpdateResourceUsageConsumerDenialTests` (the other 6 rows stay in `Identifier.DomainService.Tests`).
**2,792 = 2,772 moved + 20 excluded.**

New tests are not counted here.

## Monitor (Tasks 16 and 17)

Cut-off count for blocks-monitor `XUnitTest`: 825 (824 passed, 1 timing-sensitive `DatabasePlacementDiagnosticsTests` case
failed there on this machine). 825 = 765 moved + 60 excluded.

Moved (765):
- `server/tests/Monitor.DomainService.Tests` (stage A): 614 of the 622 moved there, after the 8 exclusions below.
  `HealthCheckServiceTests.StartAsync_WithDueTask_DequeuesAndProcessesIt` now expects the monitor to stay queued one
  deadline ahead (the checker runs in Monitor.Worker; the ping that ends an outage reaches the Api and cannot requeue it),
  and it and `DueTask_WithAPingRecordedByAnotherProcess_*` load the monitor from the database before forcing it due (the
  checker drops a task whose monitor is not active). Two `HealthIncidentServiceTests` expect the atomic upsert instead of
  `InsertOneAsync` (`CreateIncidentAsync_WhenInsertThrows_SwallowsError`, `CreateIncidentAsync_CredentialFailure_*`).
- `server/tests/Api.Tests/Monitor/Controllers` (stage B): `HealthControllerTests` 11, `MonitorControllerTests` 85,
  `MonitorControllerExportTests` 3 (from `Monitor/UptimeReportTests.cs`). Three `MonitorControllerTests` read the old
  host's files and now read the merged ones: `ProgramRegistersTheReleaseDriverBeforeBuildingTheApp` (SharedRegistrations),
  `ProgramLoadsOnlyMonitorSecretConfigurationOnce` (the one service document), `ReleaseDriverPackageIsPinnedTo403`
  (one version per package: ReleaseDriver.OS 4.0.5, Genesis.OS 4.6.5).
- `server/tests/Api.Tests/Hosting/Monitor` (stage B), monitor's copies of code that is Blocks.Hosting's now:
  `ContentSecurityPolicyTests` 25 (the one console's policy keeps monitor's `object-src 'none'`), `SpaShellTests` 14
  (10 unit; the 4 of `WriteAsync`/`InvokeAsync`, now `MapSpaFallback`, through the Api), `SecurityHeadersMiddlewareTests`
  4 (through the Api: the class has no public `Apply`/`InvokeAsync`).
- `server/tests/Workers.Tests/Monitor` (stage B): `MonitorConfigurationUpdateConsumerTests` 4 (the reconcile-then-reload
  they test is the leader's `MonitorLeaderService.ReloadAsync` now), `MonitorSchedulerBackgroundWorkerTests` 2 (against
  `MonitorLeaderService`), `HostProgram_RegistersBlocksSecretsAfterApplicationServices` 2 (merged Api and Monitor.Worker)
  and `VerioSystemSettings_StoresApiKeyAndBaseUri` 1 (the Blocks.Hosting class).

Excluded (60):
- `Monitor/MonitorPingRepoServiceTests` (6) and `MonitorPingServiceTests.GetPingLogsByDateRangeAsync_WhenLogsExist_ReturnsThem`
  (1): `MonitorPingRepoService` is removed (design 9.2, dead `MonitorPingLogs` read). Nothing has written
  `MonitorPingLogs` since ping logs were cut, so `GetMonitorResponseTime` answers its empty-range response without the read.
- `Health/HealthCheckServiceTests.cs` class `HealthCheckBackgroundWorkerTests` (1, `ExecuteAsync_InvokesHealthCheckServiceStart`):
  `HealthCheckBackgroundWorker` is deleted. It ran the health-check loop without the leader lease; Monitor.Worker's
  `MonitorLeaderService` runs `HealthCheckService.StartAsync` under the lease (`Workers.Tests/Monitor`).
- `Api/Security/StyleNonceTests` (32): `StyleNonce` is one class in Blocks.Hosting, the same code as monitor's, and the same
  32 tests (identical apart from the namespace) already run in `Api.Tests/Hosting/StyleNonceTests`.
- `Worker/PeriodicPingBackgroundServiceTests` (20): as for os, `Shared.Tests/Hosting` covers the one Blocks.Hosting copy of the
  service (monitor's copy had the same body).

### Monitor console (Vitest, `client/app/modules/monitor`)

Old suite: 48 test files, 524 `it`/`test` call sites (counted statically; the old client has no `node_modules` here). Moved:
38 files, 427 call sites, next to what they test; the module runs 531 tests (`it.each` expanded) plus the new URL,
path, router-mount and nav tests. Dropped: 10 files (90 call sites) and 7 call sites inside moved files.

| Dropped file | Cases | Reason |
|---|---|---|
| `use-github-info.test.tsx` | 20 | tests dead code (GitHub info hook, design 3.4) |
| `github-info.service.test.ts` | 21 | tests dead code (GitHub info service) |
| `providers.service.test.ts` | 7 | tests dead code (GitHub OAuth helper) |
| `misc-utils.test.ts` | 1 | tests the dead breadcrumb util of the old router |
| `use-toast.test.tsx` | 16 | monitor's copy of the toast hook is not carried; the merged hook has its own tests |
| `lib/error.test.ts` | 13 | tests genesis-os itself, not monitor code |
| `lib/resolve-env.test.ts` | 4 | tests genesis-os itself, not monitor code |
| `lib/utils.test.ts` | 4 | the old `cn`; the merged `lib/utils` has its own tests |
| `lib/monitor-origin.test.ts` | 1 | tests the old console's `public/runtime-config.js`, which is not carried |
| `providers/query-provider.test.tsx` | 3 | the old console's query provider is not carried (the merged app's is used) |

Dropped inside moved files (7):
- `constants.test`: the 2 cases of the deployment and migration endpoint constants (dead, design 3.4) and the 3 cases of
  the old `getNavigationMenus` (replaced by the module's `nav.ts`, tested in `modules/monitor/nav.test.ts` and
  `constants/navigation-menus.test.ts`).
- `coverage-extras` (now `layouts/monitor-layout.test.tsx`): the 2 cases of `serviceInstances` and of the models barrel,
  both of the old app shell, not carried.

## Data (Task 10)

Cut-off count for blocks-data `XUnitTest`: 3779 (3778 pass; `ContentSecurityPolicyTests.ShippedIndexHtml_CarriesTheNoncePlaceholderAndTheShim`
fails at the cut-off because it needs the client build, and is an Api test).
Moved: 2438 in `DataGateway.DomainService.Tests` + 738 in `Storage.DomainService.Tests` = 3176.

- Excluded: none in Task 10. `ObjectListingService` and its 20 tests are kept (the package surface must equal `StorageDriver.OS` 4.2.0).

### Data, Tasks 12 to 14: the 603 tests that were waiting for the Api and the worker

Moved to `server/tests/Api.Tests/Data/` (namespace `Api.Tests.Data`) and `server/tests/Workers.Tests/Data/` (namespace
`Workers.Tests.DataHost`, so `Data.Worker.*` still resolves): 553 (Api.Tests 466, Workers.Tests 87). Adapted, not excluded:
`ContentSecurityPolicyTests` and `StyleNonceTests` now run against the one `Blocks.Hosting.Web` copy (data's `default-src 'self' blob:`
is no longer asserted: the one policy has `default-src 'self'`, and previews use the storage hosts in `Csp:ExtraFrameSrc` /
`ExtraMediaSrc`; data's `object-src 'none'` is asserted again, the one policy keeps it; see docs/devops-handoff.md), and
`ShippedIndexHtml_CarriesTheNoncePlaceholderAndTheShim` runs against the merged console's `client/index.html` and passes.
Paths that the tests parse use `GatewayPaths.Prefix` (`/api/data/gateway`); the REST route and filter tests host the controllers
under the area convention. The mixed files are split by what they touch: `BuiltInNotificationCallSiteTests` (Api) and
`BuiltInNotificationConsumerCallSiteTests` (worker), `DataSourceErrorAndStartupTests` (worker; it never touched an Api type).

Excluded, 50, each with its reason:

| Test file | Tests | Reason |
|---|---|---|
| `Api/Middleware/SecurityHeadersMiddlewareTests` | 4 | tests data's own `SecurityHeadersMiddleware` class, replaced by `Blocks.Hosting` (`AreaHeaderPolicy.SetIfAbsent`); covered by `Shared.Tests/Hosting/AreaHeadersTests` |
| `Api/Middleware/SpaShellTests` | 15 | tests data's own `SpaShell` class, replaced by the one `Blocks.Hosting.Web.SpaShell`; covered by `Shared.Tests/Hosting/SpaFallbackTests` and the `ConsoleShellTests` |
| `Worker/PeriodicPingBackgroundServiceTests` | 20 | the one `Blocks.Hosting` copy of the service is covered by `Shared.Tests/Hosting/PeriodicPingBackgroundServiceTests` (as for os) |
| `Worker/MigrationCompletionEventConsumerTests` | 8 | the consumer is not carried: the old worker registered it but bound neither queue `MigrationCompletionEvent` is sent on, so it never ran (plan Task 13); the os worker owns that message |
| `Notifications/BuiltInNotificationCallSiteTests`: the three `Migration_*` tests | 3 | the same consumer |

Arithmetic: 603 = 429 (Api/) + 103 (Worker/) + 71 (mixed). Api/: 410 moved + 19 excluded. Worker/: 75 moved + 28 excluded.
Mixed: 68 moved + 3 excluded. Moved 553 + excluded 50 = 603; with Task 10's 3176: 3176 + 553 + 50 = 3779, the cut-off count.

### Data console (Task 14): client tests

`import/blocks-data/client` has 545 test files. The module `client/app/modules/data` carries the import closure of the nine
routed pages (data-gateway x6, storage x3): 487 source and test files, of which 194 are old test files, plus two new
tests (`lib/data-urls.test.ts`, `routes.routed.test.tsx`), 196 in all; `npx vitest run app/modules/data` passes.
Not carried: 351 old test files, all listed in `docs/data-client-not-carried-tests.txt`, in three groups:

| Group | Test files | Reason |
|---|---|---|
| IDP template and other unrouted code: `idp/iam` 116, `idp/authentication` 80, `idp/captcha` 6, `idp/api-settings` 5, `idp/mfa` 5, `identifier` 12, `routes` 28 (unrouted `routes/dashboard/iam-*`, `oidc`, `auth`, ... pages), `layouts`, `guards`, `pages`, `notifications`, `contexts`, `providers` | about 290 | dead code: never routed in the data console (plan Task 14); the merged console has os's own copies |
| Shared components, hooks and libs that already exist in the os console (`components/ui-kits/*`, `components/*`, `hooks`, `lib`, `store`, `services`, `i18n`): the module uses os's copy | about 56 (39 with a same-path os copy) | "shared components already in ui-kits are deleted from the module"; os's copy has its own tests |
| tests of data-gateway and storage files that no routed page imports (4 `data-gateway/components`: `data-gateway-actions`, `data-service-instructions`, `schema-access-list`, `schema-access-toolbar`; 1 `storage/pages/storage/storage`) | 5 | their source files are not imported by any routed page, so they are not carried. (A first pass also dropped 5 tests of routed code whose file names differ from the code they test: `add-edit-schema-description`, `schema-basic-info-description`, `schema-field-validation-rules`, `schema-field-validation-new-rules`, `validation-rules-new.util`, 72 tests; they are carried now.) |

Edits to os's shared files, all additive: `components/ui-kits/drawer` (`overlayClassName`), `components/ui-kits/scroll-area`
(`horizontalScrollbar`), `constants/breadcrumb-custom-title` (`setBreadcrumbTitle`), `lib/runtime-env` (three data keys, `isPlaceholder`
exported), `lib/error` (`handleErrorMessages` answers a list of messages), `test-utils/vitest.setup.ts` (jest-dom matchers, and each
`modules/*/i18n` registered).

## Logic (phase 5)

Cut-off: logic's `XUnitTest` project lists 4,968 test cases (3,522 distinct test methods; `--list-tests` on a throwaway
copy of `import/blocks-logic/server`). Stage A moved 4,026 of them; 942 wait for stage B ("stage B" below). Moved + stage B
= 4,026 + 942 = 4,968. Nothing is dropped. Where each stage A test went:

- `Workflow/**`, `Links/**`, `LogicResolver/LogicRepositoryDenialTests`, `Notifications/BuiltInNotificationCallSiteTests`,
  `Notifications/WorkflowNotificationServiceTests` and the repository half of `LogicWriteRulesTests` (now
  `LogicWriteRulesWorkflowRepositoryTests`): `server/tests/Workflow.DomainService.Tests`
- `Functions/**`: `Functions.DomainService.Tests`; `Mail/**` and `TestHelpers/FakeSmtpServerTests`: `Mail.DomainService.Tests`
- `Notification/**`, the rest of `Notifications/**`, `Routing/NotificationConfigKeyValueTests`: `Notification.DomainService.Tests`
- `Proxy/**`: `Proxy.DomainService.Tests`; `Scheduler/**`: `Scheduler.DomainService.Tests`
- `LogicResolver/{LogicDataAccessTests,LogicWriteRulesTests,KeepHiddenSetTests}` and `DataAccess/BlocksContextPrincipalAccessorTests`:
  `Shared.Tests/DataAccess` (they test the merged `Blocks.DataAccess`)
- Helpers: `TestHelpers/*` and `TestDoubles/PassThroughLogicDataAccess` became `Blocks.TestSupport`
  (`TestBlocksContext` gained `Create`/`SetImpersonated`; `PassThroughBlocksDataAccess` gained `KeepHiddenAsync`) and the new
  `Logic.TestSupport` (`CapturingLogger`, `FakeSmtpServer`, `MailSecretsTestDoubles`, `TestOutboundGuard`, `WebhookRequests`,
  `TenantPlacementFixture`, `FakeRedisDatabase`, `PerformanceFactAttribute`).

### Stage B1 (the Common split, the sender merge, the dedupe)

Moved from the stage B pool (45): `Common/EndpointAccessEvaluatorTests` (19) to `Proxy.DomainService.Tests`; `Secret/SecretCatalogServiceTests` (6) to
`Shared.Tests/Secrets` (the catalog is internal in `Blocks.Secrets`; the logger is a `NullLogger`, Moq cannot proxy a logger of an internal type);
`Services/CertificateStorageServiceTests` (18) and `Storage/StorageServiceFactoryTests` (2) to `Storage.DomainService.Tests/Certificates`
(the factory tests now run against the one provider implementation, `DomainService.Storage.StorageServiceFactory`).

Moved from the Identifier group (7), as parity tests against the logic readers on EphemeralMongo (`Api.Tests/Logic/IdentifierParityTests`; os has no counterpart for them, because logic reads differently):
`GetAllServicesAsync_TenantCollectionPresent_ReadsTheTenantDb`, `..._TenantCollectionGone_ReadsRoot`, `..._Impersonated_ReadsRoot_WithoutTheTenantCheck`, `..._RowTenantDiffersFromTheContextTenant_ReadsInTheRowsTenant`,
`ServiceBusResolver_WhitespaceReference_IsReadAsAReference_AndItsFailure...`, `PeopleRepositoryTests.GetPeoplesAsync_WithSearchFilter` and
`ProjectRepositoryTests.GetAllByLastModifiedDateAsync_GroupsOwnedAndSharedProjects`. The fixtures behind them were recorded from the old code.

Excluded from the stage B pool (66): the rest of the `Identifier` group (73 in all: `EncryptionHelperTests` 7, `IdentifierHelperTests` 9, `PeopleRepositoryTests` 6, `PeopleServiceTests` 7,
`ProjectManagementServiceTests` 4, `ProjectRepositoryTests` 8, `ServiceManagementRepositoryTests` 5, `ServiceManagementTests` 27). They test logic's copy of Identifier, which is deleted (Task 19). For these
66 cases os's `Identifier.DomainService.Tests` carries a class of the same name (`EncryptionHelperTests`, `IdentifierHelperTests`, `PeopleRepositoryTests`, `PeopleServiceTests`, `ProjectManagementServiceTests`,
`ProjectRepositoryTests`, `ServiceManagementRepositoryTests`, `ServiceManagementTests`) for the behaviour logic shares with os. The 5 rows of `ServiceBusResolver_BlankTenantOrEmptyReference_...` test an
`ArgumentException` of the resolver class, which is gone (the reader blanks the row instead; `ServiceBusResolver_NoTenantAnywhere_IsBlankedWithoutARead` pins that). Where logic differs from os
(Project/Get, Project/Gets, People/Gets, Service/GetAll, the notification configuration reads) the reads are logic-shaped and pinned by `DedupeParityTests` and `IdentifierParityTests`, not by os's tests.

Excluded from the stage A moved set (31), tests of code that Task 19 and the split delete:
- `Routing/NotificationConfigKeyValueTests.CloudRepository_NeverWritesKv`: logic's repository write path is gone (os's `ConfigurationRepository` is the one).
  The read cases of that class now run against `LogicNotificationReader` (the same reads, in os's `Configuration.DomainService`).
- `MailServiceRegistrationTests.TheServicesHostRegistration_ProvidesTheConnectionStringResolverOnce`: the resolver class was logic's.
- `MailPasswordResolverTests.Singletons_HoldNoMutableState` row for `ServiceBusConnectionStringResolver`: the class is gone; the concurrency test of that
  class now calls `TenantSecretReader.ReadAsync`, the code the resolver wrapped.
- `BuiltInNotificationConfigurationTests.CloudConfigurationBuiltInRulesTests` (28 cases): they pinned logic's CloudConfiguration `ConfigurationService.Save/Delete`
  refusals (one error key per changed field). Logic's Api never routed Save or Delete (the old comment says "no API route today"), and os's service, which logic
  uses now, refuses a built-in change with `IsBuiltIn: Built_In_Notification_Configuration_Is_Read_Only` (os's own Configuration tests pin that). The shared rule class
  `NotificationConfigurationWriteRules` keeps its tests (`NotificationConfigurationWriteRulesTests`, `NotifierConfigurationBuiltInRulesTests`).

Arithmetic: moved 4,026 (stage A) + 45 (Common, Secret, Services/Storage) + 7 (Identifier ports) = 4,078, less the 31 above = 4,047. Excluded: 66 + 31 = 97. Still stage B2: 942 - 45 - 73 = 824.
4,047 + 97 + 824 = 4,968, the cut-off count.

### Stage B2 (still under `import/blocks-logic/server/XUnitTest`)

Host-level tests (they need the logic Api, Worker or MailBoxSyncService host). 824 cases:

| Folder | Cases | Classes |
| --- | ---: | --- |
| Api | 117 | CspReportEndpointTests (14), SecurityHeadersTests (42), SpaShellTests (29), StyleNonceTests (32) |
| Controllers | 190 | CertificateControllerTests (4), MailControllerTests (4), MailRequestModelValidationTests (1), NotifierControllerTests (20), NotifierRoutesTests (3), PeopleControllerTests (1), ProjectControllerTests (5), ProtectedTwinAuthorizationTests (97), StorageControllerTests (3), WebhookRequestLimitsTests (6), WorkflowControllerTests (46) |
| Functions (controllers and response shaping in the Api) | 254 | FunctionEventSettingsTests (24), FunctionRequestContractTests (28), FunctionSseAnswerTests (7), FunctionStreamingTests (7), FunctionSyncResponseTests (82), FunctionTransferTests (44), FunctionsControllerInvokeTests (46), FunctionsControllerRoutingTests (12), FunctionsControllerStreamRunTests (4) |
| Proxy (controllers) | 57 | ProxiesControllerAuthorizationTests (18), ProxiesControllerTests (39) |
| Scheduler (controller validation) | 11 | ScheduleExecutionRequestValidationTests (11) |
| Workflow (Worker consumers) | 32 | ActionStartGuardTests (3), ActionWorkflowTriggerTests (19), EmailTriggerStartAsyncTests (10) |
| Mail (Worker consumer) | 10 | MailTemplateTextSendPathTests (10) |
| Notification (controller) | 5 | PushWebConfigServiceTests (5) |
| Security (Api) | 24 | NotifierSendPermissionTests (11), SecretLogTests (13) |
| Worker | 32 | PeriodicPingBackgroundServiceTests (20), SchedulerTriggerConsumerTests (4), SendConsumerTests (1), WorkerMessageConfigurationTests (6), WorkflowImportConsumerTests (1) |
| MailBoxSyncService | 87 | ImapConnectionKeyTests (4), MailBoxSyncServiceTests (41), MailRepositoryTests (4), Office365GraphInboxPollerTests (25), SesEventsControllerTests (1), SnsEventProcessorTests (8), WorkerTests (4) |
| Routing (MailBoxSyncService placement) | 5 | NotificationPlacementTests (5) |

117 + 190 + 254 + 57 + 11 + 32 + 10 + 5 + 24 + 32 + 87 + 5 = 824.

#### Stage B2, Task 20 (the logic area in the Api): 667 of the 824

Moved to `server/tests/Api.Tests/Logic` (567, cut-off counts):
- `Controllers/` (190): every class above. `CertificateControllerTests` (4) mock `ILogicCertificateUpload` (logic's certificate
  storage is internal to Storage.DomainService since the split); `ProjectControllerTests` (5) and `PeopleControllerTests` (1) run
  over HTTP against the Api and compare with `LogicProjectReader` / `LogicPeopleReader` (B1 fix round: concrete readers, not
  mockable services); `ProtectedTwinAuthorizationTests` (97) name the controllers in `Api.Controllers.Logic`.
- `Functions/` (254), `Proxy/` (57, namespace `Api.Tests.Logic.Proxies`), `Scheduler/` (11), `Notification/` (5, with
  `Notification.DomainService.Tests/Push/PushTestKit.cs` linked), `Security/` (24; `SecretLogTests` builds its own secret scope
  factory instead of calling `Workflow.DomainService.Tests`).
- `Api/CspReportEndpointTests` (14, namespace `Api.Tests.Logic.Hosting`): the endpoint is the Api's `POST /csp-report`.
- `Ses/` (9): `SnsEventProcessorTests` (8) and `SesEventsControllerTests` (1), on the moved processor (it takes the body and answers a
  `SnsProcessResult`; the subscription case confirms an amazonaws.com URL through the processor's named client). Each class gains one
  case for the rejection path (not counted here).
- `SecurityHeadersTests` (3 of 42): the three `/api` rows of `Apply_ApiAndSwaggerGetNoSpaPolicyOrFrameBan`, now
  `LogicAreaTests.Logic_api_paths_get_no_console_policy_or_frame_ban` through the Api (plus a legacy-path and an unknown-path row).

Excluded (100):
- `SecurityHeadersTests` (39 of 42), **obsolete: os's console replaces logic's console** (not covered 1:1; the policy no longer exists): logic's own console policy (`ContentSecurityPolicy.Build` from logic's settings, `CspMode`, the
  SPA page headers, the asset cache rules, `InvokeAsync`). The merged Api serves one console, os's, under Blocks.Hosting's policy and
  headers (design §7.5; their tests are `Api.Tests/Hosting` and `Shared.Tests/Hosting`). The swagger row: one Swagger UI for the Api,
  outside /api with the console's headers. What the excluded "never replace a header the response set" cases protected on /api is
  pinned through the Api by `LogicAreaTests` (a function's `CSP: sandbox`, `Cache-Control` and `ETag`; the proxy gateway's sandbox).
- `SpaShellTests` (29), **obsolete: os's console replaces logic's console** (logic-only helpers such as `LooksLikeAFile` have no counterpart): logic's console shell. The Api serves os's console through Blocks.Hosting's `SpaShell` (its tests in
  `Api.Tests/Hosting`, `Routing/ConsoleShellTests`); logic's console becomes a module of it (Task 24).
- `StyleNonceTests` (32): covered by `Api.Tests/Hosting/StyleNonceTests`. `StyleNonce` is one class in Blocks.Hosting, the same code as logic's; the same 32 tests (renamed) run there (as for monitor).

Run counts differ from the cut-off list for three moved classes, whose theories are expanded at run time: `FunctionTransferTests` runs
48, `PushWebConfigServiceTests` 8, `ScheduleExecutionRequestValidationTests` 19. The arithmetic uses the cut-off counts.

Still stage B2 (157, Tasks 21 and 23): Workflow (32), Mail (10), Worker (32), MailBoxSyncService without the SES classes (78), Routing (5).
157 = 824 - 667.

Arithmetic (logic, after Task 20): moved 4,047 + 567 = 4,614; excluded 97 + 100 = 197; still stage B2 157. 4,614 + 197 + 157 = 4,968.

New in Task 20, not part of the cut-off: `Api.Tests/Logic/SesTests`, `HubTests`, `PackagedParityTests` (with fixtures recorded from
ReleaseDriver.OS 4.0.0), `LogicAreaTests`, `LogicReadRoutesTests`, the logic rows of the parity, pipeline, config, legacy-route and
host-cookie tests, `Shared.Tests/Hosting` tie-break and form-limit cases.

New in stage A, not part of the cut-off: `BlocksDataAccessKeepHiddenTests` (8), `LogicSchemasTests` (22) and the renamed
`BuiltInNotificationSenderTests.The_sender_is_registered_by_AddBuiltInNotificationSender_so_every_host_gets_it`
(was `..._AddLogicDataAccess_...`, then `..._AddLogicBuiltInNotificationSender_...`).

New in stage B1, not part of the cut-off: `Shared.Tests/Notifications/SenderParityTests` (the sender merge) and `SenderThrottleTests` (the throttle across two
processes on Testcontainers Redis), `Storage.DomainService.Tests/ContentAccessParityTests` (4), `Api.Tests/Logic/DedupeParityTests` (6) and `IdentifierParityTests` (30, of which the 7 above are ports), the cancellation and hung-Redis tests of the sender (2) and the real registration test of ContentAccess and CertificateStorage.

### Stage B2, Task 21 (Logic.Worker)

From the stage B2 pool (824) this task takes the Worker group (32), the Workflow (Worker consumers) group (32) and the consumer
half of the Mail (Worker consumer) group (3 of 10). 74 cases are accounted for; 47 move, 20 are excluded, 7 stay for the Api.

| Where | Cases | Result |
| --- | ---: | --- |
| `Worker/SchedulerTriggerConsumerTests` (4), `Worker/Consumers/SendConsumerTests` (1), `Worker/WorkerMessageConfigurationTests` (6), `Worker/WorkflowImportConsumerTests` (1) | 12 | moved to `Workers.Tests/Logic` (namespace `Workers.Tests.LogicHost`; `Worker.Consumers.*` is `Logic.Worker.Consumers.*`) |
| `Workflow/ActionWorkflowTriggerTests.cs`: `ActionWorkflowTriggerTests` (19) and `ActionStartGuardTests` (3); `Workflow/EmailTriggerStartAsyncTests` (10) | 32 | moved to `Workers.Tests/Logic` (`FakeRedisDatabase` from `Logic.TestSupport`) |
| `Mail/MailTemplateTextSendPathTests`: the two `QueueConsumer` tests (`C11_...` 2 rows, `H12_...` 1) | 3 | copied to `Workers.Tests/Logic/MailTemplateQueueSendTests` (they call `SendConsumer`); the old file is left in place for the Api task |
| `Mail/MailTemplateTextSendPathTests`: the `MailController` tests (`H9_H10` 1, `C6_C8` 3 rows, `C7_C9` 1, `C10` 1, `H11` 1) | 7 | not moved here: they test the Api's controller (Task 20). Whoever moves that file drops the 3 consumer cases above |
| `Worker/PeriodicPingBackgroundServiceTests` | 20 | excluded: as for os, data and monitor, `Shared.Tests/Hosting` covers the one `Blocks.Hosting` copy of the service |

`Worker/Consumers/ResourceMutationConsumerTests.cs` and `ResourceSetToPermissionMutationConsumerTests.cs` are commented out at
the cut-off (0 cases); they stay in `import/` and go with it.

Counted by running them: the 47 moved cases pass (`--filter FullyQualifiedName~Workers.Tests.LogicHost`, per class: 12 + 22 + 10 + 3).
Still stage B2 after this task: 824 - 32 - 32 - 3 = 757 (of which the 7 controller cases above and the other Api groups are Task 20's).

New in Task 21, not part of the cut-off: `LogicConsumerTableTests` (6), `LogicMessageCompatTests` (20, fixtures in
`messages/logic/` written by the cut-off types), `BlocksActionIdempotenceTests` (3, EphemeralMongo, Testcontainers Redis and
RabbitMQ), `LogicWorkerDeployTests` (6) and the `Logic.Worker` row of `HostSecretTests` (1).

## Scheduler.Worker (Task 22)

The old `Scheduler.Worker` had no tests of its own at the cut-off (its code is in `Scheduler.DomainService`). Its new
host and scale-out tests are in `server/tests/Workers.Tests/Scheduler`. Two moved test classes changed with the
behaviour (design §9.2), nothing was dropped:

- `SchedulerReseedHostedServiceTests`: "five failures stop the host with exit code 1" became "many failures keep
  retrying with capped waits and never stop the host".
- `ScheduleJobRegistryTests`: `ApplyUpsertAsync` / `ApplyDeleteAsync` became the one `ApplyScheduleAsync`; a missing
  schedule now removes its job; jobs are registered with `MisfireHandlingMode.Ignorable`.

## MailBoxSync (Task 23)

The stage B row "MailBoxSyncService | 87" splits into 78 moved + 9 left = 87. Nothing is dropped.

- **Moved, 78 cases,** to `server/tests/Workers.Tests/MailBoxSync/` (namespace `Workers.Tests.MailBoxSyncHost`):
  - `ImapConnectionKeyTests` (4)
  - `MailBoxSyncServiceTests` (41)
  - `MailRepositoryTests` (4), now `MailBoxSyncRepositoryTests`
  - `Office365GraphInboxPollerTests` (25)
  - `WorkerTests` (4), now `MailBoxSyncPollerTests`

  Changes beyond namespaces:
  - `SyncInboxAsync` takes a cancellation token, so 5 Moq setups and verifies add `It.IsAny<CancellationToken>()`.
  - The poller tests pass an always-granted lock and a no-op index. The lock and the index are proven on real Redis
    and Mongo by the new tests.
- **Left for the Api's logic area (Phase 5 B2), 9 cases,** in
  `import/blocks-logic/server/XUnitTest/MailBoxSyncService/SnsEventProcessorTests.cs`:
  - `SnsEventProcessorTests` (8) and `SesEventsControllerTests` (1).
  - Their code also stays in `import/blocks-logic/server/MailBoxSyncService/`: `SesEventsController`,
    `SnsEventProcessor`, `ISnsEventProcessor`.
  - The SES event types they use moved to `Mail.DomainService/Ses` (namespace `Mail.DomainService.Ses`).
    `IMailBoxSyncService.SyncOutgoingAsync` moved to `Mail.DomainService.MailboxSync`.
- **`Routing/NotificationPlacementTests` (5)** stays in stage B, as before. When its mailbox case
  (`ManagedServiceAndMailboxOperations_KeepTheirSelectedTenant`) moves, it must use `MailBoxSyncRepository`.
- **New in Task 23 (not in the cut-off), 28 cases:**
  - `MailBoxSyncLockTests` (6)
  - `MailBoxSyncRedisOutageTests` (3)
  - `InboundMailIndexTests` (11)
  - `MailBoxSyncHostTests` (7)
  - the `HostSecretTests` row `MailBoxSync.Worker` (1)

### Stage B2 after Tasks 20, 21 and 23 together (integration of phases 5 and 6)

Task 20 accounts for 667 of the 824, Task 21 for 67 (47 moved, 20 excluded), Task 23 for 78: 812. Still under
`import/blocks-logic/server/XUnitTest`, 12 cases:
- `Mail/MailTemplateTextSendPathTests`, the 7 `MailController` cases (`H9_H10` 1, `C6_C8` 3 rows, `C7_C9` 1, `C10` 1, `H11` 1).
  Task 21 left them for Task 20, and Task 20 counted that file under the Worker-side Mail group, so neither moved them. They
  belong in `Api.Tests/Logic/Controllers` (without the 3 `QueueConsumer` cases, which run in `Workers.Tests/Logic/MailTemplateQueueSendTests`).
- `Routing/NotificationPlacementTests` (5), as before.
No test case runs twice: no test method name of `Api.Tests/Logic` appears in `Mail.DomainService.Tests` or `Workers.Tests`.

#### Stage B2, Task 26: the last 12

- `Mail/MailTemplateTextSendPathTests`, the 7 `MailController` cases: moved to `Api.Tests/Logic/Controllers/MailTemplateTextSendPathTests`
  (namespaces only; the 3 `QueueConsumer` cases are not copied again, they run in `Workers.Tests/Logic/MailTemplateQueueSendTests`).
  The 7 pass (`--filter FullyQualifiedName~Logic.Controllers.MailTemplateTextSendPathTests`).
- `Routing/NotificationPlacementTests` (5): moved to `Notification.DomainService.Tests/Routing/NotificationPlacementTests`. Four are
  unchanged but for namespaces (`PassThroughBlocksDataAccess` for `PassThroughLogicDataAccess`). The fifth,
  `ManagedServiceAndMailboxOperations_KeepTheirSelectedTenant`, is now `MailboxOperations_KeepTheirSelectedTenant`: its mailbox half runs on
  `MailBoxSyncRepository` (the old `MailRepository`), same assertions; its managed-service half read logic's own
  `ServiceManagementRepository`, which is deleted (Identifier dedupe, stage B1); logic's tenant-placed service read is pinned by
  `Api.Tests/Logic/IdentifierParityTests` (`GetAllServicesAsync_*`). The 5 pass.

Stage B2 is empty: nothing of logic's cut-off test list is left under `import/`. Logic: moved 4,614 + 47 (Task 21) + 78 (Task 23)
+ 12 (Task 26) = 4,751; excluded 197 + 20 (Task 21) = 217; 4,751 + 217 = 4,968, the cut-off count.

## Logic console (Task 24, Vitest, `client/app/modules/logic`)

`import/blocks-logic/client` has 242 test files (about 2140 `it`/`test` call sites, counted statically). The module carries the
import closure of the 13 routed pages (workflow x2, schedule x4, functions x2, proxy x4, open-in-os, which is now only a redirect): 563 of its 641 source
files. 215 old test files moved next to their code unchanged but for imports, the HTTP mocks (`api.logic` and the others instead
of `serviceInstances`) and the paths they assert; `hooks/hooks-extra.test.tsx` and `workflow/final-batch.test.tsx` carry the parts
of three grab-bag files (`hooks/hooks-extra`, `misc`, `final-batch`) that test carried code. Four new test files:
`services/logic-urls.test.ts` (unmocked URL test, one case per service group), `routes.test.tsx` (routed test on the real router
and the no-collision check), `nav.test.ts`, `lib/url.test.ts`; `router.test.tsx` and `constants/navigation-menus.test.ts` gained
the mount and sidebar cases.

Not carried, 26 old test files (215 call sites), each with its reason:

| Old test file | Cases | Reason |
|---|---|---|
| `components/components-filter-menus`, `components-filter2`, `components-misc2`, `components-simple` | 45 | test shared components no routed page imports (captcha, stepper, password input, masked text, color swatch, menus, faceted filter, date-range filter, loader spinner): dead code, not carried |
| `components/copyable-snippet`, `logo`, `mode-toggle`, `variable-insert-menu` | 11 | dead code (no importer outside tests) |
| `components/file-uploader`, `infinite-scroller`, `stepper/stepper-provider` | 22 | dead code (only imported by each other) |
| `components/chip-input/chips-input`, `copy-to-clipboard-button/copy-to-clipboard-button` | 9 | the module uses os's copy of the component, which has its own test |
| `hooks/use-toast` | 12 | the module uses os's `hooks/use-toast`, which has its own test |
| `lib/error` (9), `lib/utils` (28) | 37 | the module uses os's `lib/error` and `lib/utils` (same code lineage, same exports bar `isParseableUrl`, which moved to `modules/logic/lib/url.ts` with its own test); os's tests cover them |
| `lib/logic-base-url` | 2 | tests the old console's own base-URL helper and `serviceInstances`, both replaced by `api.logic` and the other area clients (pinned by `services/logic-urls.test.ts`) |
| `lib/public-scripts` | 6 | tests the old console's `public/csp-nonce.js` and `public/runtime-config.js`, which are not carried (the merged console has its own, with their own tests) |
| `i18n/i18n-remote-language` | 4 | tests the old console's `constants/navigation-menus` (`useNavigationMenus`), replaced by `modules/logic/nav.ts` (`nav.test.ts`) |
| `modules/proxy/components/proxy-count-badge` (1), `proxy-response-card` (13) | 14 | dead code: no routed page imports them (the response-field tree and skeleton editor behind the card are dead too) |
| `modules/workflow/utils/expression-parser` (24), `generate-graphql-preview` (7), `generate-graphql-preview.body` (7) | 38 | dead code: nothing imports these utilities |
| `final-batch` (7), `misc` (8) | 15 | whole old files; their cases for carried code (`useDebounce`, `formatCellValue`, `ExpressionHighlighter`, `useRoutePathSegments`) moved into `workflow/final-batch.test.tsx` and `hooks/hooks-extra.test.tsx`, the rest tests dead code (`getApiPath`/`getApiUrl`, `AddNodeMenu`, `useCursorTracker`, `useCountDown`, the language-view store) or os's own (`ModuleName`, `QueryProvider`); the old `hooks/hooks-extra` kept its `useCopyToClipboard` cases and dropped `useFilteredMenus` and `useActiveFiltersCount` (dead) |

Not-carried source (dead code, 77 files): the unrouted shared components and hooks above, `modules/*/index.ts` barrels no one
imports, the proxy response card family, `add-node-menu`, `use-cursor-tracker`, `use-language-view-store`, `expression-parser`,
`generate-graphql-preview`, the old shell (`main.tsx`, `router.tsx`, `lib/get-api-path.ts`, `hooks/use-theme.ts`), the old stub of
`@seliseblocks/genesis-os` (`test-utils/stubs`: the tests run on the real package, like the other modules') and `test-setup.ts`.

Shared components the module keeps its own copy of, because the behaviour differs from os's and the old tests pin it:
`components/ui-kits/pagination` (hides itself on one page and steps back when the open page is past the end; with its test),
`components/filter-toolbar/search-input` (`aria-label`, cancels a pending debounce on clear; with its test) and
`components/ui-kits/alert`. Every other shared component is os's.

Changed assertions in carried tests (the code changed, not the intent):
- the URL a service asks for loses its `/api` (the area client's base is `/api/<area>`): `proxy.service.test` (`/Proxies...`),
  `notification-config.service.test` (`/Notification/Gets...`), `iam.service.test` and `services.test` (no `absoluteUrl`);
- `monaco-loader.test`: the AMD `loader.config({ paths })` case became "does not configure the loader", plus two cases for
  `typescriptApi` (the bundled monaco-editor 0.52 has `monaco.languages.typescript`, 0.55 on `monaco.typescript`);
- five navigation tests take genesis' `useScopedPath` as the identity (outside an `/app/:itemId` route it prefixes `/app/` and an
  empty id); the old stub did the same;
- a workflow, schedule or function without a name no longer passes `null` as its breadcrumb title (os's breadcrumb reads `null`
  as "hide this crumb", the old one as "show the path label"); the page leaves the entry out.

### Logic e2e (`e2e/logic`) and sandbox

`e2e/logic`: the old suite (12 spec files, their `support/` helpers and `po/` page objects) moved as it was; lint and type-check only,
no live run. `features.mjs` and `support/features.ts` were stale and are rewritten. `tests/04-functions/monaco-loader.spec.ts`
(the steps that hold and block the AMD loader at `/monaco/vs`) became `monaco-editors.spec.ts`: the editor, completion and theme
steps stay, and a new step fails on any request to `/monaco/vs` or a CDN. Not carried: `playwright.config.ts`, `global-setup.ts`,
`run-e2e.mjs`, `package.json` and lock, `tsconfig.json`, `.eslintrc.cjs`.

`sandbox/`: `import/blocks-logic/sandbox/**` copied as it is (201 files), except one line of `src/Directory.Build.props` (IDE1006, below). No test
is excluded; its .NET tests were not run in this task (machine-load limit), only `dotnet build sandbox/src/Blocks.FunctionRunner.slnx`
(0 errors).
