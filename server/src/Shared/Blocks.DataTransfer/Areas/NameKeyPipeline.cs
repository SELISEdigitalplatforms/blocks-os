using System.Globalization;
using System.Text.Json.Nodes;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Blocks.DataTransfer.Areas;

/// <summary>
/// Reviews a file's items for a name-key area: finds each item here by key, runs the area's rules and gives each row its
/// status (New, Changed, Same or Blocked), the hash of the item here and what an update would change. Used by the
/// preview (Api) and again by the import job, so both decide the same way.
/// </summary>
internal static class NameKeyReview
{
    public static async Task<(IReadOnlyList<TransferItemReview> Reviews, IReadOnlyList<PreviewRow> Rows)> RunAsync(
        TransferItems items, TransferArea area, IReadOnlyList<JsonObject> fileItems, IDataTransferHelper helper, CancellationToken ct)
    {
        var keys = fileItems.Select(items.KeyOf).ToList();
        var wanted = keys.Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k!).Distinct(items.KeyComparer).ToList();
        var here = wanted.Count == 0 ? [] : await items.FindAsync(wanted, ct).ConfigureAwait(false);
        var byKey = here.GroupBy(e => e.Key, items.KeyComparer).ToDictionary(g => g.Key, g => g.ToList(), items.KeyComparer);

        var seen = new HashSet<string>(items.KeyComparer);
        var reviews = new List<TransferItemReview>(fileItems.Count);
        for (var i = 0; i < fileItems.Count; i++)
        {
            var key = keys[i];
            var matches = key is not null && byKey.TryGetValue(key, out var found) ? found : [];
            var review = new TransferItemReview(i, fileItems[i], string.IsNullOrWhiteSpace(key) ? null : key, matches.Count == 1 ? matches[0] : null);
            if (review.Key is null) review.Block(DataTransferCodes.InvalidItem);
            else if (!seen.Add(review.Key)) review.Block(DataTransferCodes.DuplicateInFile);
            else if (matches.Count > 1) review.Block(DataTransferCodes.AmbiguousMatch);
            else if (review.Existing?.BuiltIn == true) review.Block(DataTransferCodes.BuiltIn);
            // An update-only area never creates: the preview and the job both block an item that is not here.
            else if (review.Existing is null && area.Kind == TransferAreaKind.UpdateOnly) review.Block(DataTransferCodes.NotFoundHere);
            if (!review.IsBlocked) AddSecretFields(review, area);
            reviews.Add(review);
        }

        await items.CheckAsync(reviews, ct).ConfigureAwait(false);
        return (reviews, [.. reviews.Select(r => Row(r, items, helper))]);
    }

    /// <summary>A secret is never in the file: the user may type it for the row.</summary>
    private static void AddSecretFields(TransferItemReview review, TransferArea area)
    {
        foreach (var path in area.SecretFields)
        {
            review.Fields.Add(new PreviewField { Field = path });
        }
    }

    private static PreviewRow Row(TransferItemReview review, TransferItems items, IDataTransferHelper helper)
    {
        var row = new PreviewRow
        {
            Key = review.Index.ToString(CultureInfo.InvariantCulture),
            Name = items.NameOf(review.Item),
            Warnings = review.Warnings,
            Fields = review.Fields,
        };
        if (review.IsBlocked)
        {
            row.Status = PreviewRow.StatusBlocked;
            row.ReasonCode = review.BlockedCode;
            row.ReasonValues = review.BlockedValues;
            row.Fields = [];
            return row;
        }

        if (review.Existing is not { } existing) return row;

        var ignore = items.HashIgnore;
        row.TargetId = existing.Id;
        row.CurrentHash = helper.ComputeHash(existing.Item, ignore);
        var same = string.Equals(row.CurrentHash, helper.ComputeHash(review.Item, ignore), StringComparison.Ordinal);
        row.Status = same ? PreviewRow.StatusSame : PreviewRow.StatusChanged;
        if (!same)
        {
            var fields = existing.Item.Select(p => p.Key).Union(review.Item.Select(p => p.Key), StringComparer.Ordinal)
                .Where(f => !ignore.Contains(f))
                .ToList();
            row.Changes = fields.Count == 0 ? [] : helper.CheckDiff(existing.Item, review.Item, fields);
            row.Current = existing.Item.DeepClone();
            row.Incoming = review.Item.DeepClone();
        }

        return row;
    }
}

/// <summary>The preview of a name-key area: <see cref="NameKeyReview"/> over the file's items.</summary>
public sealed class NameKeyImportPreviewer<TItems>(TItems items, TransferAreaRegistry areas, IDataTransferHelper helper) : ITransferImportPreviewer
    where TItems : TransferItems
{
    public string Area => items.Area;

    public async Task<ImportPreview> PreviewAsync(TransferImportInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        var area = areas.Find(items.Area) ?? throw new InvalidOperationException($"The transfer area '{items.Area}' is not registered.");
        var (_, rows) = await NameKeyReview.RunAsync(items, area, input.Envelope.Items, helper, ct).ConfigureAwait(false);
        return new ImportPreview { Rows = rows, Secrets = new SecretNameCheck(), Mode = ImportModes.CreateOrUpdate };
    }
}

