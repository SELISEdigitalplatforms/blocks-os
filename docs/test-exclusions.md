# Test exclusions

No test is excluded for reading old repo files.

Not yet moved (not excluded): the os host-level tests still in `import/blocks-os/server/XUnitTest/` (36 files: `Api/`,
`Controllers/`, `Middleware/`, `Worker/` and the files that use `BlocksOs.Api.*` or `Worker.*` types). They need the Api
and the workers, which move in Tasks 6 and 7, and go to `Api.Tests` / `Workers.Tests` then.

## Localization (Phase 3 stage A)

No localization test is excluded for reading old repo files. Cut-off count (`import/blocks-localization/server/XUnitTest`, run on a
copy): 2409 tests. 340 of them are host-level and wait for stage B (Api controllers, `Worker.Consumers`, the two
`ServiceRegistryTests`, `GlobalApiRoutePrefixConventionTests`, the Api security/middleware tests, and five methods inside
domain-service files: `DuplicateKeyHandlingTests` x3 (controller permission attributes), `UilmContentMigrationTests.Endpoint_PassesTheBodysTask_6_5`
(KeyController), `UilmMaintenanceServiceTests.Consumer_PassesTheSchedulePayloadToTheService` (worker consumer)). They go to
`Api.Tests` / `Workers.Tests` when the controllers and the worker move. Moved: 2069 tests to `Localization.DomainService.Tests`
(plus the new tests).
