# Test exclusions

No test is excluded for reading old repo files.

The os Api-side host-level tests moved to `server/tests/Api.Tests` in Task 6 (`Os/**`; the console security tests
for `StyleNonce`, `ContentSecurityPolicy` and `SpaFallbackGuard`, which now live in `Blocks.Hosting`, in `Hosting/`).

Moved in Task 7 to `server/tests/Workers.Tests/`: every worker-side os test (`Worker/**` except
`PeriodicPingBackgroundServiceTests`, which `Shared.Tests/Hosting` already covers for the one shared
`Blocks.Hosting` copy of the service; the worker halves of `WebhookWiringTests`, `BuiltInNotificationActionTests`
(`MigrationFailedNotificationTests`) and `OsRepositoryDenialTests` (`UpdateResourceUsageConsumer`)).

## Monitor (Task 16 stage A)

Moved to `server/tests/Monitor.DomainService.Tests`: 622 of the 825 tests in `import/blocks-monitor/server/XUnitTest/` at the
cut-off (824 passed, 1 timing-sensitive `DatabasePlacementDiagnosticsTests` case failed there on this machine).
Not yet moved (not excluded), 203 tests that need the Api or Worker host, for stage B (`Api.Tests` / `Workers.Tests`):
- `Api/` (controllers, middleware, security) and `Worker/` folders: 197 tests;
- `MonitorControllerExportTests` (3, in `Monitor/UptimeReportTests.cs`), `HostProgram_RegistersBlocksSecretsAfterApplicationServices`
  (2, in `Shared/SecretsRegistrationTests.cs`) and `VerioSystemSettings_StoresApiKeyAndBaseUri` (1, in `Shared/EntityModelsTests.cs`).
