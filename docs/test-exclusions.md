# Test exclusions

No test is excluded for reading old repo files.

The os Api-side host-level tests moved to `server/tests/Api.Tests` in Task 6 (`Os/**`; the console security tests
for `StyleNonce`, `ContentSecurityPolicy` and `SpaFallbackGuard`, which now live in `Blocks.Hosting`, in `Hosting/`).

Moved in Task 7 to `server/tests/Workers.Tests/`: every worker-side os test (`Worker/**` except
`PeriodicPingBackgroundServiceTests`, which `Shared.Tests/Hosting` already covers for the one shared
`Blocks.Hosting` copy of the service; the worker halves of `WebhookWiringTests`, `BuiltInNotificationActionTests`
(`MigrationFailedNotificationTests`) and `OsRepositoryDenialTests` (`UpdateResourceUsageConsumer`)).

## Data (Task 10)

Cut-off count for blocks-data `XUnitTest`: 3779 (3778 pass; `ContentSecurityPolicyTests.ShippedIndexHtml_CarriesTheNoncePlaceholderAndTheShim`
fails at the cut-off because it needs the client build, and is an Api test).
Moved: 2438 in `DataGateway.DomainService.Tests` + 738 in `Storage.DomainService.Tests` = 3176.

- Excluded: none in Task 10. `ObjectListingService` and its 20 tests are kept (the package surface must equal `StorageDriver.OS` 4.2.0).

### Data, Tasks 12 to 14: the 603 tests that were waiting for the Api and the worker

Moved to `server/tests/Api.Tests/Data/` (namespace `Api.Tests.Data`) and `server/tests/Workers.Tests/Data/` (namespace
`Workers.Tests.DataHost`, so `Data.Worker.*` still resolves): 553 (Api.Tests 466, Workers.Tests 87). Adapted, not excluded:
`ContentSecurityPolicyTests` and `StyleNonceTests` now run against the one `Blocks.Hosting.Web` copy (two directives data's own
policy had and os's does not, `default-src 'self' blob:` and `object-src 'none'`, are no longer asserted; see the Task 12 report), and
`ShippedIndexHtml_CarriesTheNoncePlaceholderAndTheShim` runs against the merged console's `client/index.html` and passes.
Paths that the tests parse use `GatewayPaths.Prefix` (`/api/data/gateway`); the REST route and filter tests host the controllers
under the area convention. The mixed files are split by what they touch: `BuiltInNotificationCallSiteTests` (Api) and
`BuiltInNotificationConsumerCallSiteTests` (worker), `DataSourceErrorAndStartupTests` (worker; it never touched an Api type).

Excluded, 50, each with its reason:

| Test file | Tests | Reason |
|---|---|---|
| `Api/Middleware/SecurityHeadersMiddlewareTests` | 4 | tests data's own `SecurityHeadersMiddleware` class, replaced by `Blocks.Hosting` (`AreaHeaderPolicy.SetIfAbsent`); covered by `Shared.Tests/Hosting/AreaHeadersTests` |
| `Api/Middleware/SpaShellTests` | 15 | tests data's own `SpaShell` class, replaced by the one `Blocks.Hosting.Web.SpaShell`; covered by `Shared.Tests/Hosting/SpaFallbackTests` and the `ConsoleShellTests` |
| `Worker/PeriodicPingBackgroundServiceTests` | 20 | the one `Blocks.Hosting` copy of the service is covered by `Shared.Tests/Hosting/PeriodicPingBackgroundServiceTests` (as for os) |
| `Worker/MigrationCompletionEventConsumerTests` | 8 | the consumer is not carried: the old worker registered it but bound neither queue `MigrationCompletionEvent` is sent on, so it never ran (plan Task 13); the os worker owns that message |
| `Notifications/BuiltInNotificationCallSiteTests`: the three `Migration_*` tests | 3 | the same consumer |

Arithmetic: 603 = 429 (Api/) + 103 (Worker/) + 71 (mixed). Api/: 410 moved + 19 excluded. Worker/: 75 moved + 28 excluded.
Mixed: 68 moved + 3 excluded. Moved 553 + excluded 50 = 603; with Task 10's 3176: 3176 + 553 + 50 = 3779, the cut-off count.

### Data console (Task 14): client tests

`import/blocks-data/client` has 545 test files. The module `client/app/modules/data` carries the import closure of the nine
routed pages (data-gateway x6, storage x3): 487 source and test files, of which 194 are old test files, plus two new
tests (`lib/data-urls.test.ts`, `routes.routed.test.tsx`), 196 in all; `npx vitest run app/modules/data` passes.
Not carried: 351 old test files, all listed in `docs/data-client-not-carried-tests.txt`, in three groups:

| Group | Test files | Reason |
|---|---|---|
| IDP template and other unrouted code: `idp/iam` 116, `idp/authentication` 80, `idp/captcha` 6, `idp/api-settings` 5, `idp/mfa` 5, `identifier` 12, `routes` 28 (unrouted `routes/dashboard/iam-*`, `oidc`, `auth`, ... pages), `layouts`, `guards`, `pages`, `notifications`, `contexts`, `providers` | about 290 | dead code: never routed in the data console (plan Task 14); the merged console has os's own copies |
| Shared components, hooks and libs that already exist in the os console (`components/ui-kits/*`, `components/*`, `hooks`, `lib`, `store`, `services`, `i18n`): the module uses os's copy | about 56 (39 with a same-path os copy) | "shared components already in ui-kits are deleted from the module"; os's copy has its own tests |
| tests of data-gateway and storage files that no routed page imports (4 `data-gateway/components`: `data-gateway-actions`, `data-service-instructions`, `schema-access-list`, `schema-access-toolbar`; 1 `storage/pages/storage/storage`) | 5 | their source files are not imported by any routed page, so they are not carried. (A first pass also dropped 5 tests of routed code whose file names differ from the code they test: `add-edit-schema-description`, `schema-basic-info-description`, `schema-field-validation-rules`, `schema-field-validation-new-rules`, `validation-rules-new.util`, 72 tests; they are carried now.) |

Edits to os's shared files, all additive: `components/ui-kits/drawer` (`overlayClassName`), `components/ui-kits/scroll-area`
(`horizontalScrollbar`), `constants/breadcrumb-custom-title` (`setBreadcrumbTitle`), `lib/runtime-env` (three data keys, `isPlaceholder`
exported), `lib/error` (`handleErrorMessages` answers a list of messages), `test-utils/vitest.setup.ts` (jest-dom matchers, and each
`modules/*/i18n` registered).
