# Test exclusions

No test is excluded for reading old repo files.

Not yet moved (not excluded): the os worker-side tests still in `import/blocks-os/server/XUnitTest/` (13 files:
`Worker/`, `Services/OsRepositoryDenialTests.cs`, `Webhooks/WebhookWiringTests.cs` and the
`MigrationFailedNotificationTests` class left in `Notifications/BuiltInNotificationActionTests.cs`). They use `Worker.*`
types and go to `Workers.Tests` with the workers (Task 7). `WebhookWiringTests` also checks one Api type
(`ServiceOutcomeResults`, now `Api.Controllers.Os`).

The os Api-side host-level tests moved to `server/tests/Api.Tests` in Task 6 (`Os/**`; the console security tests
for `StyleNonce`, `ContentSecurityPolicy` and `SpaFallbackGuard`, which now live in `Blocks.Hosting`, in `Hosting/`).
