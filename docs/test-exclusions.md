# Test exclusions

No test is excluded for reading old repo files.

The os Api-side host-level tests moved to `server/tests/Api.Tests` in Task 6 (`Os/**`; the console security tests
for `StyleNonce`, `ContentSecurityPolicy` and `SpaFallbackGuard`, which now live in `Blocks.Hosting`, in `Hosting/`).

Moved in Task 7 to `server/tests/Workers.Tests/`: every worker-side os test (`Worker/**` except
`PeriodicPingBackgroundServiceTests`, which `Shared.Tests/Hosting` already covers for the one shared
`Blocks.Hosting` copy of the service; the worker halves of `WebhookWiringTests`, `BuiltInNotificationActionTests`
(`MigrationFailedNotificationTests`) and `OsRepositoryDenialTests` (`UpdateResourceUsageConsumer`)).

## Localization (Phase 3 stage A)

No localization test is excluded for reading old repo files. Cut-off count (`import/blocks-localization/server/XUnitTest`, run on a
copy): 2409 tests. 340 of them are host-level and wait for stage B (Api controllers, `Worker.Consumers`, the two
`ServiceRegistryTests`, `GlobalApiRoutePrefixConventionTests`, the Api security/middleware tests, and five methods inside
domain-service files: `DuplicateKeyHandlingTests` x3 (controller permission attributes), `UilmContentMigrationTests.Endpoint_PassesTheBodysTask_6_5`
(KeyController), `UilmMaintenanceServiceTests.Consumer_PassesTheSchedulePayloadToTheService` (worker consumer)). They go to
`Api.Tests` / `Workers.Tests` when the controllers and the worker move. Moved: 2069 tests to `Localization.DomainService.Tests`
(plus the new tests).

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
