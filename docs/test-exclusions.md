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

- Excluded: none. `ObjectListingService` and its 20 tests are kept (the package surface must equal `StorageDriver.OS` 4.2.0).
- Not yet moved (not excluded), 603 tests, still in `import/blocks-data/server/XUnitTest/`: `Api/` (429) and `Worker/` (103),
  plus five files that use Api or Worker types (`Architecture/RestArchitectureTests.cs`,
  `DataGateway/DataSources/DataSourceErrorAndStartupTests.cs`, `DataGateway/GraphLogTransportTests.cs`,
  `DataGateway/Services/AccessGrantGuardTests.cs`, `Notifications/BuiltInNotificationCallSiteTests.cs`) and
  `Storage/ZipDownloadRegistrationTests.cs` (together 70). They move with the Api and workers in Tasks 12 to 14, with the same
  namespace renames as the moved tests (`XUnitTest.DataGateway` -> `DataGateway.DomainService.Tests`, `XUnitTest.Storage` ->
  `Storage.DomainService.Tests`, `XUnitTest.Infrastructure` -> `DataGateway.DomainService.Tests.Infrastructure`).
