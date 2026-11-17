# Test exclusions

No test is excluded for reading old repo files.

Not yet moved (not excluded): the os host-level tests still in `import/blocks-os/server/XUnitTest/` (36 files: `Api/`,
`Controllers/`, `Middleware/`, `Worker/` and the files that use `BlocksOs.Api.*` or `Worker.*` types). They need the Api
and the workers, which move in Tasks 6 and 7, and go to `Api.Tests` / `Workers.Tests` then.

## Monitor (Task 16 stage A)

Moved to `server/tests/Monitor.DomainService.Tests`: 622 of the 825 tests in `import/blocks-monitor/server/XUnitTest/` at the
cut-off (824 passed, 1 timing-sensitive `DatabasePlacementDiagnosticsTests` case failed there on this machine).
Not yet moved (not excluded), 203 tests that need the Api or Worker host, for stage B (`Api.Tests` / `Workers.Tests`):
- `Api/` (controllers, middleware, security) and `Worker/` folders: 197 tests;
- `MonitorControllerExportTests` (3, in `Monitor/UptimeReportTests.cs`), `HostProgram_RegistersBlocksSecretsAfterApplicationServices`
  (2, in `Shared/SecretsRegistrationTests.cs`) and `VerioSystemSettings_StoresApiKeyAndBaseUri` (1, in `Shared/EntityModelsTests.cs`).
