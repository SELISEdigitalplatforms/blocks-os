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
