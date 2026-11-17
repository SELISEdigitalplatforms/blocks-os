JSON bodies of the 13 messages blocks-os-worker consumes, as the cut-off (2026-11-16) types serialize them.
Genesis types (Tenant, BlocksAction): generated with System.Text.Json from SeliseBlocks.Genesis.OS 4.6.4 by a
throwaway console program outside the repo (all properties set). os types: written by hand from the cut-off
type definitions (import/blocks-os 2405f4c1), every public property present, values chosen to be distinguishable.
Add one file per message type; MessageCompatTests picks up the files listed in its data.

Genesis version: the old os service used SeliseBlocks.Genesis.OS 4.6.3; the message and envelope types
(ConsumerMessage<T>, BlocksAction, Tenant) were checked equal to 4.6.4, the version these fixtures use.
*.legacy.json: bodies from before optional properties existed (CreateUserByEmailPostEvent without Success,
FailureReason, KeyExpiresAtUtc; EmailTemplateCopyCommand without Existing). *.withsnapshot.json: the
BuiltInNotificationConfigurationChangedEvent with a populated Snapshot.

blocks-data-worker (Task 13): SchemaExportEvent, SchemaImportEvent, CreateDefaultDirectoryEvent (DataMessageCompatTests),
written by hand from the type definitions at the cut-off (blocks-data cc09fab2; Stage A moved the types without
changing their members), every public property present. SchemaExportEvent.minimal.json: only the two required
properties; the rest take their defaults.
