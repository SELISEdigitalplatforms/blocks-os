using System.Text.Json.Nodes;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;

namespace Blocks.DataTransfer.Areas;

/// <summary>What an area's import may do.</summary>
public enum TransferAreaKind
{
    /// <summary>Creates new items and updates matched ones.</summary>
    Full,
    /// <summary>Updates matched items only; an item with no match is blocked (<c>NOT_FOUND_HERE</c>).</summary>
    UpdateOnly,
    /// <summary>No import.</summary>
    ExportOnly,
}

/// <summary>How an item of the file finds the item it is here.</summary>
public enum TransferKeyKind
{
    /// <summary>A name or code: matches in any project or organization.</summary>
    Name,
    /// <summary>A stored id: matches only when the file comes from this tenant and organization (<see cref="IDataTransferHelper.IsSamePlace"/>).</summary>
    Id,
}

/// <summary>What the user picks per row.</summary>
public enum TransferRowChoice
{
    /// <summary>A tick: a new row is created, a changed row updated; unticked is skipped.</summary>
    TickOnly,
    /// <summary>Update, Add as a copy or Skip for a matched row; Add or Skip for a new one.</summary>
    UpdateCopySkip,
}

/// <summary>
/// One feature's import and export, described once (spec Phase 1): its file, its rules of matching and choosing, its
/// limit and where its files go. Registered with <see cref="TransferAreaServiceCollectionExtensions.AddTransferArea{TArea}"/>
/// in the Api and in the worker part that runs its jobs. The item logic lives in the area's previewer and handlers.
/// </summary>
public abstract class TransferArea
{
    /// <summary>The job, notification and route name, e.g. <c>workflow</c>.</summary>
    public abstract string Area { get; }

    /// <summary>The file's <c>format</c>, checked on import.</summary>
    public abstract string Format { get; }

    public abstract int FormatVersion { get; }

    public virtual TransferAreaKind Kind => TransferAreaKind.Full;

    public abstract TransferKeyKind KeyKind { get; }

    public virtual TransferRowChoice RowChoice => TransferRowChoice.TickOnly;

    /// <summary>The largest import (and export) file.</summary>
    public virtual long MaxImportFileBytes => DataTransferOptions.DefaultMaxImportFileBytes;

    /// <summary>The folder under Cloud &gt; Default for this area's export and import files; null keeps them in Cloud &gt; Default.</summary>
    public virtual string? StorageFolder => null;

    /// <summary>The queue of the worker part that runs this area's jobs.</summary>
    public virtual string JobQueue => DataTransferQueues.Jobs;

    /// <summary>
    /// Paths of secret values (D9): never exported; on import the user may type one per row, which is encrypted before
    /// the job is queued and removed from the job when it ends. An update keeps the value here when none is typed.
    /// </summary>
    public virtual IReadOnlyCollection<string> SecretFields => [];

    /// <summary>Reads a file without <c>format</c> (an older file of this area); null when the area has none.</summary>
    public virtual Func<JsonNode, IReadOnlyList<JsonObject>?>? ReadLegacy => null;

    /// <summary>Changes the read file's items before preview and apply (e.g. drops unknown properties). Does nothing by default.</summary>
    public virtual void Prepare(UnwrappedEnvelope envelope, IDataTransferHelper helper)
    {
    }

    public EnvelopeReadOptions ReadOptions => new()
    {
        ExpectedFormat = Format,
        CurrentVersion = FormatVersion,
        MaxFileBytes = MaxImportFileBytes,
        ReadLegacy = ReadLegacy,
    };
}

/// <summary>The registered areas by name.</summary>
public sealed class TransferAreaRegistry(IEnumerable<TransferArea> areas)
{
    private readonly Dictionary<string, TransferArea> _areas = areas
        .GroupBy(a => a.Area, StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);

    public TransferArea? Find(string? area) => area is not null && _areas.TryGetValue(area, out var found) ? found : null;
}

/// <summary>
/// Shows one area's file to the user: one row per item with its status, match, warnings and fields. Runs in the Api
/// (preview and apply) and may run in the worker; saves nothing.
/// </summary>
public interface ITransferImportPreviewer
{
    string Area { get; }

    Task<ImportPreview> PreviewAsync(TransferImportInput input, CancellationToken ct);
}

/// <summary>A read file: its items at the current version, and whether id keys may match (<see cref="IDataTransferHelper.IsSamePlace"/>).</summary>
public sealed record TransferImportInput(UnwrappedEnvelope Envelope, bool SamePlace);
