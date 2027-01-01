# Glossary history

Every change to a glossary term is recorded as an append-only history entry: who made it, when, from which path,
and which values changed. Two endpoints read the history and restore a term to a recorded version; the console
uses both to show a term's history and restore it.

Code: `server/src/DomainServices/Localization.DomainService` — `Repositories/Glossary/GlossaryHistory*.cs`,
`Services/Glossary/GlossaryHistory*.cs`, `Services/Glossary/GlossaryChangeOrigin.cs`; API:
`server/src/Hosts/Api/Controllers/Localization/GlossaryHistoryController.cs`.

## Stored entry

Collection `GlossaryHistory` in the tenant database. Entries are insert-only: the product never updates or deletes
them, deleting a term or a module keeps its history, and there is no TTL.

| Field | Meaning |
|---|---|
| `_id` (`ItemId`) | GUID |
| `GlossaryId`, `GlossaryName` | the term; the name after the change (for `Deleted`, the name before) |
| `Action` | `Created`, `Updated`, `Restored`, `Deleted`, `ModuleAdded`, `ModuleRemoved` |
| `Source` | `Save`, `Import`, `Restore`, `Delete`, `ModuleTagging`, `ModuleDeleted` |
| `OperationId` | one per request, per import job, per `Module/TagGlossary` call |
| `UserId` | the caller (`BlocksContext`); null for a system change |
| `CreateDate` | UTC, set by the recorder |
| `VersionBefore`, `VersionAfter` | stored versions (null for `Created` / `Deleted`) |
| `Before`, `After` | snapshots of the stored term (null for `Created` / `Deleted`) |
| `ChangedFields` | field ids below; never empty |
| `StatusBefore`, `StatusAfter` | effective status, lower case |
| `ModuleId` | `ModuleAdded` / `ModuleRemoved` only |
| `RestoredFromId` | `Restored` only: the entry restored |
| `AffectedKeyCount` | `Deleted` only: keys untagged, late tags included |

Indexes (created in the background on first use, per tenant): `ix_glossaryid_createdate`, `ix_createdate`,
`ix_changedfields_createdate`, `ix_glossaryid_statusafter`.

### Field ids

Changes compare **effective** values, as the matcher and the read DTO see them, so a term that is not migrated yet
never shows a spurious change: rule, case sensitivity, variants, translations and status come from
`GlossaryTerminologyResolver`; the definition is the context without its `⟦rule:…⟧` marker; the internal note is the
plain note of Track A JSON. `Version`, `LastUpdate*`, `NormalizedName` and `SchemaVersion` are never compared.

`name`, `rule`, `status`, `caseSensitive`, `variants` (any order), `translations.<culture>.value`,
`translations.<culture>.forbiddenValues` (any order), `definition`, `internalNote`, `partOfSpeech`, `usageExamples`
(order matters), `type`, `language`, `scope` (IsGlobal), `modules` (any order).

## When an entry is written

The entry is written **after** the change succeeds, from the stored documents before and after.

| Change | Entry |
|---|---|
| `Glossary/Save` without ItemId | `Created` / `Save` (`Import` from the glossary import) |
| `Glossary/Save` with ItemId | `Updated` / `Save` (or `Import`); **none** when no field id changed — the Version still increases |
| `Glossary/Restore` | `Restored` / `Restore` |
| `Glossary/Delete` | `Deleted` / `Delete` |
| `Module/TagGlossary` | `ModuleAdded` or `ModuleRemoved` / `ModuleTagging`, one per glossary whose modules changed, one operation id |
| Module delete | `ModuleRemoved` / `ModuleDeleted` for each glossary it was tagged on |

### Not recorded

- The glossary migration (`Glossary/Migrate`, dry run or not). The next recorded change's `Before` holds the migrated
  document.
- A failed change: validation, version conflict, missing term, duplicate name, same-term conflict, unexpected error,
  or a delete that fails at the untag or delete step.
- History before release: terms start their history at their first change after release (no backfill).
- A failed history insert: the change keeps its normal response and one error is logged with the glossary id, action
  and operation id (never term values).

`GlossaryEnforcement:Enabled` does not affect history; it is recorded and served whatever the flag's value. The glossary
import (and an environment migration that runs through it) shares one operation id per import job.

## `GET /Glossary/History`

