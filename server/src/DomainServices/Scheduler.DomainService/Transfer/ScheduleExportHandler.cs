using System.Globalization;
using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using Blocks.Genesis;
using Microsoft.Extensions.Logging;
using Scheduler.DomainService.Repositories;

namespace Scheduler.DomainService.Transfer
{
    /// <summary>
    /// The schedule export job (spec #285 6.3, job part), run by S2 in the requester's context, so the read is held to the
    /// requester's view. Writes the file to <see cref="TransferExportContext.Output"/> only when every check passed; any
    /// failure throws and S2 keeps no file. Never truncates. Logs ids and exception types only.
    /// </summary>
    public sealed partial class ScheduleExportHandler : ITransferExportHandler
    {
        /// <summary>The item paths compared between the stored and the viewed schedule to find cleared values.</summary>
        private static readonly string[] _comparedFields =
            ["name", "description", "organizationId", "tags", "language", "cronExpression", "timeZone", "startDate", "endDate", "payload", "webhook"];

        private static readonly string[] _comparedWebhookFields = ["url", "method", "headers"];

        private readonly IScheduleRepository _schedules;
        private readonly IDataTransferHelper _helper;
        private readonly TimeProvider _time;
        private readonly ILogger<ScheduleExportHandler> _logger;

        public ScheduleExportHandler(IScheduleRepository schedules, IDataTransferHelper helper, TimeProvider time, ILogger<ScheduleExportHandler> logger)
        {
            _schedules = schedules;
            _helper = helper;
            _time = time;
            _logger = logger;
        }

        public string Area => TransferAreas.Scheduler;

        public async Task<TransferExportOutcome> RunAsync(TransferExportContext context, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(context);
            try
            {
                return await RunCheckedAsync(context, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not DataTransferException and not OperationCanceledException)
            {
                LogExportFailed(_logger, BlocksContext.GetContext()?.TenantId ?? string.Empty, context.JobId, ex.GetType().Name);
                throw;
            }
        }

        private async Task<TransferExportOutcome> RunCheckedAsync(TransferExportContext context, CancellationToken ct)
        {
            var parameters = ScheduleExportParameters.From(context.Parameters);
            var max = _helper.Limits.MaxImportItems;
            var ids = parameters.All ? null : (parameters.ItemIds ?? []).Distinct(StringComparer.Ordinal).ToList();
            var read = await _schedules.GetApplicationForExportAsync(ids, max).ConfigureAwait(false);

            var order = Enumerable.Range(0, read.Stored.Count).ToList();
            if (ids is not null)
            {
                var missing = ScheduleTransferService.Missing(ids, read);
                if (missing.Count > 0) throw ScheduleTransferService.NotFound(missing);
                order = [.. order.OrderBy(i => ids.IndexOf(read.Stored[i].ItemId))];
            }
            else if (order.Count == 0)
            {
                throw new DataTransferException(DataTransferCodes.ExportNoItems, Microsoft.AspNetCore.Http.StatusCodes.Status400BadRequest);
            }
            else if (order.Count > max)
            {
                throw ScheduleTransferService.TooMany(order.Count, max);
            }

            var items = new List<ScheduleTransferItem>(order.Count);
            var maskedValues = new List<MaskedValue>();
            var secretNames = new List<string>();
            foreach (var index in order)
            {
                var itemKey = items.Count.ToString(CultureInfo.InvariantCulture);
                var item = ScheduleTransferItem.From(read.View[index]);
                maskedValues.AddRange(Cleared(ScheduleTransferItem.From(read.Stored[index]).ToJson(), item.ToJson())
                    .Select(path => new MaskedValue { ItemKey = itemKey, Field = path, Kind = MaskedValue.KindCleared }));
                maskedValues.AddRange(Mask(item, _helper)
                    .Select(path => new MaskedValue { ItemKey = itemKey, Field = path, Kind = MaskedValue.KindMasked }));
                secretNames.AddRange(ScheduleTransferRules.SecretNames(item.ToJson()).Where(n => !secretNames.Contains(n, StringComparer.Ordinal)));
                items.Add(item);
            }

            var source = await _helper.GetSourceAsync(ct).ConfigureAwait(false);
            var envelope = _helper.Wrap(ScheduleTransferRules.Format, ScheduleTransferRules.CurrentVersion, items, secretNames, maskedValues, source, ScheduleImportMatcher.HashIgnore);
            var bytes = _helper.Serialize(envelope);
            await context.Output.WriteAsync(bytes, ct).ConfigureAwait(false);
            var name = $"schedule_export_{_time.GetUtcNow().UtcDateTime.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)}.json";
            return new TransferExportOutcome(name, "application/json", items.Count);
        }

        /// <summary>The paths set in the stored item that the requester's view cleared (a View column rule).</summary>
        private static List<string> Cleared(JsonObject stored, JsonObject view)
        {
            var paths = new List<string>();
            foreach (var field in _comparedFields)
            {
                if (stored[field] is null || JsonNode.DeepEquals(stored[field], view[field])) continue;
                if (field == "webhook" && stored[field] is JsonObject storedWebhook && view[field] is JsonObject viewWebhook)
                {
                    paths.AddRange(_comparedWebhookFields
                        .Where(f => storedWebhook[f] is not null && !JsonNode.DeepEquals(storedWebhook[f], viewWebhook[f]))
                        .Select(f => $"webhook.{f}"));
                }
                else
                {
                    paths.Add(field);
                }
            }

            return paths;
        }

        /// <summary>
        /// Masks literal credentials (S1 Secrets): header values under sensitive names, URL credentials and, in a JSON
        /// payload, strings under sensitive keys. <c>{{$VAR.name}}</c> values are kept. Returns the masked paths.
        /// </summary>
        internal static List<string> Mask(ScheduleTransferItem item, IDataTransferHelper helper)
        {
            var paths = new List<string>();
            if (item.Webhook is { } webhook)
            {
                foreach (var (key, value) in (webhook.Headers ?? []).ToList())
                {
                    var shown = helper.MaskValue(key, value);
                    if (string.Equals(shown, value, StringComparison.Ordinal)) continue;
                    webhook.Headers![key] = shown ?? string.Empty;
                    paths.Add($"webhook.headers.{key}");
                }

                if (webhook.Url is { Length: > 0 } url)
                {
                    var shown = helper.MaskUrlCredentials(url, out var masked);
                    if (masked)
                    {
                        webhook.Url = shown;
                        paths.Add("webhook.url");
                    }
                }
            }

            var root = ScheduleTransferRules.ParsePayload(item.Payload);
            var payloadMasked = false;
            foreach (var (parent, key, text, path) in ScheduleTransferRules.PayloadStrings(root).ToList())
            {
                var shown = helper.MaskValue(key, text);
                if (string.Equals(shown, text, StringComparison.Ordinal)) continue;
                parent[key] = shown;
                paths.Add(path);
                payloadMasked = true;
            }

            if (payloadMasked) item.Payload = root!.ToJsonString();
            return paths;
        }

        [LoggerMessage(Level = LogLevel.Error, Message = "Schedule export job {JobId} for tenant {TenantId} failed ({ExceptionType}).")]
        private static partial void LogExportFailed(ILogger logger, string tenantId, string jobId, string exceptionType);
    }
}
