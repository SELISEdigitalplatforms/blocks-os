# Test exclusions

No test is excluded for reading old repo files.

The os Api-side host-level tests moved to `server/tests/Api.Tests` in Task 6 (`Os/**`; the console security tests
for `StyleNonce`, `ContentSecurityPolicy` and `SpaFallbackGuard`, which now live in `Blocks.Hosting`, in `Hosting/`).

Moved in Task 7 to `server/tests/Workers.Tests/`: every worker-side os test (`Worker/**` except
`PeriodicPingBackgroundServiceTests`, which `Shared.Tests/Hosting` already covers for the one shared
`Blocks.Hosting` copy of the service; the worker halves of `WebhookWiringTests`, `BuiltInNotificationActionTests`
(`MigrationFailedNotificationTests`) and `OsRepositoryDenialTests` (`UpdateResourceUsageConsumer`)).

## Monitor (Tasks 16 and 17)

Cut-off count for blocks-monitor `XUnitTest`: 825 (824 passed, 1 timing-sensitive `DatabasePlacementDiagnosticsTests` case
failed there on this machine). 825 = 766 moved + 59 excluded.

Moved (766):
- `server/tests/Monitor.DomainService.Tests` (stage A): 615 of the 622 moved there, after the 7 exclusions below.
  `HealthCheckServiceTests.StartAsync_WithDueTask_DequeuesAndProcessesIt` now expects the monitor to stay queued one
  deadline ahead (the checker runs in Monitor.Worker; the ping that ends an outage reaches the Api and cannot requeue it).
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

Excluded (59):
- `Monitor/MonitorPingRepoServiceTests` (6) and `MonitorPingServiceTests.GetPingLogsByDateRangeAsync_WhenLogsExist_ReturnsThem`
  (1): `MonitorPingRepoService` is removed (design 9.2, dead `MonitorPingLogs` read). Nothing has written
  `MonitorPingLogs` since ping logs were cut, so `GetMonitorResponseTime` answers its empty-range response without the read.
- `Api/Security/StyleNonceTests` (32): `StyleNonce` is one class in Blocks.Hosting, the same code as monitor's, and the same
  32 tests (identical apart from the namespace) already run in `Api.Tests/Hosting/StyleNonceTests`.
- `Worker/PeriodicPingBackgroundServiceTests` (20): as for os, `Shared.Tests/Hosting` covers the one Blocks.Hosting copy of the
  service (monitor's copy had the same body).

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