/// <summary>
/// The import job of a name-key area: reviews the file again, checks each choice, then creates and updates the chosen
/// items in the area's order. A row that fails is a failed row; the others go on.
/// </summary>
public sealed partial class NameKeyImportHandler<TItems>(
    TItems items, TransferAreaRegistry areas, IDataTransferHelper helper, ILogger<NameKeyImportHandler<TItems>> logger) : ITransferImportHandler
    where TItems : TransferItems
{
    public string Area => items.Area;

    public async Task<ImportResult> ApplyAsync(TransferImportContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var area = areas.Find(items.Area) ?? throw new InvalidOperationException($"The transfer area '{items.Area}' is not registered.");
        var (reviews, rows) = await NameKeyReview.RunAsync(items, area, context.Items, helper, ct).ConfigureAwait(false);
        var checks = helper.ValidateChoices(new ImportApplyRequest<JsonObject> { Items = context.Items, Rows = context.Rows }, rows);

        var results = new ImportResultRow[reviews.Count];
        var order = reviews.OrderBy(r => items.OrderOf(r.Item)).ThenBy(r => r.Index);
        foreach (var review in order)
        {
            var check = checks[review.Index];
            var row = rows[review.Index];
            results[review.Index] = await ApplyRowAsync(area, review, row, check, ct).ConfigureAwait(false);
        }

        foreach (var review in reviews)
        {
            var result = results[review.Index];
            if (result.Outcome != ImportResultRow.OutcomeSkipped || review.IsBlocked || review.Key is null) continue;
            if (items.WrittenByOtherRow(review.Key) is not { } written) continue;
            result.Outcome = written.Created ? ImportResultRow.OutcomeCreated : ImportResultRow.OutcomeUpdated;
            result.NewId = written.Id;
            result.ReasonCode = null;
        }

        return ImportResult.From(context.Format, results);
    }

    private async Task<ImportResultRow> ApplyRowAsync(TransferArea area, TransferItemReview review, PreviewRow row, ImportRowChoiceCheck check, CancellationToken ct)
    {
        var result = new ImportResultRow { Key = row.Key, Name = row.Name };
        if (check.Action == ImportRowChoice.ActionSkip)
        {
            result.Outcome = ImportResultRow.OutcomeSkipped;
            result.ReasonCode = DataTransferCodes.SkippedByUser;
            return result;
        }

        if (check.ReasonCode is not null || check.Action == ImportRowChoice.ActionCopy)
        {
            return Failed(result, check.ReasonCode ?? DataTransferCodes.ChoiceNotAllowed);
        }

        var item = (JsonObject)review.Item.DeepClone();
        foreach (var (field, value) in check.Fields)
        {
            var typed = value;
            if (area.SecretFields.Contains(field) && value is JsonValue v && v.TryGetValue<string>(out var cipher))
            {
                typed = helper.UnprotectInput(cipher);
            }

            TransferJsonPath.Set(item, field, typed?.DeepClone());
        }

        var update = check.Action == ImportRowChoice.ActionUpdate;
        try
        {
            if (update)
            {
                await items.UpdateAsync(review.Existing!, item, ct).ConfigureAwait(false);
                result.Outcome = ImportResultRow.OutcomeUpdated;
                result.NewId = review.Existing!.Id;
            }
            else
            {
                result.NewId = await items.CreateAsync(item, ct).ConfigureAwait(false);
                result.Outcome = ImportResultRow.OutcomeCreated;
            }

            return result;
        }
        catch (DataTransferException ex)
        {
            result.Values = ex.Values?.ToDictionary(p => p.Key, p => p.Value is null ? null : JsonValue.Create(p.Value.ToString()) as JsonNode, StringComparer.Ordinal);
            return Failed(result, ex.Code);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogRowFailed(logger, items.Area, row.Key, ex.GetType().Name);
            return Failed(result, update ? DataTransferCodes.UpdateFailed : DataTransferCodes.CreateFailed);
        }
    }

    private static ImportResultRow Failed(ImportResultRow row, string code)
    {
        row.Outcome = ImportResultRow.OutcomeFailed;
        row.ReasonCode = code;
        return row;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Transfer import row failed: area {Area}, row {Key}, {ExceptionType}")]
    private static partial void LogRowFailed(ILogger logger, string area, string key, string exceptionType);
}

/// <summary>The export job of a name-key area: the chosen (or all) items in the area's file, secrets left out.</summary>
public sealed class NameKeyExportHandler<TItems>(TItems items, TransferAreaRegistry areas, IDataTransferHelper helper, TimeProvider time) : ITransferExportHandler
    where TItems : TransferItems
{
    public string Area => items.Area;

    public async Task<TransferExportOutcome> RunAsync(TransferExportContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var area = areas.Find(items.Area) ?? throw new InvalidOperationException($"The transfer area '{items.Area}' is not registered.");
        var ids = TransferExportRequest.ItemIdsOf(context.Parameters);
        var exported = await items.ExportAsync(ids, ct).ConfigureAwait(false);

        var masked = new List<MaskedValue>();
        for (var i = 0; i < exported.Count; i++)
        {
            foreach (var path in area.SecretFields)
            {
                if (TransferJsonPath.Remove(exported[i], path))
                {
                    masked.Add(new MaskedValue { ItemKey = i.ToString(CultureInfo.InvariantCulture), Field = path, Kind = MaskedValue.KindCleared });
                }
            }
        }

        var source = await helper.GetSourceAsync(ct).ConfigureAwait(false);
        var envelope = helper.Wrap(area.Format, area.FormatVersion, exported, [], masked, source, items.HashIgnore);
        var bytes = helper.Serialize(envelope, area.MaxImportFileBytes);
        await context.Output.WriteAsync(bytes, ct).ConfigureAwait(false);
        var name = $"{area.Area}_export_{time.GetUtcNow().UtcDateTime.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)}.json";
        return new TransferExportOutcome(name, "application/json", exported.Count);
    }
}

/// <summary>Dot paths in an item (<c>a.b.c</c>); objects on the way are created when setting.</summary>
public static class TransferJsonPath
{
    public static JsonNode? Get(JsonObject item, string path)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(path);
        JsonNode? node = item;
        foreach (var part in path.Split('.'))
        {
            node = node is JsonObject obj ? obj[part] : null;
            if (node is null) return null;
        }

        return node;
    }

    public static void Set(JsonObject item, string path, JsonNode? value)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(path);
        var parts = path.Split('.');
        var obj = item;
        foreach (var part in parts[..^1])
        {
            if (obj[part] is not JsonObject next)
            {
                next = [];
                obj[part] = next;
            }

            obj = next;
        }

        obj[parts[^1]] = value;
    }

    /// <summary>Removes the value at the path; true when there was one.</summary>
    public static bool Remove(JsonObject item, string path)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(path);
        var parts = path.Split('.');
        var parent = parts.Length == 1 ? item : Get(item, string.Join('.', parts[..^1])) as JsonObject;
        if (parent is null || !parent.ContainsKey(parts[^1])) return false;
        var had = parent[parts[^1]] is not null;
        parent.Remove(parts[^1]);
        return had;
    }
}

