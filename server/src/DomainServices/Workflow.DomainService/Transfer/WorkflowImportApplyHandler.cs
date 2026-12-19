using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;
using Blocks.DataAccess;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using Blocks.Genesis;
using Blocks.Genesis.DataAccess.Rules;
using Blocks.Genesis.Entities.Logic;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using Workflow.DomainService.Import;
using Workflow.DomainService.Dtos;
using Workflow.DomainService.Repositories;
using Workflow.DomainService.Services;
using Workflow.DomainService.Utils;

namespace Workflow.DomainService.Transfer
{
    /// <summary>
    /// The workflow import job (spec #284 6.7, revision 6.12), run by S2 in the requester's context. Trusts nothing computed
    /// before: recomputes every row and its match, checks the choices again, then in file order creates the chosen new rows
    /// and copies with new ids, unpublished, and updates the chosen matched workflows (republishing those that were
    /// published). A row's failure is a failed row; the next row goes on. Only ids and codes are logged.
    /// </summary>
    public sealed partial class WorkflowImportApplyHandler : ITransferImportHandler
    {
        private readonly WorkflowImportFieldRules _rules;
        private readonly IDataTransferHelper _helper;
        private readonly IWorkflowRepository _workflows;
        private readonly TimeProvider _time;
        private readonly ILogger<WorkflowImportApplyHandler> _logger;
        private readonly IWorkflowService? _publisher;
        private readonly WorkflowImportMatcher _matcher;

        public WorkflowImportApplyHandler(
            WorkflowImportFieldRules rules,
            IDataTransferHelper helper,
            IWorkflowRepository workflows,
            TimeProvider time,
            ILogger<WorkflowImportApplyHandler> logger,
            IWorkflowService? publisher = null)
        {
            _rules = rules;
            _helper = helper;
            _workflows = workflows;
            _time = time;
            _logger = logger;
            _publisher = publisher;
            _matcher = new WorkflowImportMatcher(workflows, helper, time);
        }

        public string Area => TransferAreas.Workflow;

        public async Task<ImportResult> ApplyAsync(TransferImportContext context, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(context);
            var blocksContext = BlocksContext.GetContext();
            var tenantId = blocksContext?.TenantId ?? string.Empty;
            var userId = string.IsNullOrWhiteSpace(blocksContext?.UserId) ? "system" : blocksContext.UserId;

            // 1. Rows and matches recomputed from the items, and the choices checked against them (an update whose
            //    workflow changed since the preview is TARGET_CHANGED).
            var items = context.Items.Select(i => i?.DeepClone() as JsonObject ?? []).ToList();
            var check = await _rules.CheckAsync(items, context.MaskedValues, ct).ConfigureAwait(false);
            if (context.SamePlace) await _matcher.MatchAsync(items, check.Rows, check.AlertTargets, tenantId, ct).ConfigureAwait(false);
            var choices = _helper.ValidateChoices(
                new ImportApplyRequest<JsonObject> { Items = items, MaskedValues = context.MaskedValues, SourceVersion = context.SourceVersion, Rows = context.Rows },
                check.Rows);

            // 2. The chosen field values, then the must-exist values checked again with them.
            for (var i = 0; i < items.Count; i++)
            {
                if (Writes(choices[i]))
                {
                    foreach (var (field, value) in choices[i].Fields) WorkflowImportFieldRules.SetField(items[i], field, value);
                }
            }

            var recheck = await _rules.CheckAsync(items, context.MaskedValues, ct).ConfigureAwait(false);
            var results = new ImportResultRow?[items.Count];
            for (var i = 0; i < items.Count; i++)
            {
                var row = recheck.Rows[i];
                row.Name ??= check.Rows[i].Name;
                if (choices[i].Action == ImportRowChoice.ActionSkip)
                {
                    results[i] = Result(row, ImportResultRow.OutcomeSkipped, DataTransferCodes.SkippedByUser);
                }
                else if (choices[i].ReasonCode is { } reason)
                {
                    results[i] = Result(row, ImportResultRow.OutcomeFailed, reason);
                }
                else if (row.Warnings.FirstOrDefault(w => w.Code == DataTransferCodes.ReferenceMissing) is { } missing)
                {
                    results[i] = Result(row, ImportResultRow.OutcomeFailed, DataTransferCodes.ReferenceMissing,
                        missing.Values?.Where(v => v.Key is "kind" or "name").ToDictionary(v => v.Key, v => v.Value?.DeepClone(), StringComparer.Ordinal));
                }
            }

            // 3. The id of each written row (new for a create or a copy, the matched one for an update), and the alert
            //    targets among them (rows with an Error Trigger).
            var newIds = new Dictionary<int, string>();
            var targets = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < items.Count; i++)
            {
                if (results[i] is not null) continue;
                newIds[i] = choices[i].Action == ImportRowChoice.ActionUpdate ? check.Rows[i].TargetId! : Guid.NewGuid().ToString("N");
                if (WorkflowTransferPaths.Text(items[i]["sourceId"]) is { Length: > 0 } sourceId && WorkflowImportFieldRules.HasErrorTrigger(items[i]))
                {
                    targets.TryAdd(sourceId, i);
                }
            }

