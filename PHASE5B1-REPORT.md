# Phase 5 stage B1 report

Branch `feat/phase-5-logic-b` (from `feat/phase-2-4`, merged `feat/phase-5-logic`). Worktree: .claude/worktrees/agent-a6c9cdfb1aac51ac4. Not pushed.

## Commits
Merge c77f1a2 (conflicts: docs/test-exclusions.md and Blocks.slnx, both additive, kept both sides), 65dc32c (logic projects reference the in-solution Storage.Driver:
the merge had lost the `SeliseBlocks.StorageDriver.OS` PackageVersion, which phase 2 removed), b194c3e (sender merge), 898948a (Common split), 637e751 (moved tests +
ContentAccessParityTests), then the Task 19 commits (LogicNotificationReader, LegacyShapes, DedupeParityTests; delete Logic.CloudConfiguration and Logic.Identifier; test list).
`git log --oneline` for the SHAs.

## Baseline (before any change, after the merge)
Workflow 1397 (3 skipped), Functions 1114, Mail 383 (1 skipped), Notification 324, Proxy 680, Scheduler 193, Shared 751, Storage 744. All green.

## Final (whole projects, all green)
Workflow 1397, Functions 1114, Mail 381, Notification 295, Proxy 699, Scheduler 193, Storage 768, Drivers 21 (4.2.0 reflection baseline passes), Identifier 713,
Configuration 1077, Shared 779, Api 1380, Workers 332. Not run: the rest of the solution (controller merge runs it).

## What was built
1. Notifications: `Blocks.Notifications` has the one `IBuiltInNotificationSender`: os form `SendAsync(BuiltInNotification, ct)`, data form
   `SendAsync(BuiltInPayloadNotification)` (data's record, renamed: two types were called `BuiltInNotification`), logic form `SendAsync(tenant, name, users, payload, throttleKey, ct)` and
   `SendToTenantAdminsAsync`. Each form keeps the body of the sender it replaced. `BuiltInNotificationNames` is the union (8 os + 7 logic names, unchanged). `AddBuiltInNotificationSender()` registers it
   once (`AddBlocksDataAccessOnce` and data's registry call it). Throttle: in-process window first, then a Redis `SET NX PX window` through Genesis `ICacheClient`; a Redis failure fails open.
   `Logic.Notifications` is deleted. Tests: `Shared.Tests/Notifications/SenderParityTests` (names, os, logic, data forms, one registration) and `SenderThrottleTests`
   (two Redis connections on Testcontainers: one send per window, send again after the window, outage does not block). Red: the tests did not compile before the merge; green after.
2. Common split (Logic.Common deleted): provider copies deleted, `Storage.DomainService` providers (Azure, S3, S3-compatible, SFTP, factory, `IStorageService`) moved to `Providers/` (namespaces and public API unchanged;
   the data copies were a superset of logic's). `ContentAccess/` has the policy, audit, repository and resolver (internal, `Storage.DomainService.ContentAccess`, collections unchanged);
   `Certificates/` has `CertificateStorageService`. `Storage.DomainService` gets InternalsVisibleTo `Api`. Functions' artifact store and Workflow's webhook store use the data providers (`.Url` of the signed URL).
   `Access/` is in `Proxy.DomainService/Access`, `Tracing/` in `Workflow.DomainService/Tracing`, `Secret/` in `Blocks.Secrets/Catalog` (internal; `AddSecretCatalog()`; IVT `Api`; PublicAPI analyzer passes).
   `Language/` and `Monitor/` had full equivalents (Localization and Monitor.DomainService, which logic's copies came from); logic's copies are deleted. No public API change in `Storage.DomainService`
   (PublicAPI.Unshipped untouched; Drivers.Tests pass).
3. `ContentAccessParityTests` (4, EphemeralMongo, seeded the old way: string enums, collection names `ContentAccessPolicies` and `ContentAuditLogs`, no other collection created).
4. Task 19: `Logic.CloudConfiguration` and `Logic.Identifier` deleted. `Configuration.DomainService` gets `LogicNotificationReader` (logic's two notification reads: impersonated -> `BlocksRootDb` and
   key-value rows with `impersonated:false`). `server/src/Hosts/Api/Composition/Logic/LegacyShapes.cs`: `LogicNotificationConfigurationMapper.ToLogicShape(NotificationConfigurationDetail)` and
   `LogicProjectGet` (keeps the 200 + `errors` body for `context_not_found` and `project_not_exist` where os's service would throw; drops os's later fields). `Api.Tests/Logic/DedupeParityTests` (9) with fixtures in
   `Api.Tests/Logic/Fixtures` recorded from the old logic code on the same seed just before it was deleted.
5. Tests: see docs/test-exclusions.md.

## Count arithmetic (logic cut-off 4,968)
Moved 4,026 (A) + 45 (Common 19, Secret 6, Services/Storage 20) = 4,071; less 31 stage A tests of deleted code (28 `CloudConfigurationBuiltInRulesTests`, `CloudRepository_NeverWritesKv`, the Mail registration test,
the resolver row of `Singletons_HoldNoMutableState`) = **4,040 moved**. Excluded: 73 (Identifier group; os has the same-named classes) + 31 = **104**. Still stage B2: 942 - 45 - 73 = **824**. 4,040 + 104 + 824 = 4,968.

## Deviations and concerns
- `Storage.DomainService.ContentAccess` has the resolver and repository under their old names (`IContentAccessResolver`, `IContentAccessRepository`); there was no `IContentAccessService` in logic, so the plan's name was not created. They are internal.
- Logic's own `FileManagementService`, file repositories and entities were deleted: no controller used them (the logic Api's StorageController uses the driver). The plan's "Files, FileVersions, Directorys as before" is therefore the data implementation's; the parity test pins the collection names.
- `IMonitorObservabilityService` (a pass-through facade over the monitor services) was not moved; B2 binds the logic monitor routes to Monitor.DomainService directly. Logic's `LanguageController` likewise uses Localization's `ILanguageManagementService`.
- The Redis throttle uses `ICacheClient` (SET NX), not `IDistributedSemaphore`; the plan allowed "a Redis counter".
- os's `Project/Get` `Applications` are `ApplicationDto`, logic's were `Applications`; identical JSON only for the fixture (empty list). Check with real data in B2.
- os's notification Save refuses built-in changes with a different error shape than logic's service did; logic's Api never routed Save or Delete.

## Coordinator note: the 8 `api/Monitor/*` routes in snapshot/logic.json
`LegacyOsRouteResolver.AreaNamedLegacyArea` sends `/api/Monitor/*` to monitor. Logic's identical paths (all GET, not anonymous) and their monitor counterparts (same path, monitor.json):
`api/Monitor/GetIncidentList`, `GetMonitorById`, `GetMonitorDetails`, `GetMonitorDownTime`, `GetMonitorList`, `GetMonitorListByRepoId`, `GetMonitorResponseTime`, `IsExternalServiceConfigured`.
Monitor has all eight at the same path (plus 11 more). Resolver not changed; the rule is for B2.
