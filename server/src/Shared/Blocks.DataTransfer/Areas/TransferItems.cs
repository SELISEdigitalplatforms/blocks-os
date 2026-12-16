using System.Text.Json.Nodes;
using Blocks.DataTransfer.Contracts;

namespace Blocks.DataTransfer.Areas;

/// <summary>An item that is here, as the export writes it, with its stored id and its key.</summary>
public sealed record TransferExisting(string Id, string Key, JsonObject Item, bool BuiltIn = false);

/// <summary>An item a job created or changed while writing another row, e.g. a role a permission needed.</summary>
public sealed record TransferWrittenByOtherRow(string Id, bool Created);

/// <summary>One file item under review. The area's rules may block it or add warnings and fields.</summary>
public sealed class TransferItemReview
{
    public TransferItemReview(int index, JsonObject item, string? key, TransferExisting? existing)
    {
        Index = index;
        Item = item;
        Key = key;
        Existing = existing;
    }

    /// <summary>The item's place in the file.</summary>
    public int Index { get; }

    public JsonObject Item { get; }

    /// <summary>The item's key; null when it has none (blocked <c>INVALID_ITEM</c>).</summary>
    public string? Key { get; }

    /// <summary>The one item here with the same key; null when there is none or more than one.</summary>
    public TransferExisting? Existing { get; }

    public string? BlockedCode { get; private set; }

    public IReadOnlyDictionary<string, JsonNode?>? BlockedValues { get; private set; }

    public System.Collections.ObjectModel.Collection<PreviewWarning> Warnings { get; } = [];

    /// <summary>Fields the user may set (a pick or a typed value); only these may come back in a choice.</summary>
    public System.Collections.ObjectModel.Collection<PreviewField> Fields { get; } = [];

    public bool IsBlocked => BlockedCode is not null;

    /// <summary>Blocks the item; the first reason stays.</summary>
    public void Block(string code, IReadOnlyDictionary<string, JsonNode?>? values = null)
    {
        if (BlockedCode is not null) return;
        BlockedCode = code;
        BlockedValues = values;
    }
}

/// <summary>
/// The item logic of an area whose items are found by a name or code (spec Phase 1: exporter, matcher, rules and
/// writer in one class). Scoped. The shared pipeline does the rest: envelope, hashes, New / Changed / Same / Blocked,
/// choices, jobs, Storage and notifications. Register it with
/// <see cref="TransferItemsServiceCollectionExtensions.AddNameKeyTransfer{TArea, TItems}"/>.
/// </summary>
public abstract class TransferItems
{
    /// <summary>The area name, as <see cref="TransferArea.Area"/>.</summary>
    public abstract string Area { get; }

    /// <summary>Top-level fields that never count as a change.</summary>
    public virtual IReadOnlyCollection<string> HashIgnore => [];

    /// <summary>How keys compare; names ignore case by default.</summary>
    public virtual StringComparer KeyComparer => StringComparer.OrdinalIgnoreCase;

    /// <summary>
    /// The items to export as the file carries them: the ones with these ids in that order, or all when null. Leaves out
    /// built-in items and writes references to other things by name. An id not found here throws.
    /// </summary>
    public abstract Task<IReadOnlyList<JsonObject>> ExportAsync(IReadOnlyCollection<string>? ids, CancellationToken ct);

    /// <summary>The key of a file item (with its kind in an area of several kinds); null when it has none.</summary>
    public abstract string? KeyOf(JsonObject item);

    /// <summary>The name shown for a file item.</summary>
    public virtual string? NameOf(JsonObject item) => KeyOf(item);

    /// <summary>The items here with any of these keys, as the export writes them. Two with one key make the row ambiguous.</summary>
    public abstract Task<IReadOnlyList<TransferExisting>> FindAsync(IReadOnlyCollection<string> keys, CancellationToken ct);

    /// <summary>The area's rules over every item of the file: block, warn or add fields. Does nothing by default.</summary>
    public virtual Task CheckAsync(IReadOnlyList<TransferItemReview> items, CancellationToken ct) => Task.CompletedTask;

    /// <summary>The order items are written in, lower first (e.g. modules before languages); file order within one.</summary>
    public virtual int OrderOf(JsonObject item) => 0;

    /// <summary>Creates one item through the feature's own service; answers its id. Throw <see cref="DataTransferException"/> for a row reason.</summary>
    public abstract Task<string> CreateAsync(JsonObject item, CancellationToken ct);

    /// <summary>Replaces one item through the feature's own service. A secret field not in <paramref name="item"/> keeps its value.</summary>
    public abstract Task UpdateAsync(TransferExisting existing, JsonObject item, CancellationToken ct);

    /// <summary>
    /// The item of a row the user did not tick that this job still created or changed while writing another row, or
    /// null. The job then reports that row as created or updated instead of skipped.
    /// </summary>
    public virtual TransferWrittenByOtherRow? WrittenByOtherRow(string key) => null;

    /// <summary>The export error for chosen ids that are not here (400 <c>ITEM_NOT_FOUND</c>).</summary>
    protected static DataTransferException NotFound(IEnumerable<string> ids) => new(
        DataTransferCodes.ItemNotFound,
        Microsoft.AspNetCore.Http.StatusCodes.Status400BadRequest,
        new Dictionary<string, object?>(StringComparer.Ordinal) { ["ids"] = ids.ToList() });

    /// <summary>A row reason for a value the feature refuses (<c>VALIDATION_FAILED</c> with the field).</summary>
    protected static DataTransferException Invalid(string field) => new(
        DataTransferCodes.ValidationFailed,
        Microsoft.AspNetCore.Http.StatusCodes.Status400BadRequest,
        new Dictionary<string, object?>(StringComparer.Ordinal) { ["field"] = field });

    /// <summary>A row reason for a named thing the item points to that is not here (<c>REFERENCE_MISSING</c>).</summary>
    protected static DataTransferException Missing(string kind, string name) => new(
        DataTransferCodes.ReferenceMissing,
        Microsoft.AspNetCore.Http.StatusCodes.Status400BadRequest,
        new Dictionary<string, object?>(StringComparer.Ordinal) { ["kind"] = kind, ["name"] = name });
}