            // 4. Write in file order.
            for (var i = 0; i < items.Count; i++)
            {
                if (results[i] is not null) continue;
                var settings = Settings(items[i], newIds, targets, results, recheck.AlertTargets);
                results[i] = choices[i].Action == ImportRowChoice.ActionUpdate
                    ? await UpdateAsync(context.JobId, recheck.Rows[i], items[i], newIds[i], choices[i].CurrentHash, settings, tenantId, userId).ConfigureAwait(false)
                    : await CreateAsync(context.JobId, recheck.Rows[i], items[i], newIds[i], settings, tenantId, userId).ConfigureAwait(false);
            }

            return ImportResult.From(WorkflowTransferFormat.Name, results.Select(r => r!).ToList());
        }

        private static bool Writes(ImportRowChoiceCheck choice) => choice.Action != ImportRowChoice.ActionSkip && choice.ReasonCode is null;

        [SuppressMessage("Design", "CA1031", Justification = "Any other failure of one row is CREATE_FAILED for that row; the next row goes on (spec 6.7).")]
        private async Task<ImportResultRow> CreateAsync(string jobId, PreviewRow row, JsonObject item, string newId, WorkflowSettings settings, string tenantId, string userId)
        {
            try
            {
                var workflow = WorkflowImportBuilder.Build(item, newId, settings, tenantId, userId, _time.GetUtcNow().UtcDateTime, keepStepIds: false);
                await _workflows.CreateWorkflowAsync(workflow).ConfigureAwait(false);
                var created = Result(row, ImportResultRow.OutcomeCreated, null);
                created.NewId = newId;
                created.WebhookUrls = WorkflowImportBuilder.WebhookUrls(workflow, tenantId);
                return created;
            }
            catch (DataValidationException ex)
            {
                return ValidationFailed(row, ex);
            }
            catch (UnauthorizedAccessException)
            {
                return Result(row, ImportResultRow.OutcomeFailed, WorkflowTransferCodes.CreateNotAllowed);
            }
            catch (Exception ex)
            {
                LogCreateFailed(_logger, jobId, row.Key, ex.GetType().Name);
                return Result(row, ImportResultRow.OutcomeFailed, DataTransferCodes.CreateFailed);
            }
        }

        /// <summary>
        /// Replaces the matched workflow's draft with the imported one, keeping its id, step ids, creation, publish state,
        /// row access, versions and executions; a workflow that was published is published again as a new version (D38).
        /// </summary>
        [SuppressMessage("Design", "CA1031", Justification = "Any other failure of one row is UPDATE_FAILED for that row; the next row goes on.")]
        private async Task<ImportResultRow> UpdateAsync(string jobId, PreviewRow row, JsonObject item, string targetId, string? previewHash, WorkflowSettings settings, string tenantId, string userId)
        {
            try
            {
                var existing = await _workflows.GetWorkflowAsync(tenantId, targetId).ConfigureAwait(false);
                var hashNow = await _matcher.CurrentHashAsync(tenantId, targetId).ConfigureAwait(false);
                if (existing is null || hashNow is null || !string.Equals(hashNow, previewHash, StringComparison.Ordinal))
                {
                    return Result(row, ImportResultRow.OutcomeFailed, DataTransferCodes.TargetChanged);
                }

                var now = _time.GetUtcNow().UtcDateTime;
                var workflow = WorkflowImportBuilder.Build(item, targetId, settings, tenantId, userId, now, keepStepIds: true);
                workflow.CreatedDate = existing.CreatedDate;
                workflow.CreatedBy = existing.CreatedBy;
                workflow.IsPublished = existing.IsPublished;
                workflow.PublishedVersionId = existing.PublishedVersionId;
                workflow.LastPublishedVersionId = existing.LastPublishedVersionId;
                workflow.PublishedMeta = existing.PublishedMeta;
                workflow.TestMeta = existing.TestMeta;
                workflow.Create = existing.Create;
                workflow.Read = existing.Read;
                workflow.Update = existing.Update;
                workflow.Delete = existing.Delete;
                await _workflows.UpdateWorkflowAsync(workflow).ConfigureAwait(false);

                var updated = Result(row, ImportResultRow.OutcomeUpdated, null);
                updated.NewId = targetId;
                updated.WebhookUrls = WorkflowImportBuilder.WebhookUrls(workflow, tenantId);
                if (existing.IsPublished && !await PublishAsync(jobId, row, tenantId, targetId, now).ConfigureAwait(false))
                {
                    updated.ReasonCode = WorkflowTransferCodes.PublishFailed;
                }

                return updated;
            }
            catch (DataValidationException ex)
            {
                return ValidationFailed(row, ex);
            }
            catch (UnauthorizedAccessException)
            {
                return Result(row, ImportResultRow.OutcomeFailed, DataTransferCodes.UpdateNotAllowed);
            }
            catch (Exception ex)
            {
                LogUpdateFailed(_logger, jobId, row.Key, ex.GetType().Name);
                return Result(row, ImportResultRow.OutcomeFailed, DataTransferCodes.UpdateFailed);
            }
        }

