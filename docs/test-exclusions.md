# Test exclusions

No test is excluded for reading old repo files.

The os Api-side host-level tests moved to `server/tests/Api.Tests` in Task 6 (`Os/**`; the console security tests
for `StyleNonce`, `ContentSecurityPolicy` and `SpaFallbackGuard`, which now live in `Blocks.Hosting`, in `Hosting/`).

Moved in Task 7 to `server/tests/Workers.Tests/`: every worker-side os test (`Worker/**` except
`PeriodicPingBackgroundServiceTests`, which `Shared.Tests/Hosting` already covers for the one shared
`Blocks.Hosting` copy of the service; the worker halves of `WebhookWiringTests`, `BuiltInNotificationActionTests`
(`MigrationFailedNotificationTests`) and `OsRepositoryDenialTests` (`UpdateResourceUsageConsumer`)).

## Logic (phase 5)

Cut-off: logic's `XUnitTest` project lists 4,968 test cases (3,522 distinct test methods; `--list-tests` on a throwaway
copy of `import/blocks-logic/server`). Stage A moved 4,026 of them; 942 wait for stage B ("stage B" below). Moved + stage B
= 4,026 + 942 = 4,968. Nothing is dropped. Where each stage A test went:

- `Workflow/**`, `Links/**`, `LogicResolver/LogicRepositoryDenialTests`, `Notifications/BuiltInNotificationCallSiteTests`,
  `Notifications/WorkflowNotificationServiceTests` and the repository half of `LogicWriteRulesTests` (now
  `LogicWriteRulesWorkflowRepositoryTests`): `server/tests/Workflow.DomainService.Tests`
- `Functions/**`: `Functions.DomainService.Tests`; `Mail/**` and `TestHelpers/FakeSmtpServerTests`: `Mail.DomainService.Tests`
- `Notification/**`, the rest of `Notifications/**`, `Routing/NotificationConfigKeyValueTests`: `Notification.DomainService.Tests`
- `Proxy/**`: `Proxy.DomainService.Tests`; `Scheduler/**`: `Scheduler.DomainService.Tests`
- `LogicResolver/{LogicDataAccessTests,LogicWriteRulesTests,KeepHiddenSetTests}` and `DataAccess/BlocksContextPrincipalAccessorTests`:
  `Shared.Tests/DataAccess` (they test the merged `Blocks.DataAccess`)
- Helpers: `TestHelpers/*` and `TestDoubles/PassThroughLogicDataAccess` became `Blocks.TestSupport`
  (`TestBlocksContext` gained `Create`/`SetImpersonated`; `PassThroughBlocksDataAccess` gained `KeepHiddenAsync`) and the new
  `Logic.TestSupport` (`CapturingLogger`, `FakeSmtpServer`, `MailSecretsTestDoubles`, `TestOutboundGuard`, `WebhookRequests`,
  `TenantPlacementFixture`, `FakeRedisDatabase`, `PerformanceFactAttribute`).

### Stage B (still under `import/blocks-logic/server/XUnitTest`)

Host-level tests (they need the logic Api, Worker or MailBoxSyncService host), tests of code that stage B splits
(`Common.InternalService`) and the Identifier copy that Task 19 dedupes. 942 cases:

| Folder | Cases | Classes |
| --- | ---: | --- |
| Api | 117 | CspReportEndpointTests (14), SecurityHeadersTests (42), SpaShellTests (29), StyleNonceTests (32) |
| Controllers | 190 | CertificateControllerTests (4), MailControllerTests (4), MailRequestModelValidationTests (1), NotifierControllerTests (20), NotifierRoutesTests (3), PeopleControllerTests (1), ProjectControllerTests (5), ProtectedTwinAuthorizationTests (97), StorageControllerTests (3), WebhookRequestLimitsTests (6), WorkflowControllerTests (46) |
| Functions (controllers and response shaping in the Api) | 254 | FunctionEventSettingsTests (24), FunctionRequestContractTests (28), FunctionSseAnswerTests (7), FunctionStreamingTests (7), FunctionSyncResponseTests (82), FunctionTransferTests (44), FunctionsControllerInvokeTests (46), FunctionsControllerRoutingTests (12), FunctionsControllerStreamRunTests (4) |
| Proxy (controllers) | 57 | ProxiesControllerAuthorizationTests (18), ProxiesControllerTests (39) |
| Scheduler (controller validation) | 11 | ScheduleExecutionRequestValidationTests (11) |
| Workflow (Worker consumers) | 32 | ActionStartGuardTests (3), ActionWorkflowTriggerTests (19), EmailTriggerStartAsyncTests (10) |
| Mail (Worker consumer) | 10 | MailTemplateTextSendPathTests (10) |
| Notification (controller) | 5 | PushWebConfigServiceTests (5) |
| Security (Api) | 24 | NotifierSendPermissionTests (11), SecretLogTests (13) |
| Worker | 32 | PeriodicPingBackgroundServiceTests (20), SchedulerTriggerConsumerTests (4), SendConsumerTests (1), WorkerMessageConfigurationTests (6), WorkflowImportConsumerTests (1) |
| MailBoxSyncService | 87 | ImapConnectionKeyTests (4), MailBoxSyncServiceTests (41), MailRepositoryTests (4), Office365GraphInboxPollerTests (25), SesEventsControllerTests (1), SnsEventProcessorTests (8), WorkerTests (4) |
| Routing (MailBoxSyncService placement) | 5 | NotificationPlacementTests (5) |
| Common (access evaluator, goes to Proxy) | 19 | EndpointAccessEvaluatorTests (19) |
| Secret (goes to Blocks.Secrets) | 6 | SecretCatalogServiceTests (6) |
| Services, Storage (go to Storage.DomainService) | 20 | CertificateStorageServiceTests (18), StorageServiceFactoryTests (2) |
| Identifier (Task 19 dedupe) | 73 | EncryptionHelperTests (7), IdentifierHelperTests (9), PeopleRepositoryTests (6), PeopleServiceTests (7), ProjectManagementServiceTests (4), ProjectRepositoryTests (8), ServiceManagementRepositoryTests (5), ServiceManagementTests (27) |

New in stage A, not part of the cut-off: `BlocksDataAccessKeepHiddenTests` (8), `LogicSchemasTests` (22) and the renamed
`BuiltInNotificationSenderTests.The_sender_is_registered_by_AddLogicBuiltInNotificationSender_so_every_host_gets_it`
(was `..._AddLogicDataAccess_...`).

## MailBoxSync (Task 23)

The stage B row "MailBoxSyncService | 87" splits as 78 moved + 9 left = 87; nothing is dropped.

- Moved to `server/tests/Workers.Tests/MailBoxSync/` (namespace `Workers.Tests.MailBoxSyncHost`), 78 cases:
  `ImapConnectionKeyTests` (4), `MailBoxSyncServiceTests` (41), `MailRepositoryTests` (4, now
  `MailBoxSyncRepositoryTests`), `Office365GraphInboxPollerTests` (25), `WorkerTests` (4, now `MailBoxSyncPollerTests`).
  Changes beyond namespaces: `ExistsAsync` takes the configuration id (dedup is per mailbox, design §9.2), so 4
  setups name it; `SyncInboxAsync` takes a cancellation token, so 5 Moq setups/verifies add
  `It.IsAny<CancellationToken>()`; the poller tests pass an always-granted lock and a no-op index (the lock and the
  index are proven on real Redis and Mongo by the new tests).
- Left in `import/blocks-logic/server/XUnitTest/MailBoxSyncService/SnsEventProcessorTests.cs` for the Api's logic area
  (Phase 5 B2), 9 cases: `SnsEventProcessorTests` (8) and `SesEventsControllerTests` (1). Their code stays in
  `import/blocks-logic/server/MailBoxSyncService/` (`SesEventsController`, `SnsEventProcessor`, `ISnsEventProcessor`);
  the SES event types they use moved to `Mail.DomainService/Ses` (namespace `Mail.DomainService.Ses`) and
  `IMailBoxSyncService.SyncOutgoingAsync` to `Mail.DomainService.MailboxSync`.
- `Routing/NotificationPlacementTests` (5) stays in stage B as before. Its mailbox case
  (`ManagedServiceAndMailboxOperations_KeepTheirSelectedTenant`) must use `MailBoxSyncRepository` and the 3-argument
  `ExistsAsync` when it moves.
- New in Task 23 (not part of the cut-off), 27 cases: `MailBoxSyncLockTests` (6), `MailBoxSyncRedisOutageTests` (3),
  `InboundMailIndexTests` (10), `MailBoxSyncHostTests` (7) and the `HostSecretTests` row `MailBoxSync.Worker` (1).
