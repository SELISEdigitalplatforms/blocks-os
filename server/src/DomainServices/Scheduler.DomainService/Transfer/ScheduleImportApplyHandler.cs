using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
using Configuration.DomainService.Organizations;
using Microsoft.Extensions.Logging;
using Scheduler.DomainService.Dtos.Requests;
using Scheduler.DomainService.Repositories;
using Scheduler.DomainService.Services;

namespace Scheduler.DomainService.Transfer
{
    /// <summary>
    /// The schedule import job (spec #285 6.6), run by S2 in the requester's context. Trusts nothing computed before:
    /// recomputes every row, checks the choices again and creates each chosen row through the existing Create, inactive,
    /// in file order. A row's failure is a failed row; the next row goes on. Logs ids, row keys and exception types only.
    /// </summary>
    public sealed partial class ScheduleImportApplyHandler : ITransferImportHandler
    {
        private const string _enqueueFailed = "enqueue_failed";
        private const string _organizationNotFound = "organization_not_found";
        private const string _validationFailed = "validation_failed";
        private const string _internalSchedule = "internal_schedule";

        private readonly IScheduleService _schedules;
        private readonly IDataTransferHelper _helper;
        private readonly IOrganizationReader _organizations;
        private readonly ILogger<ScheduleImportApplyHandler> _logger;
        private readonly ScheduleImportMatcher? _matcher;

        public ScheduleImportApplyHandler(IScheduleService schedules, IDataTransferHelper helper, IOrganizationReader organizations, ILogger<ScheduleImportApplyHandler> logger,
            IScheduleRepository? repository = null)
        {
            _schedules = schedules;
            _helper = helper;
            _organizations = organizations;
            _logger = logger;
            _matcher = repository is null ? null : new ScheduleImportMatcher(repository, helper);
        }

        public string Area => TransferAreas.Scheduler;

        public async Task<ImportResult> ApplyAsync(TransferImportContext context, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(context);
            var items = context.Items.Select(i => i?.DeepClone() as JsonObject).ToList();
            var rows = ScheduleTransferRules.Rows(items);
            // Revision 6.9: the matches as they are now, so an update of a schedule changed since the preview is TARGET_CHANGED.
            var matched = _matcher is null || !context.SamePlace ? new Dictionary<int, Schedule>() : await _matcher.MatchAsync(items, rows).ConfigureAwait(false);
            var choices = _helper.ValidateChoices(
                new ImportApplyRequest<JsonObject?> { Items = items, MaskedValues = context.MaskedValues, SourceVersion = context.SourceVersion, Rows = context.Rows },
                rows);

            // The user's values, then one organization read for every written row.
            var creates = new List<int>();
            for (var i = 0; i < items.Count; i++)
            {
                if (choices[i].Action == ImportRowChoice.ActionSkip || choices[i].ReasonCode is not null || items[i] is null) continue;
                foreach (var (field, value) in choices[i].Fields) ScheduleTransferRules.SetField(items[i]!, field, value);
                creates.Add(i);
            }

            var organizationIds = creates.Select(i => ScheduleTransferService.Organization(items[i]))
                .Where(o => o != ScheduleTransferRules.DefaultOrganization).Distinct(StringComparer.Ordinal).ToList();
            var enabled = organizationIds.Count > 0
                ? await _organizations.GetEnabledAmongAsync(organizationIds, ct).ConfigureAwait(false)
                : new HashSet<string>();

            var results = new List<ImportResultRow>(items.Count);
            for (var i = 0; i < items.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var row = rows[i];
                if (choices[i].Action == ImportRowChoice.ActionSkip)
                {
                    results.Add(Result(row, ImportResultRow.OutcomeSkipped, DataTransferCodes.SkippedByUser));
                }
                else if (choices[i].ReasonCode is { } reason)
                {
                    results.Add(Result(row, ImportResultRow.OutcomeFailed, reason));
                }
                else if (ScheduleTransferRules.Check(items[i]) is { } invalid)
                {
                    results.Add(Result(row, ImportResultRow.OutcomeFailed, invalid));
                }
                else if (ScheduleTransferService.Organization(items[i]) is var organization
                         && organization != ScheduleTransferRules.DefaultOrganization && !enabled.Contains(organization))
                {
                    results.Add(Result(row, ImportResultRow.OutcomeFailed, ScheduleTransferCodes.OrganizationNotFound));
                }
                else if (choices[i].Action == ImportRowChoice.ActionUpdate && matched.TryGetValue(i, out var target))
                {
                    results.Add(await UpdateAsync(context.JobId, row, items[i]!, target).ConfigureAwait(false));
                }
                else
                {
                    results.Add(await CreateAsync(context.JobId, row, items[i]!).ConfigureAwait(false));
                }
            }

            return ImportResult.From(ScheduleTransferRules.Format, results);
        }

        [SuppressMessage("Design", "CA1031", Justification = "Any failure of one row is CREATE_FAILED for that row; the next row goes on (spec 6.6).")]
        private async Task<ImportResultRow> CreateAsync(string jobId, PreviewRow row, JsonObject item)
        {
            try
            {
                var response = await _schedules.CreateScheduleAsync(Request(item)).ConfigureAwait(false);
                var errors = response.Errors ?? new Dictionary<string, string>();
                if (response.IsSuccess || (errors.ContainsKey(_enqueueFailed) && !string.IsNullOrEmpty(response.ItemId)))
                {
                    var created = Result(row, ImportResultRow.OutcomeCreated, null);
                    created.NewId = response.ItemId;
                    return created;
                }

                var reason = errors.ContainsKey(_organizationNotFound) ? ScheduleTransferCodes.OrganizationNotFound
                    : errors.ContainsKey(_validationFailed) ? DataTransferCodes.ValidationFailed
                    : DataTransferCodes.CreateFailed;
                return Result(row, ImportResultRow.OutcomeFailed, reason);
            }
            catch (Exception ex)
            {
                LogCreateFailed(_logger, BlocksContext.GetContext()?.TenantId ?? string.Empty, jobId, row.Key, ex.GetType().Name);
                return Result(row, ImportResultRow.OutcomeFailed, DataTransferCodes.CreateFailed);
            }
        }