        [SuppressMessage("Design", "CA1031", Justification = "A failed publish leaves the updated draft; the row reports PUBLISH_FAILED.")]
        private async Task<bool> PublishAsync(string jobId, PreviewRow row, string tenantId, string workflowId, DateTime now)
        {
            if (_publisher is null) return false;
            try
            {
                var answer = await _publisher.PublishNewVersionAsync(tenantId, new WorkflowPublishNewVersionRequestDto
                {
                    WorkflowId = workflowId,
                    Name = $"Imported {now.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)} UTC",
                }).ConfigureAwait(false);
                return answer?.IsSuccess == true;
            }
            catch (Exception ex)
            {
                LogPublishFailed(_logger, jobId, row.Key, ex.GetType().Name);
                return false;
            }
        }

        private static ImportResultRow ValidationFailed(PreviewRow row, DataValidationException ex)
        {
            // The rule's field names only, never the values or messages.
            var fields = new JsonArray(ex.ToErrors().Select(e => (JsonNode?)e.Key).ToArray());
            return Result(row, ImportResultRow.OutcomeFailed, DataTransferCodes.ValidationFailed,
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal) { ["fields"] = fields });
        }

        /// <summary>
        /// The file's settings with the alert rule of 6.6: remapped to a created row with an Error Trigger (unless that row
        /// already failed), kept for a visible target workflow with an Error Trigger, else cleared and disabled.
        /// </summary>
        internal static WorkflowSettings Settings(JsonObject item, Dictionary<int, string> newIds, Dictionary<string, int> targets,
            ImportResultRow?[] results, IReadOnlySet<string> existingTargets)
        {
            if (item["settings"] is not JsonObject settings || settings["alert"] is not JsonObject alertJson) return new WorkflowSettings();

            var alert = new WorkflowAlert
            {
                IsEnabled = alertJson["isEnabled"] is not JsonValue enabled || !enabled.TryGetValue<bool>(out var isEnabled) || isEnabled,
                Mode = WorkflowImportBuilder.Mode(alertJson["mode"]),
                WorkflowId = WorkflowImportFieldRules.AlertWorkflowId(item),
            };

            if (alert.WorkflowId is { } target)
            {
                var inFile = targets.TryGetValue(target, out var index);
                if (inFile && results[index]?.Outcome != ImportResultRow.OutcomeFailed)
                {
                    alert.WorkflowId = newIds[index];
                }
                else if (inFile || !existingTargets.Contains(target))
                {
                    alert.WorkflowId = null;
                    alert.IsEnabled = false;
                }
            }

            return new WorkflowSettings { Alert = alert };
        }

        private static ImportResultRow Result(PreviewRow row, string outcome, string? reasonCode, IReadOnlyDictionary<string, JsonNode?>? values = null) => new()
        {
            Key = row.Key,
            Name = row.Name,
            Outcome = outcome,
            ReasonCode = reasonCode,
            Values = values,
        };

        [LoggerMessage(Level = LogLevel.Error, Message = "Workflow import job {JobId}: row {RowKey} was not created ({ExceptionType}).")]
        private static partial void LogCreateFailed(ILogger logger, string jobId, string rowKey, string exceptionType);

        [LoggerMessage(Level = LogLevel.Error, Message = "Workflow import job {JobId}: row {RowKey} was not updated ({ExceptionType}).")]
        private static partial void LogUpdateFailed(ILogger logger, string jobId, string rowKey, string exceptionType);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Workflow import job {JobId}: row {RowKey} was updated but not published ({ExceptionType}).")]
        private static partial void LogPublishFailed(ILogger logger, string jobId, string rowKey, string exceptionType);
    }
}
