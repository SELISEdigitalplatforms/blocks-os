# Decisions of Phase 5, stage B1

## 2026-11-17: logic's endpoints return what they returned (controller ruling)

Live logic clients must keep working exactly as before, so logic's reads are logic-shaped (`server/src/Hosts/Api/Composition/Logic`), not os's:
- **Project/Get**: the tenant document's own `CreatedBy` (not the current owner), the applications unfiltered (PlatformDefault IAM and Studio included),
  the `isProduction` key on the detail always `false` (old logic never copied the stored value: `t-own` is stored with `IsProduction: true`
  and its recorded detail says `false`), and a document without `IsDisabled: false` (a missing field included) answers `project_not_exist` with status 200. The tenant is read once.
- **Project/Gets**: the `isProduction` key, the owned/shared split by `CreatedBy == userId`, shared groups with the caller's grants and the non-shared projects of the group.
- **People/Gets**: paging is Skip/Limit on the `ProjectPeoples` rows; the search term is any length, a case-insensitive substring of email, first or last name.
  **One allowed change: the term is escaped (`Regex.Escape`) before it becomes the pattern**, so a term with regex metacharacters is matched as text. Normal text gives the same results; a pattern
  such as `(a+)+$` can no longer be used against the database (ReDoS), and `.*` no longer matches everyone. The answer is os's response type: its extra keys (`role`, `accessPolicies`) are additive.
- **Service/GetAll**: the caller's tenant database while it still has `BlocksManagedServices` (an impersonating caller reads root), otherwise root; a referenced secret is read in the row's own tenant
  context (`TenantSecretReader`), the legacy cipher text goes through the salt ladder.
Fixtures in `server/tests/Api.Tests/Logic/Fixtures/identifier-*` were recorded from logic's old Identifier code (Logic.Identifier at the cut-off) on `LogicIdentifierSeed`.

## 2026-11-17: logic's monitor routes

`GetMonitorResponseTime` of logic's monitor routes returns empty, as in monitor (see docs/devops-handoff.md). The facade `IMonitorObservabilityService` was not moved.

## 2026-11-17: sender never throws

`IBuiltInNotificationSender` returns false on cancellation (nothing is sent) and fails open on a Redis that is down or hung (the wait is bounded to 1 s).
