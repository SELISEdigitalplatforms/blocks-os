# Test exclusions

No test is excluded for reading old repo files.

The os Api-side host-level tests moved to `server/tests/Api.Tests` in Task 6 (`Os/**`; the console security tests
for `StyleNonce`, `ContentSecurityPolicy` and `SpaFallbackGuard`, which now live in `Blocks.Hosting`, in `Hosting/`).

Moved in Task 7 to `server/tests/Workers.Tests/`: every worker-side os test (`Worker/**` except
`PeriodicPingBackgroundServiceTests`, which `Shared.Tests/Hosting` already covers for the one shared
`Blocks.Hosting` copy of the service; the worker halves of `WebhookWiringTests`, `BuiltInNotificationActionTests`
(`MigrationFailedNotificationTests`) and `OsRepositoryDenialTests` (`UpdateResourceUsageConsumer`)).

## Localization (Phase 3 stages A and B)

Cut-off count (`import/blocks-localization/server/XUnitTest`, run on a copy): 2409 tests. Stage A moved 2069 to
`Localization.DomainService.Tests`; the other 340 were host-level and are accounted for here (stage B):

| Where | Tests | Result |
|---|---|---|
| `Api/Controllers/*` (8 controller test files + helper) | 194 | moved to `Api.Tests/Localization/Controllers` (same tests, namespaces renamed) |
| `Worker/ConsumerTests`, `DuplicatePreventionConsumerTests`, `EuroLMEnvironmentDataMigrationEventConsumerTests`, `GenerateUilmFilesWebhookBodyTests` | 36 | moved to `Workers.Tests/Localization` |
| 3 permission tests inside `DuplicateKeyHandlingTests`, `UilmContentMigrationTests.Endpoint_PassesTheBodysTask_6_5` | 4 | moved to `Api.Tests/Localization/Controllers/KeyControllerRoutesTests` |
| `UilmMaintenanceServiceTests.Consumer_PassesTheSchedulePayloadToTheService` | 1 | moved to `Workers.Tests/Localization/MaintenanceConsumerTests` |
| `Api/ServiceRegistryTests` (1), `Worker/ServiceRegistryTests` (1) | 2 | excluded: the two drifted registries became one `AddLocalizationServices`, covered by `AddLocalizationServicesTests` (stage A) |
| `Api/GlobalApiRoutePrefixConventionTests` | 2 facts | excluded: the class is gone (the area route convention in `Blocks.Hosting` plus Genesis's `api/` prefix replace it; `EndpointParityTests` row `localization` covers the routes) |
| `Worker/PeriodicPingBackgroundServiceTests` | 20 (12 facts + 8 rows) | excluded: `Shared.Tests/Hosting` already covers the one shared `Blocks.Hosting` copy |
| `Api/Middleware/SpaShellTests` (14 = 6 facts + 8 rows), `Api/Middleware/SecurityHeadersMiddlewareTests` (5), `Api/Security/StyleNonceTests` (32 = 11 + 21), `Api/Security/ContentSecurityPolicyTests` (32 = 24 + 8) | 83 | excluded: they test localization's own copies of the console security classes, which no longer exist; the one shared copy in `Blocks.Hosting` has its tests in `Shared.Tests/Hosting` and `Api.Tests/Hosting` |

Arithmetic: the moved tests are 194 + 36 + 4 + 1 = 235 (counted by running them). The excluded files hold 2 + 1 + 1 + 20 + 14 + 5 + 32
+ 32 = 107 (every `[Fact]` is 1, every `[InlineData]` row is 1; no `[MemberData]`, `[ClassData]`, `Skip` or commented-out
attribute in them). 235 + 107 = 342 against 340 (2409 - 2069): **2 tests more than the stage A figure.** Checked and ruled out:
duplicate `[InlineData]` rows (none in the excluded or the moved files; xunit collapses identical rows), skipped and commented
attributes (none). Not found: the cause may be that the stage A count of 340 was taken from the run output, which would be 2 lower
if two of these rows share a theory display name; the old Api and Worker projects were not built to settle it. The new repo's own
counts are exact: 194 + 36 + 5 moved tests pass.

New tests are not counted here.

## Monitor (Tasks 16 and 17)

Cut-off count for blocks-monitor `XUnitTest`: 825 (824 passed, 1 timing-sensitive `DatabasePlacementDiagnosticsTests` case
failed there on this machine). 825 = 765 moved + 60 excluded.

Moved (765):
- `server/tests/Monitor.DomainService.Tests` (stage A): 614 of the 622 moved there, after the 8 exclusions below.
  `HealthCheckServiceTests.StartAsync_WithDueTask_DequeuesAndProcessesIt` now expects the monitor to stay queued one
  deadline ahead (the checker runs in Monitor.Worker; the ping that ends an outage reaches the Api and cannot requeue it),
  and it and `DueTask_WithAPingRecordedByAnotherProcess_*` load the monitor from the database before forcing it due (the
  checker drops a task whose monitor is not active). Two `HealthIncidentServiceTests` expect the atomic upsert instead of
  `InsertOneAsync` (`CreateIncidentAsync_WhenInsertThrows_SwallowsError`, `CreateIncidentAsync_CredentialFailure_*`).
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

Excluded (60):
- `Monitor/MonitorPingRepoServiceTests` (6) and `MonitorPingServiceTests.GetPingLogsByDateRangeAsync_WhenLogsExist_ReturnsThem`
  (1): `MonitorPingRepoService` is removed (design 9.2, dead `MonitorPingLogs` read). Nothing has written
  `MonitorPingLogs` since ping logs were cut, so `GetMonitorResponseTime` answers its empty-range response without the read.
- `Health/HealthCheckServiceTests.cs` class `HealthCheckBackgroundWorkerTests` (1, `ExecuteAsync_InvokesHealthCheckServiceStart`):
  `HealthCheckBackgroundWorker` is deleted. It ran the health-check loop without the leader lease; Monitor.Worker's
  `MonitorLeaderService` runs `HealthCheckService.StartAsync` under the lease (`Workers.Tests/Monitor`).
- `Api/Security/StyleNonceTests` (32): `StyleNonce` is one class in Blocks.Hosting, the same code as monitor's, and the same
  32 tests (identical apart from the namespace) already run in `Api.Tests/Hosting/StyleNonceTests`.
- `Worker/PeriodicPingBackgroundServiceTests` (20): as for os, `Shared.Tests/Hosting` covers the one Blocks.Hosting copy of the
  service (monitor's copy had the same body).

### Monitor console (Vitest, `client/app/modules/monitor`)

Old suite: 48 test files, 524 `it`/`test` call sites (counted statically; the old client has no `node_modules` here). Moved:
38 files, 427 call sites, next to what they test; the module runs 531 tests (`it.each` expanded) plus the new URL,
path, router-mount and nav tests. Dropped: 10 files (90 call sites) and 7 call sites inside moved files.

| Dropped file | Cases | Reason |
|---|---|---|
| `use-github-info.test.tsx` | 20 | tests dead code (GitHub info hook, design 3.4) |
| `github-info.service.test.ts` | 21 | tests dead code (GitHub info service) |
| `providers.service.test.ts` | 7 | tests dead code (GitHub OAuth helper) |
| `misc-utils.test.ts` | 1 | tests the dead breadcrumb util of the old router |
| `use-toast.test.tsx` | 16 | monitor's copy of the toast hook is not carried; the merged hook has its own tests |
| `lib/error.test.ts` | 13 | tests genesis-os itself, not monitor code |
| `lib/resolve-env.test.ts` | 4 | tests genesis-os itself, not monitor code |
| `lib/utils.test.ts` | 4 | the old `cn`; the merged `lib/utils` has its own tests |
| `lib/monitor-origin.test.ts` | 1 | tests the old console's `public/runtime-config.js`, which is not carried |
| `providers/query-provider.test.tsx` | 3 | the old console's query provider is not carried (the merged app's is used) |

Dropped inside moved files (7):
- `constants.test`: the 2 cases of the deployment and migration endpoint constants (dead, design 3.4) and the 3 cases of
  the old `getNavigationMenus` (replaced by the module's `nav.ts`, tested in `modules/monitor/nav.test.ts` and
  `constants/navigation-menus.test.ts`).
- `coverage-extras` (now `layouts/monitor-layout.test.tsx`): the 2 cases of `serviceInstances` and of the models barrel,
  both of the old app shell, not carried.

## Data (Task 10)

Cut-off count for blocks-data `XUnitTest`: 3779 (3778 pass; `ContentSecurityPolicyTests.ShippedIndexHtml_CarriesTheNoncePlaceholderAndTheShim`
fails at the cut-off because it needs the client build, and is an Api test).
Moved: 2438 in `DataGateway.DomainService.Tests` + 738 in `Storage.DomainService.Tests` = 3176.

- Excluded: none in Task 10. `ObjectListingService` and its 20 tests are kept (the package surface must equal `StorageDriver.OS` 4.2.0).

### Data, Tasks 12 to 14: the 603 tests that were waiting for the Api and the worker

Moved to `server/tests/Api.Tests/Data/` (namespace `Api.Tests.Data`) and `server/tests/Workers.Tests/Data/` (namespace
`Workers.Tests.DataHost`, so `Data.Worker.*` still resolves): 553 (Api.Tests 466, Workers.Tests 87). Adapted, not excluded:
`ContentSecurityPolicyTests` and `StyleNonceTests` now run against the one `Blocks.Hosting.Web` copy (data's `default-src 'self' blob:`
is no longer asserted: the one policy has `default-src 'self'`, and previews use the storage hosts in `Csp:ExtraFrameSrc` /
`ExtraMediaSrc`; data's `object-src 'none'` is asserted again, the one policy keeps it; see docs/devops-handoff.md), and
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

## Logic console (Task 24, Vitest, `client/app/modules/logic`)

`import/blocks-logic/client` has 242 test files (about 2140 `it`/`test` call sites, counted statically). The module carries the
import closure of the 13 routed pages (workflow x2, schedule x4, functions x2, proxy x4, open-in-os, which is now only a redirect): 563 of its 641 source
files. 215 old test files moved next to their code unchanged but for imports, the HTTP mocks (`api.logic` and the others instead
of `serviceInstances`) and the paths they assert; `hooks/hooks-extra.test.tsx` and `workflow/final-batch.test.tsx` carry the parts
of three grab-bag files (`hooks/hooks-extra`, `misc`, `final-batch`) that test carried code. Four new test files:
`services/logic-urls.test.ts` (unmocked URL test, one case per service group), `routes.test.tsx` (routed test on the real router
and the no-collision check), `nav.test.ts`, `lib/url.test.ts`; `router.test.tsx` and `constants/navigation-menus.test.ts` gained
the mount and sidebar cases.

Not carried, 26 old test files (215 call sites), each with its reason:

| Old test file | Cases | Reason |
|---|---|---|
| `components/components-filter-menus`, `components-filter2`, `components-misc2`, `components-simple` | 45 | test shared components no routed page imports (captcha, stepper, password input, masked text, color swatch, menus, faceted filter, date-range filter, loader spinner): dead code, not carried |
| `components/copyable-snippet`, `logo`, `mode-toggle`, `variable-insert-menu` | 11 | dead code (no importer outside tests) |
| `components/file-uploader`, `infinite-scroller`, `stepper/stepper-provider` | 22 | dead code (only imported by each other) |
| `components/chip-input/chips-input`, `copy-to-clipboard-button/copy-to-clipboard-button` | 9 | the module uses os's copy of the component, which has its own test |
| `hooks/use-toast` | 12 | the module uses os's `hooks/use-toast`, which has its own test |
| `lib/error` (9), `lib/utils` (28) | 37 | the module uses os's `lib/error` and `lib/utils` (same code lineage, same exports bar `isParseableUrl`, which moved to `modules/logic/lib/url.ts` with its own test); os's tests cover them |
| `lib/logic-base-url` | 2 | tests the old console's own base-URL helper and `serviceInstances`, both replaced by `api.logic` and the other area clients (pinned by `services/logic-urls.test.ts`) |
| `lib/public-scripts` | 6 | tests the old console's `public/csp-nonce.js` and `public/runtime-config.js`, which are not carried (the merged console has its own, with their own tests) |
| `i18n/i18n-remote-language` | 4 | tests the old console's `constants/navigation-menus` (`useNavigationMenus`), replaced by `modules/logic/nav.ts` (`nav.test.ts`) |
| `modules/proxy/components/proxy-count-badge` (1), `proxy-response-card` (13) | 14 | dead code: no routed page imports them (the response-field tree and skeleton editor behind the card are dead too) |
| `modules/workflow/utils/expression-parser` (24), `generate-graphql-preview` (7), `generate-graphql-preview.body` (7) | 38 | dead code: nothing imports these utilities |
| `final-batch` (7), `misc` (8) | 15 | whole old files; their cases for carried code (`useDebounce`, `formatCellValue`, `ExpressionHighlighter`, `useRoutePathSegments`) moved into `workflow/final-batch.test.tsx` and `hooks/hooks-extra.test.tsx`, the rest tests dead code (`getApiPath`/`getApiUrl`, `AddNodeMenu`, `useCursorTracker`, `useCountDown`, the language-view store) or os's own (`ModuleName`, `QueryProvider`); the old `hooks/hooks-extra` kept its `useCopyToClipboard` cases and dropped `useFilteredMenus` and `useActiveFiltersCount` (dead) |

Not-carried source (dead code, 77 files): the unrouted shared components and hooks above, `modules/*/index.ts` barrels no one
imports, the proxy response card family, `add-node-menu`, `use-cursor-tracker`, `use-language-view-store`, `expression-parser`,
`generate-graphql-preview`, the old shell (`main.tsx`, `router.tsx`, `lib/get-api-path.ts`, `hooks/use-theme.ts`), the old stub of
`@seliseblocks/genesis-os` (`test-utils/stubs`: the tests run on the real package, like the other modules') and `test-setup.ts`.

Shared components the module keeps its own copy of, because the behaviour differs from os's and the old tests pin it:
`components/ui-kits/pagination` (hides itself on one page and steps back when the open page is past the end; with its test),
`components/filter-toolbar/search-input` (`aria-label`, cancels a pending debounce on clear; with its test) and
`components/ui-kits/alert`. Every other shared component is os's.

Changed assertions in carried tests (the code changed, not the intent):
- the URL a service asks for loses its `/api` (the area client's base is `/api/<area>`): `proxy.service.test` (`/Proxies...`),
  `notification-config.service.test` (`/Notification/Gets...`), `iam.service.test` and `services.test` (no `absoluteUrl`);
- `monaco-loader.test`: the AMD `loader.config({ paths })` case became "does not configure the loader", plus two cases for
  `typescriptApi` (the bundled monaco-editor 0.52 has `monaco.languages.typescript`, 0.55 on `monaco.typescript`);
- five navigation tests take genesis' `useScopedPath` as the identity (outside an `/app/:itemId` route it prefixes `/app/` and an
  empty id); the old stub did the same;
- a workflow, schedule or function without a name no longer passes `null` as its breadcrumb title (os's breadcrumb reads `null`
  as "hide this crumb", the old one as "show the path label"); the page leaves the entry out.

### Logic e2e (`e2e/logic`) and sandbox

`e2e/logic`: the old suite (12 spec files, their `support/` helpers and `po/` page objects) moved as it was; lint and type-check only,
no live run. `features.mjs` and `support/features.ts` were stale and are rewritten. `tests/04-functions/monaco-loader.spec.ts`
(the steps that hold and block the AMD loader at `/monaco/vs`) became `monaco-editors.spec.ts`: the editor, completion and theme
steps stay, and a new step fails on any request to `/monaco/vs` or a CDN. Not carried: `playwright.config.ts`, `global-setup.ts`,
`run-e2e.mjs`, `package.json` and lock, `tsconfig.json`, `.eslintrc.cjs`.

`sandbox/`: `import/blocks-logic/sandbox/**` copied as it is (201 files), except one line of `src/Directory.Build.props` (IDE1006, below). No test
is excluded; its .NET tests were not run in this task (machine-load limit), only `dotnet build sandbox/src/Blocks.FunctionRunner.slnx`
(0 errors).
