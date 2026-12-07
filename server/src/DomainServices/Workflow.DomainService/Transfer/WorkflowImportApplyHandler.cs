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
using Workflow.DomainService.Repositories;
using Workflow.DomainService.Utils;

namespace Workflow.DomainService.Transfer
{
    /// <summary>
    /// The workflow import job (spec #284 6.7), run by S2 in the requester's context. Trusts nothing computed before:
    /// recomputes every row, checks the choices again, and creates the chosen rows in file order with new ids, unpublished.
    /// A row's failure is a failed row; the next row goes on. Only ids and codes are logged.
    /// </summary>
    public sealed partial class WorkflowImportApplyHandler : ITransferImportHandler
    {
        private readonly WorkflowImportFieldRules _rules;
        private readonly IDataTransferHelper _helper;
        private readonly IWorkflowRepository _workflows;
        private readonly TimeProvider _time;
        private readonly ILogger<WorkflowImportApplyHandler> _logger;

        public WorkflowImportApplyHandler(
            WorkflowImportFieldRules rules,
            IDataTransferHelper helper,
            IWorkflowRepository workflows,
            TimeProvider time,
            ILogger<WorkflowImportApplyHandler> logger)
        {
            _rules = rules;
            _helper = helper;
            _workflows = workflows;
            _time = time;
            _logger = logger;
        }

        public string Area => TransferAreas.Workflow;

        public async Task<ImportResult> ApplyAsync(TransferImportContext context, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(context);
            var blocksContext = BlocksContext.GetContext();
            var tenantId = blocksContext?.TenantId ?? string.Empty;
            var userId = string.IsNullOrWhiteSpace(blocksContext?.UserId) ? "system" : blocksContext.UserId;

            // 1. Rows recomputed from the items, and the choices checked against them.
            var items = context.Items.Select(i => i?.DeepClone() as JsonObject ?? []).ToList();
            var check = await _rules.CheckAsync(items, context.MaskedValues, ct).ConfigureAwait(false);
            var choices = _helper.ValidateChoices(
                new ImportApplyRequest<JsonObject> { Items = items, MaskedValues = context.MaskedValues, SourceVersion = context.SourceVersion, Rows = context.Rows },
                check.Rows);

            // 2. The chosen field values, then the must-exist values checked again with them.
            for (var i = 0; i < items.Count; i++)
            {
                if (IsCreate(choices[i]))
                {
                    foreach (var (field, value) in choices[i].Fields) WorkflowImportFieldRules.SetField(items[i], field, value);
                }
            }

            var recheck = await _rules.CheckAsync(items, context.MaskedValues, ct).ConfigureAwait(false);
            var results = new ImportResultRow?[items.Count];
            for (var i = 0; i < items.Count; i++)
            {
                var row = recheck.Rows[i];
                if (choices[i].Action != ImportRowChoice.ActionCreate)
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

            // 3. New ids for the create set, and the alert targets among it (rows with an Error Trigger).
            var newIds = new Dictionary<int, string>();
            var targets = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < items.Count; i++)
            {
                if (results[i] is not null) continue;
                newIds[i] = Guid.NewGuid().ToString("N");
                if (WorkflowTransferPaths.Text(items[i]["sourceId"]) is { Length: > 0 } sourceId && WorkflowImportFieldRules.HasErrorTrigger(items[i]))
                {
                    targets.TryAdd(sourceId, i);
                }
            }

            // 4. Create in file order.
            for (var i = 0; i < items.Count; i++)
            {
                if (results[i] is not null) continue;
                var settings = Settings(items[i], newIds, targets, results, recheck.AlertTargets);
                results[i] = await CreateAsync(context.JobId, recheck.Rows[i], items[i], newIds[i], settings, tenantId, userId).ConfigureAwait(false);
            }

            return ImportResult.From(WorkflowTransferFormat.Name, results.Select(r => r!).ToList());
        }

        private static bool IsCreate(ImportRowChoiceCheck choice) => choice.Action == ImportRowChoice.ActionCreate && choice.ReasonCode is null;

