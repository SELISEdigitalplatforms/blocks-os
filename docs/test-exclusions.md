# Test exclusions

No test is excluded for reading old repo files.

Not yet moved (not excluded): the os host-level tests still in `import/blocks-os/server/XUnitTest/` (36 files: `Api/`,
`Controllers/`, `Middleware/`, `Worker/` and the files that use `BlocksOs.Api.*` or `Worker.*` types). They need the Api
and the workers, which move in Tasks 6 and 7, and go to `Api.Tests` / `Workers.Tests` then.

## Data (Task 10)

Cut-off count for blocks-data `XUnitTest`: 3779 (3778 pass; `ContentSecurityPolicyTests.ShippedIndexHtml_CarriesTheNoncePlaceholderAndTheShim`
fails at the cut-off because it needs the client build, and is an Api test).
Moved: 2438 in `DataGateway.DomainService.Tests` + 718 in `Storage.DomainService.Tests` = 3156.

- Excluded, 20 tests: `ObjectListingServiceTests`. The class `ObjectListingService` was never registered (design: removed);
  nothing calls it. Its static `Describe` helper moved into `ZipDownloadService`, which used it.
- Not yet moved (not excluded), 603 tests, still in `import/blocks-data/server/XUnitTest/`: `Api/` (429) and `Worker/` (103),
  plus five files that use Api or Worker types (`Architecture/RestArchitectureTests.cs`,
  `DataGateway/DataSources/DataSourceErrorAndStartupTests.cs`, `DataGateway/GraphLogTransportTests.cs`,
  `DataGateway/Services/AccessGrantGuardTests.cs`, `Notifications/BuiltInNotificationCallSiteTests.cs`) and
  `Storage/ZipDownloadRegistrationTests.cs` (together 70). They move with the Api and workers in Tasks 12 to 14, with the same
  namespace renames as the moved tests (`XUnitTest.DataGateway` -> `DataGateway.DomainService.Tests`, `XUnitTest.Storage` ->
  `Storage.DomainService.Tests`, `XUnitTest.Infrastructure` -> `DataGateway.DomainService.Tests.Infrastructure`).
