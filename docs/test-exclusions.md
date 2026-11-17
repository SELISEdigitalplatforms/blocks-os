# Test exclusions

No test is excluded for reading old repo files.

Not yet moved (not excluded): the Api-side os host-level tests still in `import/blocks-os/server/XUnitTest/`
(`Api/`, `Controllers/`, `Middleware/`, `Integration/`, the Api halves of `Webhooks/WebhookWiringTests.cs` and
`Services/OsRepositoryDenialTests.cs` and `Notifications/BuiltInNotificationActionTests.cs`). They need the Api, which
moves in Task 6, and go to `Api.Tests` then.

Moved in Task 7 to `server/tests/Workers.Tests/`: every worker-side os test (`Worker/**` except
`PeriodicPingBackgroundServiceTests`, which `Shared.Tests/Hosting` already covers for the one shared
`Blocks.Hosting` copy of the service; the worker halves of `WebhookWiringTests`, `BuiltInNotificationActionTests`
(`MigrationFailedNotificationTests`) and `OsRepositoryDenialTests` (`UpdateResourceUsageConsumer`)).