        [SuppressMessage("Design", "CA1031", Justification = "Any other failure of one row is CREATE_FAILED for that row; the next row goes on (spec 6.7).")]
        private async Task<ImportResultRow> CreateAsync(string jobId, PreviewRow row, JsonObject item, string newId, WorkflowSettings settings, string tenantId, string userId)
        {
            try
            {
                var workflow = Build(item, newId, settings, tenantId, userId);
                await _workflows.CreateWorkflowAsync(workflow).ConfigureAwait(false);
                var created = Result(row, ImportResultRow.OutcomeCreated, null);
                created.NewId = newId;
                created.WebhookUrls = WebhookUrls(workflow, tenantId);
                return created;
            }
            catch (DataValidationException ex)
            {
                // The rule's field names only, never the values or messages.
                var fields = new JsonArray(ex.ToErrors().Select(e => (JsonNode?)e.Key).ToArray());
                return Result(row, ImportResultRow.OutcomeFailed, DataTransferCodes.ValidationFailed,
                    new Dictionary<string, JsonNode?>(StringComparer.Ordinal) { ["fields"] = fields });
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

        /// <summary>The entity of one row (6.6): new ids, target tenant, the import's clears, unpublished.</summary>
        private WorkflowEntity Build(JsonObject item, string newId, WorkflowSettings settings, string tenantId, string userId)
        {
            foreach (var node in WorkflowImportFieldRules.Nodes(item)) node.Node.Remove("pinData");
            var remapped = WorkflowImportFieldRules.Remap(item) ?? throw new InvalidOperationException("The item has no importable nodes.");
            foreach (var node in remapped.Nodes)
            {
                Clear(node);
            }

            WorkflowImportMapper.RewriteProjectIdentity(remapped.Nodes, tenantId);
            var now = _time.GetUtcNow().UtcDateTime;
            var workflow = new WorkflowEntity
            {
                ItemId = newId,
                TenantId = tenantId,
                Name = WorkflowTransferPaths.Text(item["name"]) ?? string.Empty,
                Description = WorkflowTransferPaths.Text(item["description"]) ?? string.Empty,
                OrganizationId = WorkflowTransferPaths.Text(item["organizationId"]) is { Length: > 0 } organization ? organization : "default",
                Tags = (item["tags"] as JsonArray ?? []).Select(WorkflowTransferPaths.Text).OfType<string>().ToList(),
                Language = WorkflowTransferPaths.Text(item["language"]),
                Nodes = remapped.Nodes,
                Edges = remapped.Edges,
                Settings = settings,
                IsDirty = true,
                IsPublished = false,
                PublishedVersionId = null,
                LastPublishedVersionId = null,
                PublishedMeta = null,
                TestMeta = null,
                CreatedDate = now,
                LastUpdatedDate = now,
                CreatedBy = userId,
                LastUpdatedBy = userId,
            };
            WorkflowProcessor.Sanitize(workflow);
            return workflow;
        }

        /// <summary>The values the import always clears (email mailbox, agent) or drops (schedule item id).</summary>
        private static void Clear(NodeEntity node)
        {
            node.Parameters ??= new BsonDocument();
            var (_, keys) = WorkflowImportFieldRules.ClearedKeys(node.Type ?? string.Empty);
            foreach (var name in node.Parameters.Names.Where(n => keys.Any(k => string.Equals(n, k, StringComparison.OrdinalIgnoreCase))).ToList())
            {
                node.Parameters[name] = string.Empty;
            }

            foreach (var name in node.Parameters.Names.Where(n => string.Equals(n, "scheduleItemId", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                node.Parameters.Remove(name);
            }
        }

        /// <summary>
        /// The file's settings with the alert rule of 6.6: remapped to a created row with an Error Trigger (unless that row
        /// already failed), kept for a visible target workflow with an Error Trigger, else cleared and disabled.
        /// </summary>
        private static WorkflowSettings Settings(JsonObject item, Dictionary<int, string> newIds, Dictionary<string, int> targets,
            ImportResultRow?[] results, IReadOnlySet<string> existingTargets)
        {
            if (item["settings"] is not JsonObject settings || settings["alert"] is not JsonObject alertJson) return new WorkflowSettings();

            var alert = new WorkflowAlert
            {
                IsEnabled = alertJson["isEnabled"] is not JsonValue enabled || !enabled.TryGetValue<bool>(out var isEnabled) || isEnabled,
                Mode = Mode(alertJson["mode"]),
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

        private static WorkflowAlertMode Mode(JsonNode? mode) => mode switch
        {
            JsonValue value when value.GetValueKind() == JsonValueKind.Number && value.TryGetValue<int>(out var number) && Enum.IsDefined(typeof(WorkflowAlertMode), number) => (WorkflowAlertMode)number,
            JsonValue value when Enum.TryParse<WorkflowAlertMode>(WorkflowTransferPaths.Text(value), ignoreCase: true, out var named) && Enum.IsDefined(named) => named,
            _ => WorkflowAlertMode.Workflow,
        };

        /// <summary>Both webhook URL shapes (D27) for each webhook trigger node of the created workflow, with the new ids.</summary>
        private static List<ImportWebhookUrl>? WebhookUrls(WorkflowEntity workflow, string tenantId)
        {
            var urls = workflow.Nodes
                .Where(n => n.Type == LogicConstants.WebhookTriggerNodeType && n.Category == LogicConstants.TriggerCategory)
                .SelectMany(n => new[]
                {
                    new ImportWebhookUrl { NodeId = n.Id, Kind = ImportWebhookUrl.KindTenantInPath, Url = $"/api/Workflow/Webhook/{tenantId}/{workflow.ItemId}/{n.Id}" },
                    new ImportWebhookUrl { NodeId = n.Id, Kind = ImportWebhookUrl.KindTenantFromHeader, Url = $"/api/Workflow/Webhook/{workflow.ItemId}/{n.Id}" },
                })
                .ToList();
            return urls.Count == 0 ? null : urls;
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
    }
}