/// <summary>The body of every area's export endpoint: the chosen ids, or none for all.</summary>
public sealed class TransferExportRequest
{
    public IReadOnlyList<string>? ItemIds { get; set; }

    internal JsonObject ToParameters() => ItemIds is { Count: > 0 } ids
        ? new JsonObject { ["itemIds"] = new JsonArray([.. ids.Select(id => (JsonNode?)JsonValue.Create(id))]) }
        : [];

    internal static IReadOnlyCollection<string>? ItemIdsOf(JsonObject? parameters) =>
        parameters?["itemIds"] is JsonArray ids
            ? [.. ids.Select(n => n?.GetValue<string>()).Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id!).Distinct(StringComparer.Ordinal)]
            : null;
}

/// <summary>Starts an area's export job (Api). Each feature's endpoint keeps its own permission and calls this.</summary>
public interface ITransferExportService
{
    /// <summary><c>HANDLER_MISSING</c> (404) for an unknown area.</summary>
    Task<DataTransferJobStarted> StartAsync(string area, TransferExportRequest? request, CancellationToken ct);
}

public sealed class TransferExportService(TransferAreaRegistry areas, IDataTransferJobService jobs) : ITransferExportService
{
    public Task<DataTransferJobStarted> StartAsync(string area, TransferExportRequest? request, CancellationToken ct)
    {
        var definition = areas.Find(area) ?? throw Internal.Errors.HandlerMissing();
        request ??= new TransferExportRequest();
        var parameters = request.ToParameters();
        long? count = request.ItemIds is { Count: > 0 } ids ? ids.Distinct(StringComparer.Ordinal).Count() : null;
        return jobs.StartExportAsync(new StartExportJob(definition.Area, parameters, count), ct);
    }
}

public static class TransferItemsServiceCollectionExtensions
{
    /// <summary>
    /// Registers a name-key area: its definition, its item logic (scoped), the preview, the export start and, unless
    /// the area is export-only, the import job; the export job always. Call it in the Api and in the worker part that
    /// runs the area's jobs.
    /// </summary>
    public static IServiceCollection AddNameKeyTransfer<TArea, TItems>(this IServiceCollection services)
        where TArea : TransferArea, new()
        where TItems : TransferItems
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddTransferArea<TArea>();
        services.TryAddScoped<TItems>();
        services.TryAddScoped<ITransferExportService, TransferExportService>();
        services.AddTransferExportHandler<NameKeyExportHandler<TItems>>();
        if (new TArea().Kind != TransferAreaKind.ExportOnly)
        {
            services.AddTransferImportPreviewer<NameKeyImportPreviewer<TItems>>();
            services.AddTransferImportHandler<NameKeyImportHandler<TItems>>();
        }

        return services;
    }
}