Gate: `[Authorize]`, the same as `Glossary/Get`.

| Query | Default | Rule |
|---|---|---|
| `GlossaryId` | — | only that term (it may be deleted) |
| `Actions` (repeatable) | all | each an action above, any letter case |
| `UserId` | — | exact |
| `StatusChangesOnly` | false | entries whose changed fields contain `status` (Created and Deleted entries always do) |
| `From`, `To` | — | inclusive, UTC; From ≤ To |
| `PageNumber` | 0 | ≥ 0 |
| `PageSize` | 20 | 1–50 |

Newest first (`CreateDate`, then id). The response carries `totalCount`, `items` and, when `GlossaryId` is given,
`lastApproval` (the newest entry that moved the term to Approved, a creation as Approved included; otherwise null).
Each item has `action` and `source` in camelCase (`updated`, `moduleAdded`, `moduleTagging`), `userName` ("First Last",
else the email, else the user id; `"System"` when there is no user), `isRestorable`, and `changes`: `{field, before,
after}` with string-array values (`[]` when empty, booleans as `"true"` / `"false"`).

400 (`{isSuccess:false, errors}`), with no query run:
- `PageSize`: "PageSize must be between 1 and 50, and PageNumber 0 or more."
- `Actions`: "Unknown action: <value>." (the value trimmed to 50 characters)
- `CreateDate`: "From must be on or before To."

## `POST /Glossary/Restore`

Gate: `ProtectedEndPoint(blocks-localization::glossary::save)`. Body: `{ "historyItemId": "…", "version": 5 }`, where
`version` is the term's current version.

The term gets every field of the entry's `After` snapshot, as effective values (so the result is `SchemaVersion` 2,
with no rule marker and no Track A JSON), except `scope` and `modules`, which keep their current values. The write goes
through the same validated path as Save (name uniqueness, same-term conflict, versioned replace), invalidates the
matcher, queues the key re-check, and records one `Restored` entry. Only whole versions are restored; deleted terms
cannot be restored.

| Case | Response |
|---|---|
| Restored | 200 `{success:true}` |
| Entry not in the caller's tenant | 404 `{HistoryItemId: "History entry not found."}` |
| `Deleted` entry, or no after version | 400 `{HistoryItemId: "This entry has no version to restore."}` |
| Term deleted since | 400 `{ItemId: "Glossary item not found"}` |
| Stale `version`, or a concurrent save won | 400 `{Version: "This glossary was changed by someone else. Reload and try again."}` |
| Name used by another term | 400, the same `Name` error Save returns |
| The term already has these values | 400 `{HistoryItemId: "The term already matches this version."}` — nothing is written |
| Missing `historyItemId` / `version` | 400 `{HistoryItemId: "HistoryItemId is required."}` / `{Version: "Version is required."}` |

No existing request or response changed: `Glossary/Save`, `Glossary/Delete` and `Module/TagGlossary` answer as before,
and CLI and extension saves are recorded as `Save`.

## Benchmark

`GlossaryHistoryBenchmarkTests` (opt-in) runs every write path without and with the recorder against an ephemeral
MongoDB (20 warm-up and 200 measured runs, p50/p95) and the reads against 50,000 entries.

**Baseline (P0).** The baseline is the same service with the recorder left out, measured in the same run, on the
same data and machine. With no recorder the branch runs the code path of `dev` (the only other change on that path is
that Delete reads the stored document instead of the read DTO: the same single `find` by id). A same-run baseline is
used instead of a separate run on the `dev` commit because the benchmark needs the new types to compile, and because
two runs on a developer machine differ by more than the budgets being checked. The key repository is a test double
in both arms, so the delete figure is the history work alone (untagging 1,000 keys costs the same in both arms).
The import arms alternate in rounds of 100 rows, so both see the same collection growth.

```bash
BLOCKS_GLOSSARY_HISTORY_PERF=1 dotnet test server/tests/Localization.DomainService.Tests -c Release \
  --filter "Category=GlossaryHistoryPerf" --logger "console;verbosity=detailed"
```

## Acceptance coverage

Test classes are in `server/tests/Localization.DomainService.Tests` unless marked *(Api)* (`server/tests/Api.Tests`).
*(Host)* tests run the real Api host (Testcontainers; they need Docker and run in CI on Linux).

