using System.Text.Json;
using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.Genesis.Entities.Logic;
using Scheduler.DomainService.Repositories;

namespace Scheduler.DomainService.Transfer
{
    /// <summary>
    /// Finds the schedules a file updates (spec #285 revision 6.9). An item matches only when its <c>sourceId</c> is the id of
    /// an Application schedule the caller can see in this project, that is, when a project imports its own export (edited or
    /// not); any other item is created as a new schedule. A matched row is <c>same</c> when the hash of the schedule here equals
    /// the hash of the file item, else <c>changed</c> with its field changes.
    /// </summary>
    public sealed class ScheduleImportMatcher
    {
        /// <summary>The scheduler area updates existing schedules (D35, D36).</summary>
        public const string Mode = ImportModes.CreateOrUpdate;

        /// <summary>The hash leaves out the id, so it depends on the schedule's content only.</summary>
        internal static readonly string[] HashIgnore = ["sourceId"];

        private static readonly string[] _fields =
            ["name", "description", "organizationId", "tags", "language", "cronExpression", "timeZone", "startDate", "endDate", "payload", "webhook.url", "webhook.method"];

        private readonly IScheduleRepository _schedules;
        private readonly IDataTransferHelper _helper;

        public ScheduleImportMatcher(IScheduleRepository schedules, IDataTransferHelper helper)
        {
            _schedules = schedules;
            _helper = helper;
        }

        /// <summary>Sets the match fields of every row whose item matches a visible schedule; answers the matched schedules by row index.</summary>
        public async Task<IReadOnlyDictionary<int, Schedule>> MatchAsync(IReadOnlyList<JsonObject?> items, IReadOnlyList<PreviewRow> rows)
        {
            ArgumentNullException.ThrowIfNull(items);
            ArgumentNullException.ThrowIfNull(rows);
            var matched = new Dictionary<int, Schedule>();
            var candidates = new Dictionary<int, string>();
            for (var i = 0; i < items.Count && i < rows.Count; i++)
            {
                if (rows[i].Status == PreviewRow.StatusBlocked || items[i] is null) continue;
                if (ScheduleTransferRules.Text(items[i]!["sourceId"]) is { Length: > 0 } sourceId) candidates[i] = sourceId;
            }

            if (candidates.Count == 0) return matched;
            var ids = candidates.Values.Distinct(StringComparer.Ordinal).ToList();
            var read = await _schedules.GetApplicationForExportAsync(ids, ids.Count).ConfigureAwait(false);
            var views = new Dictionary<string, Schedule>(StringComparer.Ordinal);
            var stored = new Dictionary<string, Schedule>(StringComparer.Ordinal);
            for (var i = 0; i < read.View.Count && i < read.Stored.Count; i++)
            {
                views.TryAdd(read.Stored[i].ItemId, read.View[i]);
                stored.TryAdd(read.Stored[i].ItemId, read.Stored[i]);
            }

            foreach (var (index, id) in candidates)
            {
                if (!views.TryGetValue(id, out var view)) continue;
                var current = Current(view);
                var incoming = Incoming(items[index]!);
                var row = rows[index];
                row.TargetId = id;
                row.CurrentHash = _helper.ComputeHash(current, HashIgnore);
                row.Status = row.CurrentHash == _helper.ComputeHash(incoming, HashIgnore) ? PreviewRow.StatusSame : PreviewRow.StatusChanged;
                row.Changes = Changes(current, incoming);
                row.Current = current;
                row.Incoming = incoming;
                matched[index] = stored[id];
            }

            return matched;
        }

        /// <summary>The schedule as the export writes it (credentials masked).</summary>
        public JsonObject Current(Schedule view)
        {
            var item = ScheduleTransferItem.From(view);
            ScheduleExportHandler.Mask(item, _helper);
            return item.ToJson();
        }

        /// <summary>The file item in the export's shape, as an update would save it (the signing secret is never in it).</summary>
        public JsonObject Incoming(JsonObject item)
        {
            ArgumentNullException.ThrowIfNull(item);
            ScheduleTransferItem? parsed;
            try
            {
                parsed = item.Deserialize<ScheduleTransferItem>(DataTransferJson.Options);
            }
            catch (JsonException)
            {
                parsed = null;
            }

            parsed ??= new ScheduleTransferItem();
            ScheduleExportHandler.Mask(parsed, _helper);
            return parsed.ToJson();
        }

        /// <summary>What an update changes: each field, and each webhook header by name.</summary>
        public IReadOnlyList<FieldChange> Changes(JsonObject current, JsonObject incoming)
        {
            ArgumentNullException.ThrowIfNull(current);
            ArgumentNullException.ThrowIfNull(incoming);
            var headers = new[] { current, incoming }
                .SelectMany(i => ((i["webhook"] as JsonObject)?["headers"] as JsonObject ?? []).Select(h => h.Key))
                .Distinct(StringComparer.Ordinal)
                .Where(h => h.IndexOfAny(['.', '[', ']']) < 0)
                .Select(h => $"webhook.headers.{h}");
            return _helper.CheckDiff(current, incoming, _fields.Concat(headers));
        }
    }
}
