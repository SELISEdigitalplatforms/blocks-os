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
attribute in them). 235 + 107 = 342 against 340 (2409 - 2069): **2 tests more than the stage A figure.** Checked and ruled out:
duplicate `[InlineData]` rows (none in the excluded or the moved files; xunit collapses identical rows), skipped and commented
attributes (none). Not found: the cause may be that the stage A count of 340 was taken from the run output, which would be 2 lower
if two of these rows share a theory display name; the old Api and Worker projects were not built to settle it. The new repo's own
counts are exact: 194 + 36 + 5 moved tests pass.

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
  (one version per package: ReleaseDriver.OS 4.0.5, Genesis.OS 4.6.4).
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
