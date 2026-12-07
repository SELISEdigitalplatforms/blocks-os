JSON bodies of the 9 messages blocks-logic-worker consumes, as the cut-off (2026-11-16, blocks-logic cc53d938) types
serialize them: SendMail, AddExcuationNodeEvent, WorkflowImportEvent, DataChangeEvent, BlocksAction, EmailTriggerEvent,
PublishScheduleCommand, ErrorTriggerEvent, PushRequested.

Generated on 2026-11-17 by a throwaway console program outside the repo that referenced the cut-off
Workflow.DomainService project (import/blocks-logic/server at commit 001db59, which pulls in the cut-off Mail and
Scheduler projects) and SeliseBlocks.Genesis.OS 4.6.4 (the cut-off version; BlocksAction and PushRequested are Genesis
types). It filled every public settable property with a distinguishable value (strings "value-<Property>", enums
their second member, one element per list and dictionary) and serialized with System.Text.Json default options, as
Genesis's message clients serialize a payload. The files are its output, unedited.

They live in their own folder because PublishScheduleCommand and BlocksAction already have os/localization fixtures of the
same name in messages/ (localization's PublishScheduleCommand is a different type). LogicHost/LogicMessageCompatTests
reads them.

Three more files are NOT from the cut-off types: FunctionDeployFinished.json, FunctionServiceMonitor.json and
FunctionTenantMinutes.json are the bodies the blocks-functions service sends on the queue
blocks_logic_function_service_events (contract: blocks-functions packages/contracts/src/fnsys.ts, written 2026-12-06),
with every optional field set. They keep the contract's JSON and the Genesis type names honest.

DataTransferJobMessage.json is NOT from a cut-off type either: the shared data transfer job message (story #258, new in
2026-12) has no old sender. It is the body the Api sends on blocks_logic_data_transfer_listener: the job id only.
