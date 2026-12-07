using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Blocks.DataTransfer.Contracts;
using Scheduler.DomainService.Utils;

namespace Scheduler.DomainService.Transfer
{
    /// <summary>
    /// The row checks of the schedule import (spec #285 6.5), pure: no read and no write, so the preview, the apply request
    /// and the apply job compute the same rows from the same items.
    /// </summary>
    public static class ScheduleTransferRules
    {
        public const string Format = "blocks.logic.schedule-export";
        public const int CurrentVersion = 1;
        public const string DefaultOrganization = "default";

        /// <summary>The Keep + Check fields a user may change on a <c>new</c> row.</summary>
        public static IReadOnlyList<string> EditableFields { get; } =
            ["organizationId", "payload", "webhook.url", "webhook.headers", "cronExpression", "timeZone", "startDate", "endDate"];

        private static readonly string[] _textFields = ["name", "description", "organizationId", "language", "cronExpression", "timeZone", "payload"];

        /// <summary>One row per item, in item order: key, name, status and reason, and the Keep + Check fields of a new row.</summary>
        public static IReadOnlyList<PreviewRow> Rows(IReadOnlyList<JsonObject?> items)
        {
            ArgumentNullException.ThrowIfNull(items);
            var rows = new List<PreviewRow>(items.Count);
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                var reason = Check(item);
                rows.Add(new PreviewRow
                {
                    Key = i.ToString(CultureInfo.InvariantCulture),
                    Name = Text(item?["name"]),
                    Status = reason is null ? PreviewRow.StatusNew : PreviewRow.StatusBlocked,
                    ReasonCode = reason,
                    Fields = reason is null
                        ? EditableFields.Select(f => new PreviewField { Field = f, FileValue = Get(item!, f)?.DeepClone() }).ToList()
                        : [],
                });
            }

            return rows;
        }

        /// <summary>The first failed check, in the order of spec 6.5, or null when the item can be created.</summary>
        public static string? Check(JsonNode? node)
        {
            if (node is not JsonObject item || !HasValidTypes(item)) return ScheduleTransferCodes.ItemInvalid;
            if (string.IsNullOrWhiteSpace(Text(item["name"]))) return ScheduleTransferCodes.NameRequired;
            if (!Helper.IsValidApplicationCronExpression(Text(item["cronExpression"]) ?? string.Empty)) return ScheduleTransferCodes.CronInvalid;
            if (!ScheduleTimeZones.TryNormalize(Text(item["timeZone"]), out _)) return ScheduleTransferCodes.TimeZoneInvalid;
            if (!IsHttpUrl(Text((item["webhook"] as JsonObject)?["url"]))) return ScheduleTransferCodes.UrlInvalid;
            if (Date(item["startDate"]) is { } start && Date(item["endDate"]) is { } end && end < start) return ScheduleTransferCodes.DateRangeInvalid;
            return null;
        }

        private static bool HasValidTypes(JsonObject item)
        {
            if (_textFields.Any(f => !IsTextOrNull(item[f]))) return false;
            if (item["tags"] is not null && (item["tags"] is not JsonArray tags || tags.Any(t => Text(t) is null))) return false;
            if (!IsDateOrNull(item["startDate"]) || !IsDateOrNull(item["endDate"])) return false;
            if (item["webhook"] is not JsonObject webhook) return false;
            if (Text(webhook["url"]) is null || !IsTextOrNull(webhook["method"])) return false;
            return webhook["headers"] is null || (webhook["headers"] is JsonObject headers && headers.All(h => Text(h.Value) is not null));
        }

        private static bool IsTextOrNull(JsonNode? node) => node is null || Text(node) is not null;

        private static bool IsDateOrNull(JsonNode? node) => node is null || Date(node) is not null;

        private static bool IsHttpUrl(string? url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

        /// <summary>A JSON string's text, else null.</summary>
        public static string? Text(JsonNode? node) =>
            node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

        /// <summary>A JSON string read as a UTC date, else null.</summary>
        public static DateTime? Date(JsonNode? node) =>
            DateTime.TryParse(Text(node), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var date)
                ? date
                : null;

        /// <summary>The header map as text pairs; empty when missing or not a map of strings.</summary>
        public static Dictionary<string, string> Headers(JsonObject item)
        {
            var headers = new Dictionary<string, string>(StringComparer.Ordinal);
            if ((item?["webhook"] as JsonObject)?["headers"] is JsonObject map)
            {
                foreach (var (key, value) in map)
                {
                    if (Text(value) is { } text) headers[key] = text;
                }
            }

            return headers;
        }

        /// <summary>The value at a field path (<c>name</c> or <c>webhook.url</c>), or null.</summary>
        public static JsonNode? Get(JsonObject item, string field)
        {
            ArgumentNullException.ThrowIfNull(field);
            var dot = field.IndexOf('.', StringComparison.Ordinal);
            return dot < 0 ? item?[field] : (item?[field[..dot]] as JsonObject)?[field[(dot + 1)..]];
        }

        /// <summary>Sets the value at a field path; a <c>webhook.</c> field of an item without a webhook object is not set.</summary>
        public static void SetField(JsonObject item, string field, JsonNode? value)
        {
            ArgumentNullException.ThrowIfNull(item);
            ArgumentNullException.ThrowIfNull(field);
            var dot = field.IndexOf('.', StringComparison.Ordinal);
            if (dot < 0)
            {
                item[field] = value?.DeepClone();
            }
            else if (item[field[..dot]] is JsonObject parent)
            {
                parent[field[(dot + 1)..]] = value?.DeepClone();
            }
        }

        /// <summary>The <c>{{$VAR.name}}</c> names in the header values and the payload, distinct, in first-seen order.</summary>
        public static IReadOnlyList<string> SecretNames(JsonObject item)
        {
            var names = ScheduleVarRefs.HeaderNames(Headers(item)).ToList();
            var payload = Text(item?["payload"]);
            var root = ParsePayload(payload);
            names.AddRange(root is null ? ScheduleVarRefs.NamesIn(payload) : ScheduleVarRefs.PayloadNames(root));
            return names.Distinct(StringComparer.Ordinal).ToList();
        }

        /// <summary>The payload as a JSON object or array, or null when it is not one (a non-JSON payload is text).</summary>
        public static JsonNode? ParsePayload(string? payload)
        {
            if (string.IsNullOrWhiteSpace(payload)) return null;
            try
            {
                return JsonNode.Parse(payload) is { } root and (JsonObject or JsonArray) ? root : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>Every string value under a key in the payload, with its path (<c>payload.a.b</c>, <c>payload.a[0].b</c>).</summary>
        public static IEnumerable<(JsonObject Parent, string Key, string Text, string Path)> PayloadStrings(JsonNode? node, string path = "payload")
        {
            switch (node)
            {
                case JsonObject obj:
                    foreach (var (key, value) in obj.ToList())
                    {
                        var childPath = $"{path}.{key}";
                        if (Text(value) is { } text)
                        {
                            yield return (obj, key, text, childPath);
                        }
                        else
                        {
                            foreach (var inner in PayloadStrings(value, childPath)) yield return inner;
                        }
                    }

                    break;
                case JsonArray array:
                    for (var i = 0; i < array.Count; i++)
                    {
                        foreach (var inner in PayloadStrings(array[i], $"{path}[{i}]")) yield return inner;
                    }

                    break;
            }
        }
    }
}