| Criterion | Tests |
|---|---|
| H1 | `GlossaryManagementServiceHistoryTests.H1_a_create_records_one_Created_entry_with_the_stored_document` |
| H2 | `GlossaryHistoryRecorderTests.H2_H3_an_update_writes_one_entry_with_exactly_the_changed_fields_and_both_versions`, `GlossaryHistoryRecorderTests.Each_field_change_is_reported_under_its_field_id_alone` |
| H3 | `GlossaryHistoryRecorderTests.H2_H3_…`, `GlossaryHistoryRepositoryMongoTests.H9_…`, *(Host)* `GlossaryHistoryHostTests.History_binds_repeated_actions_from_the_query_and_answers_in_the_6_4_shape` |
| H4 | `GlossaryHistoryRecorderTests.H4_a_status_change_stores_lower_case_effective_statuses` |
| H5 | `GlossaryManagementServiceHistoryTests.H5_a_delete_records_the_stored_term_and_every_untagged_key_late_tags_included` |
| H6 | `GlossaryTransferItemsTests.Every_save_of_one_import_shares_one_import_operation_and_the_next_import_gets_another`, `GlossaryManagementServiceHistoryTests.A_save_with_an_origin_records_that_source_and_operation` |
| H7 | `ModuleManagementServiceHistoryTests.H7_Example7_tagging_records_one_entry_per_changed_glossary_with_one_operation_id`, `GlossaryHistoryRecorderTests.Module_changes_write_one_entry_per_changed_glossary_with_one_operation_id` |
| H8 | `ModuleManagementServiceHistoryTests.H8_deleting_a_module_records_ModuleRemoved_for_each_glossary_it_was_tagged_on` |
| H9 | `GlossaryHistoryRepositoryMongoTests.H9_one_terms_history_is_newest_first_paged_with_user_names_and_changes` |
| H10 | `GlossaryHistoryRepositoryMongoTests.H10_the_project_history_includes_deleted_terms_and_combines_filters`, *(Host)* `GlossaryHistoryHostTests.History_binds_repeated_actions_…` |
| H11 | `GlossaryHistoryRepositoryMongoTests.Example3_H11_status_changes_of_a_term_and_its_last_approval`, `…A_term_created_approved_has_its_creation_as_last_approval_and_the_project_query_has_none` |
| H12, H13 | `GlossaryManagementServiceHistoryTests.H12_H13_a_restore_sets_the_snapshot_values_keeps_scope_and_modules_and_records_a_Restored_entry` |
| H14 | `GlossaryManagementServiceHistoryTests.H14_a_legacy_snapshot_is_restored_as_structured_fields_without_marker_or_track_a_json` |
| C1 | `GlossaryHistoryRecorderTests.C1_a_failed_insert_is_logged_once_without_term_values_and_not_thrown`; `GlossaryManagementServiceHistoryTests.C1_a_failed_history_insert_keeps_the_save_and_its_success_response`, `…C1_a_delete_whose_history_insert_fails_still_succeeds`; `ModuleManagementServiceHistoryTests.C1_a_failed_history_insert_keeps_the_tagging_success`, `…C1_a_failed_history_read_before_the_update_never_blocks_the_tag_change` |
| C2 | `GlossaryManagementServiceHistoryTests.C2_a_save_refused_by_validation_records_nothing`, `…C2_a_version_conflict_or_a_missing_term_records_nothing`, `…C2_a_lost_versioned_replace_a_duplicate_name_or_an_unexpected_error_records_nothing`, `…C2_a_same_term_conflict_records_nothing` |
| C3 | `GlossaryHistoryRecorderTests.C3_a_save_that_changes_only_version_audit_fields_normalized_name_or_schema_writes_nothing`, `…A_legacy_document_is_compared_by_its_effective_values_so_migration_shows_no_change`, `GlossaryManagementServiceHistoryTests.Example2_a_save_that_matches_the_stored_values_bumps_the_version_but_records_nothing` |
| C4 | `GlossaryManagementServiceHistoryTests.C4_a_delete_that_fails_at_the_untag_or_the_delete_step_records_nothing` |
| C5 | `GlossaryManagementServiceHistoryTests.C5_an_entry_missing_from_the_tenant_is_not_found_and_changes_nothing`, `GlossaryHistoryRepositoryMongoTests.C5_another_tenants_entry_is_not_found_and_reads_stay_in_the_tenant`, *(Api)* `GlossaryHistoryControllerTests.C5_a_missing_entry_is_a_404_naming_HistoryItemId`, *(Host)* `GlossaryHistoryHostTests.C5_Restore_with_the_permission_reaches_the_service_and_an_unknown_entry_is_a_404` |
| C6 | `GlossaryManagementServiceHistoryTests.C6_a_Deleted_entry_has_no_version_to_restore` |
| C7 | `GlossaryManagementServiceHistoryTests.C7_a_term_deleted_since_the_entry_cannot_be_restored` |
| C8 | `GlossaryManagementServiceHistoryTests.C8_a_stale_version_or_a_lost_versioned_replace_is_a_version_conflict` |
| C9 | `GlossaryManagementServiceHistoryTests.C9_a_restored_name_used_by_another_term_returns_the_Save_name_error`, `…C9_a_restored_name_that_is_another_terms_spelling_returns_the_Save_same_term_error` |
| C10 | `GlossaryManagementServiceHistoryTests.C10_restoring_values_equal_to_the_current_term_is_refused_without_a_write` |
| C11 | *(Host)* `GlossaryHistoryHostTests.C11_Restore_without_the_glossary_save_permission_is_forbidden_and_changes_nothing`, *(Api)* `GlossaryHistoryControllerTests.History_has_the_same_gate_as_Get_and_Restore_needs_the_save_permission` |
| C12 | *(Api)* `GlossaryHistoryControllerTests.C12_Example5_an_invalid_page_is_a_400_without_a_query`, `…C12_an_unknown_action_is_named_trimmed_to_50_characters`, `…C12_From_after_To_is_a_400`, *(Host)* `GlossaryHistoryHostTests.Example5_an_out_of_range_page_size_is_a_400_with_the_spec_message` |
| C13 | `GlossaryHistoryRepositoryMongoTests.C13_every_filter_combination_of_History_uses_an_index_scan`, `GlossaryHistoryBenchmarkTests.History_reads_stay_within_the_section_5_budgets_with_50000_entries` (opt-in) |
| C14 | `GlossaryHistoryRepositoryMongoTests.C14_an_unknown_user_shows_the_user_id_and_no_user_shows_System` |
| C15 | `GlossaryManagementServiceHistoryTests.C15_history_and_restore_work_without_the_enforcement_pipeline` |
| C16 | `ModuleManagementServiceHistoryTests.C16_a_glossary_whose_modules_did_not_change_gets_no_entry_even_when_the_update_named_it` |
| C17 | `GlossaryMigrationServiceTests.C17_the_migration_has_no_history_dependency_so_its_rewrites_are_never_recorded` |
| Section 5 | `GlossaryHistoryBenchmarkTests.Write_paths_stay_within_the_section_5_budgets`, `…History_reads_stay_within_the_section_5_budgets_with_50000_entries` (opt-in) |
| Wiring | `AddLocalizationServicesTests.Spec40_resolves_the_glossary_history_and_gives_the_recorder_to_the_glossary_and_module_services` |

### API E2E on dev (section 10)

Run after deploying to dev, with account A (`glossary::save` and `glossary::delete`) and account B (view only); terms
prefixed `e2e-hist-`, module `e2e-hist-mod`. History entries remain after cleanup by design.

1. A creates `e2e-hist-Workspace` (Draft) → `History?glossaryId` has 1 `created` entry.
2. A saves German "Arbeitsplatz", then "Arbeitsbereich" → 2 `updated` entries with those before/after values.
3. A sets the status to Approved → `History?glossaryId&statusChangesOnly=true` has 2 entries; `lastApproval` names A.
4. A saves the same body again → the count is unchanged.
5. A restores the entry from step 2 (first save) with the current version → German is "Arbeitsplatz"; a `restored`
   entry has `restoredFromId`.
6. The same restore with the old version → 400 `Version`; with the current version → 400 "already matches".
7. B calls `Restore` → 403.
8. A tags and untags `e2e-hist-mod` → `moduleAdded` and `moduleRemoved` entries.
9. A imports a 3-row glossary file (2 new, 1 changed) → 3 entries sharing one `operationId`.
10. A deletes the term → `History?actions=deleted` shows it with `affectedKeyCount`; restoring that entry → 400.