        /// <summary>
        /// Updates the matched schedule through the existing Update with the file's fields, keeping its active state and its
        /// signing secret (neither is in the file).
        /// </summary>
        [SuppressMessage("Design", "CA1031", Justification = "Any failure of one row is UPDATE_FAILED for that row; the next row goes on.")]
        private async Task<ImportResultRow> UpdateAsync(string jobId, PreviewRow row, JsonObject item, Schedule target)
        {
            try
            {
                var create = Request(item);
                var response = await _schedules.UpdateScheduleAsync(new UpdateScheduleRequestDto
                {
                    ItemId = target.ItemId,
                    Name = create.Name,
                    Description = create.Description,
                    Payload = create.Payload,
                    CronExpression = create.CronExpression,
                    StartDate = create.StartDate,
                    EndDate = create.EndDate,
                    TimeZone = create.TimeZone,
                    Webhook = new WebhookConfiguration
                    {
                        Url = create.Webhook.Url,
                        Method = create.Webhook.Method,
                        Headers = create.Webhook.Headers,
                        SigningSecret = target.Webhook?.SigningSecret,
                    },
                    IsActive = target.IsActive,
                    OrganizationId = create.OrganizationId,
                    Tags = create.Tags,
                    Language = create.Language,
                }).ConfigureAwait(false);
                var errors = response.Errors ?? new Dictionary<string, string>();
                if (response.IsSuccess || errors.ContainsKey(_enqueueFailed))
                {
                    var updated = Result(row, ImportResultRow.OutcomeUpdated, null);
                    updated.NewId = target.ItemId;
                    return updated;
                }

                var reason = errors.ContainsKey(_internalSchedule) ? DataTransferCodes.UpdateNotAllowed
                    : errors.ContainsKey(_organizationNotFound) ? ScheduleTransferCodes.OrganizationNotFound
                    : errors.ContainsKey(_validationFailed) ? DataTransferCodes.ValidationFailed
                    : DataTransferCodes.UpdateFailed;
                return Result(row, ImportResultRow.OutcomeFailed, reason);
            }
            catch (UnauthorizedAccessException)
            {
                return Result(row, ImportResultRow.OutcomeFailed, DataTransferCodes.UpdateNotAllowed);
            }
            catch (Exception ex)
            {
                LogUpdateFailed(_logger, BlocksContext.GetContext()?.TenantId ?? string.Empty, jobId, row.Key, ex.GetType().Name);
                return Result(row, ImportResultRow.OutcomeFailed, DataTransferCodes.UpdateFailed);
            }
        }

        /// <summary>The Create request of a checked item: inactive, no signing secret; Create sets kind, trigger and audit fields.</summary>
        internal static CreateScheduleRequestDto Request(JsonObject item)
        {
            var headers = ScheduleTransferRules.Headers(item);
            return new CreateScheduleRequestDto
            {
                Name = ScheduleTransferRules.Text(item["name"]) ?? string.Empty,
                Description = ScheduleTransferRules.Text(item["description"]),
                Payload = ScheduleTransferRules.Text(item["payload"]) ?? string.Empty,
                CronExpression = ScheduleTransferRules.Text(item["cronExpression"]) ?? string.Empty,
                StartDate = ScheduleTransferRules.Date(item["startDate"]),
                EndDate = ScheduleTransferRules.Date(item["endDate"]),
                TimeZone = ScheduleTransferRules.Text(item["timeZone"]),
                Webhook = new WebhookConfiguration
                {
                    Url = ScheduleTransferRules.Text((item["webhook"] as JsonObject)?["url"]) ?? string.Empty,
                    Method = ScheduleTransferRules.Text((item["webhook"] as JsonObject)?["method"]) ?? "POST",
                    Headers = (item["webhook"] as JsonObject)?["headers"] is JsonObject ? headers : null,
                    SigningSecret = null,
                },
                IsActive = false,
                OrganizationId = ScheduleTransferRules.Text(item["organizationId"]),
                Tags = item["tags"] is JsonArray tags ? tags.Select(ScheduleTransferRules.Text).OfType<string>().ToList() : null,
                Language = ScheduleTransferRules.Text(item["language"]),
            };
        }

        private static ImportResultRow Result(PreviewRow row, string outcome, string? reasonCode) => new()
        {
            Key = row.Key,
            Name = row.Name,
            Outcome = outcome,
            ReasonCode = reasonCode,
        };

        [LoggerMessage(Level = LogLevel.Error, Message = "Schedule import job {JobId} for tenant {TenantId}: row {RowKey} was not created ({ExceptionType}).")]
        private static partial void LogCreateFailed(ILogger logger, string tenantId, string jobId, string rowKey, string exceptionType);

        [LoggerMessage(Level = LogLevel.Error, Message = "Schedule import job {JobId} for tenant {TenantId}: row {RowKey} was not updated ({ExceptionType}).")]
        private static partial void LogUpdateFailed(ILogger logger, string tenantId, string jobId, string rowKey, string exceptionType);
    }
}
