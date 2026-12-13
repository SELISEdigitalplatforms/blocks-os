using System.Buffers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Blocks.DataTransfer.Contracts;
using Microsoft.AspNetCore.Http;

namespace Blocks.DataTransfer.Internal;

/// <summary>
/// The envelope group: upload read, wrap, serialise, unwrap, the item count and the apply choices. Adapted from
/// ProxyTransferCodec, ProxyTransferService and SchemaExchangeCodec (copied, never called).
/// </summary>
internal sealed class EnvelopeCodec(DataTransferOptions limits, TimeProvider time)
{
    private const int _readChunkBytes = 81920;
    private const int _maxActualFormatLength = 100;
    private static readonly byte[] _utf8Bom = [0xEF, 0xBB, 0xBF];

    public async Task<byte[]> ReadUploadAsync(IFormFile? file, CancellationToken ct)
    {
        if (file is null || file.Length == 0) throw Errors.FileRequired();
        if (file.Length > limits.MaxImportFileBytes) throw Errors.FileTooLarge(limits.MaxImportFileBytes, file.Length);

        // The declared length is not trusted: never read more than one byte past the limit.
        var bound = limits.MaxImportFileBytes + 1;
        using var buffer = new MemoryStream();
        var chunk = ArrayPool<byte>.Shared.Rent(_readChunkBytes);
        try
        {
            var stream = file.OpenReadStream();
            await using var streamScope = stream.ConfigureAwait(false);
            while (buffer.Length < bound)
            {
                var want = (int)Math.Min(chunk.Length, bound - buffer.Length);
                var read = await stream.ReadAsync(chunk.AsMemory(0, want), ct).ConfigureAwait(false);
                if (read == 0) break;
                await buffer.WriteAsync(chunk.AsMemory(0, read), ct).ConfigureAwait(false);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }

        if (buffer.Length > limits.MaxImportFileBytes) throw Errors.FileTooLarge(limits.MaxImportFileBytes);
        if (buffer.Length == 0) throw Errors.FileRequired();
        return buffer.ToArray();
    }

    public DataTransferEnvelope<TItem> Wrap<TItem>(string format, int schemaVersion, IReadOnlyList<TItem> items,
        IReadOnlyList<string> secretNames, IReadOnlyList<MaskedValue> maskedValues, EnvelopeSource source, IEnumerable<string>? hashIgnore = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(format);
        ArgumentOutOfRangeException.ThrowIfLessThan(schemaVersion, 1);
        var count = items?.Count ?? 0;
        if (count == 0) throw Errors.ExportNoItems();
        if (count > limits.MaxImportItems) throw Errors.ExportTooManyItems(count, limits.MaxImportItems);
        var ignore = hashIgnore?.ToList();

        return new DataTransferEnvelope<TItem>
        {
            Format = format,
            SchemaVersion = schemaVersion,
            ExportedAt = time.GetUtcNow().UtcDateTime,
            Source = source,
            Items = items!.ToList(),
            ItemHashes = items!.Select(item => ItemHash.Compute(item, ignore)).ToList(),
            SecretNames = (secretNames ?? []).Distinct(StringComparer.Ordinal).ToList(),
            MaskedValues = (maskedValues ?? []).ToList(),
        };
    }

    public byte[] Serialize<TItem>(DataTransferEnvelope<TItem> envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(envelope, DataTransferJson.Indented);
        if (bytes.LongLength > limits.MaxImportFileBytes) throw Errors.ExportTooLarge(limits.MaxImportFileBytes);
        return bytes;
    }

    public UnwrappedEnvelope Unwrap(ReadOnlyMemory<byte> file, EnvelopeReadOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        // 1. Size, before anything is parsed.
        if (file.Length > limits.MaxImportFileBytes) throw Errors.FileTooLarge(limits.MaxImportFileBytes, file.Length);

        // 2. JSON.
        var root = Parse(file);

        // 3. A root without format: legacy, or not a file of ours.
        if (root is not JsonObject obj) throw Errors.InvalidFile();
        if (!obj.ContainsKey("format"))
        {
            var legacy = options.ReadLegacy?.Invoke(obj) ?? throw Errors.InvalidFile();
            var legacyItems = CheckItems(legacy.Cast<JsonNode?>().ToList());
            return new UnwrappedEnvelope
            {
                Format = options.ExpectedFormat,
                SchemaVersion = 0,
                IsLegacy = true,
                Items = legacyItems,
            };
        }

        // 4. Format.
        var format = Text(obj["format"]);
        if (!string.Equals(format, options.ExpectedFormat, StringComparison.Ordinal))
        {
            var actual = format ?? obj["format"]?.ToJsonString() ?? string.Empty;
            throw Errors.WrongFormat(options.ExpectedFormat,
                actual.Length > _maxActualFormatLength ? actual[.._maxActualFormatLength] : actual);
        }

        // 5. Version.
        if (obj["schemaVersion"] is not JsonValue versionNode
            || versionNode.GetValueKind() != JsonValueKind.Number
            || !versionNode.TryGetValue<long>(out var version)
            || version < 1)
        {
            throw Errors.InvalidFile();
        }

        if (version != options.CurrentVersion) throw Errors.UnsupportedVersion(version, options.CurrentVersion);

        // 6 and 7. Items and their count.
        if (obj["items"] is not JsonArray array) throw Errors.InvalidFile();
        var nodes = array.ToList();
        array.Clear(); // detach, so a feature may put the items in another tree
        var items = CheckItems(nodes);

        return new UnwrappedEnvelope
        {
            Format = options.ExpectedFormat,
            SchemaVersion = (int)version,
            IsLegacy = false,
            ExportedAt = Date(obj["exportedAt"]),
            Source = Source(obj["source"]),
            Items = items,
            ItemHashes = ItemHashes(obj["itemHashes"], items.Count),
            SecretNames = SecretNames(obj["secretNames"]),
            MaskedValues = MaskedValues(obj["maskedValues"]),
        };
    }

    public void EnsureItemCount(int count)
    {
        if (count <= 0) throw Errors.NoItems();
        if (count > limits.MaxImportItems) throw Errors.TooManyItems(count, limits.MaxImportItems);
    }

    public static IReadOnlyList<ImportRowChoiceCheck> ValidateChoices<TItem>(ImportApplyRequest<TItem> request, IReadOnlyList<PreviewRow> recomputed)
    {
        ArgumentNullException.ThrowIfNull(request);
        var itemCount = request.Items?.Count ?? 0;

        var choices = new Dictionary<int, ImportRowChoice>();
        foreach (var choice in request.Rows ?? [])
        {
            var key = choice?.Key ?? string.Empty;
            if (choice is null
                || !TryIndex(key, itemCount, out var index)
                || !_knownActions.Contains(choice.Action ?? string.Empty)
                || !choices.TryAdd(index, choice))
            {
                throw Errors.InvalidChoices(key);
            }
        }

        var rows = new Dictionary<string, PreviewRow>(StringComparer.Ordinal);
        foreach (var row in recomputed ?? [])
        {
            if (row is not null) rows.TryAdd(row.Key, row);
        }

        var checks = new List<ImportRowChoiceCheck>(itemCount);
        for (var i = 0; i < itemCount; i++)
        {
            var key = Key(i);
            choices.TryGetValue(i, out var choice);
            var fields = new Dictionary<string, JsonNode?>(choice?.Fields ?? new Dictionary<string, JsonNode?>(), StringComparer.Ordinal);
            var check = new ImportRowChoiceCheck
            {
                Key = key,
                Action = choice?.Action ?? ImportRowChoice.ActionSkip,
                CurrentHash = choice?.CurrentHash,
                Fields = fields,
            };

            if (check.Action != ImportRowChoice.ActionSkip)
            {
                rows.TryGetValue(key, out var row);
                var allowed = row?.Fields?.Select(f => f.Field).ToHashSet(StringComparer.Ordinal) ?? [];
                if (row is null || !ActionFits(check.Action, row.Status) || fields.Keys.Any(f => !allowed.Contains(f)))
                {
                    check.ReasonCode = DataTransferCodes.ChoiceNotAllowed;
                }
                else if (check.Action == ImportRowChoice.ActionUpdate
                    && !string.Equals(check.CurrentHash, row.CurrentHash, StringComparison.Ordinal))
                {
                    check.ReasonCode = DataTransferCodes.TargetChanged;
                }
            }

            checks.Add(check);
        }

        return checks;
    }

    private static readonly HashSet<string> _knownActions = new(StringComparer.Ordinal)
    {
        ImportRowChoice.ActionCreate, ImportRowChoice.ActionSkip, ImportRowChoice.ActionUpdate, ImportRowChoice.ActionCopy,
    };

    /// <summary>
    /// <c>create</c> only for a new row; <c>update</c> and <c>copy</c> only for a row that matches a target item
    /// (an area in create-only mode never returns such rows); never anything but skip for a blocked row.
    /// </summary>
    private static bool ActionFits(string action, string status) => action switch
    {
        ImportRowChoice.ActionCreate => status == PreviewRow.StatusNew,
        ImportRowChoice.ActionUpdate or ImportRowChoice.ActionCopy => status is PreviewRow.StatusChanged or PreviewRow.StatusSame,
        _ => false,
    };

    private static string Key(int index) => index.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A row key is exactly an item's index as written by <see cref="Key"/>: "0", "1", never "01" or "+1".</summary>
    private static bool TryIndex(string key, int count, out int index)
    {
        index = -1;
        return int.TryParse(key, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out index)
            && index < count
            && string.Equals(Key(index), key, StringComparison.Ordinal);
    }

    private static JsonNode? Parse(ReadOnlyMemory<byte> file)
    {
        var span = file.Span;
        if (span.StartsWith(_utf8Bom)) span = span[_utf8Bom.Length..];
        try
        {
            return JsonNode.Parse(span);
        }
        catch (JsonException)
        {
            throw Errors.InvalidFile();
        }
    }

    private List<JsonObject> CheckItems(List<JsonNode?> nodes)
    {
        var items = new List<JsonObject>(nodes.Count);
        for (var i = 0; i < nodes.Count; i++)
        {
            if (nodes[i] is not JsonObject item) throw Errors.InvalidFile(i);
            items.Add(item);
        }

        EnsureItemCount(items.Count);
        return items;
    }

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    private static DateTime? Date(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String && value.TryGetValue<DateTime>(out var date)
            ? DataTransferJson.ToUtc(date)
            : null;

    private static EnvelopeSource? Source(JsonNode? node) =>
        node is JsonObject obj
            ? new EnvelopeSource { Environment = Text(obj["environment"]) ?? string.Empty, ProjectName = Text(obj["projectName"]) ?? string.Empty }
            : null;

    private static List<string> SecretNames(JsonNode? node) =>
        node is JsonArray array
            ? array.Select(Text).Where(n => !string.IsNullOrEmpty(n)).Select(n => n!).Distinct(StringComparer.Ordinal).ToList()
            : [];

    /// <summary>The hashes when there is exactly one 64-character lowercase hex hash per item; otherwise none.</summary>
    private static List<string> ItemHashes(JsonNode? node, int itemCount)
    {
        if (node is not JsonArray array || array.Count != itemCount) return [];
        var hashes = array.Select(Text).ToList();
        return hashes.All(h => h is { Length: 64 } && h.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f'))
            ? hashes.Select(h => h!).ToList()
            : [];
    }

    private static List<MaskedValue> MaskedValues(JsonNode? node)
    {
        if (node is not JsonArray array) return [];
        var values = new List<MaskedValue>();
        foreach (var entry in array.OfType<JsonObject>())
        {
            var itemKey = Text(entry["itemKey"]);
            var field = Text(entry["field"]);
            var kind = Text(entry["kind"]);
            if (itemKey is null || field is null || (kind != MaskedValue.KindMasked && kind != MaskedValue.KindCleared)) continue;
            values.Add(new MaskedValue { ItemKey = itemKey, Field = field, Kind = kind });
        }

        return values;
    }
}
