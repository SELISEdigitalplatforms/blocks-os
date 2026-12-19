using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Internal;
using Blocks.DataTransfer.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Blocks.DataTransfer.Areas;

/// <summary><c>POST …/ImportUploadUrl</c>: the file the browser is about to upload.</summary>
public sealed class TransferUploadRequest
{
    public string FileName { get; set; } = string.Empty;

    public long Size { get; set; }
}

/// <summary><c>POST …/ImportPreview</c>: the uploaded file, and its version when Storage asked for the upload to be completed.</summary>
public sealed class TransferPreviewRequest
{
    public string FileId { get; set; } = string.Empty;

    public string? FileVersionId { get; set; }
}

/// <summary><c>POST …/ImportApply</c>: the reviewed file (<see cref="ContentHash"/> from the preview) and one choice per row.</summary>
public sealed class TransferApplyRequest
{
    public string FileId { get; set; } = string.Empty;

    public string ContentHash { get; set; } = string.Empty;

    public IReadOnlyList<ImportRowChoice> Rows { get; set; } = [];
}

/// <summary>The read file and its rows. Nothing is saved: apply sends the file id and <see cref="ContentHash"/> back.</summary>
public sealed class TransferImportPreview
{
    public string FileId { get; set; } = string.Empty;

    public string ContentHash { get; set; } = string.Empty;

    public string Format { get; set; } = string.Empty;

    public int SchemaVersion { get; set; }

    public bool IsLegacy { get; set; }

    public DateTime? ExportedAt { get; set; }

    public EnvelopeSource? Source { get; set; }

    /// <summary>The file's items at the current version, read-only for the review.</summary>
    public IReadOnlyList<JsonObject> Items { get; set; } = [];

    public IReadOnlyList<MaskedValue> MaskedValues { get; set; } = [];

    public IReadOnlyList<string> SecretNames { get; set; } = [];

    public IReadOnlyList<PreviewRow> Rows { get; set; } = [];

    public SecretNameCheck Secrets { get; set; } = new();

    public string Mode { get; set; } = ImportModes.CreateOrUpdate;

    /// <summary><c>tickOnly</c> or <c>updateCopySkip</c> (<see cref="TransferRowChoice"/>).</summary>
    public string RowChoice { get; set; } = string.Empty;
}

/// <summary>The SHA-256 of a file's bytes, lowercase hex: the fingerprint that ties apply and the job to the preview.</summary>
public static class TransferContentHash
{
    public static string Of(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}

/// <summary>
/// The import requests of every area (Api): issue a Private upload in the area's folder, preview the stored file, and
/// queue the apply job. Each feature's endpoint keeps its own permission and calls this with its area. Saves nothing
/// but the job.
/// </summary>
public interface ITransferImportService
{
    /// <summary><c>FILE_REQUIRED</c> without a name or size, <c>FILE_TOO_LARGE</c> (413) above the area's limit.</summary>
    Task<TransferUpload> CreateUploadAsync(string area, TransferUploadRequest? request, CancellationToken ct);

    /// <summary><c>FILE_NOT_FOUND</c> (404), <c>FILE_TOO_LARGE</c> (413), or a file error (400).</summary>
    Task<TransferImportPreview> PreviewAsync(string area, TransferPreviewRequest? request, CancellationToken ct);

    /// <summary>
    /// <c>FILE_CHANGED</c> (409) when the stored file is not the one reviewed, <c>CHANGED_AFTER_PREVIEW</c> (409, with the
    /// row <c>keys</c>) when an item a chosen update matched changed since, <c>INVALID_CHOICES</c> (400) for an unknown or
    /// repeated key or a choice the area does not offer. The job checks every row again.
    /// </summary>
    Task<DataTransferJobStarted> StartApplyAsync(string area, TransferApplyRequest? request, CancellationToken ct);
}

public sealed class TransferImportService(
    TransferAreaRegistry areas,
    IEnumerable<ITransferImportPreviewer> previewers,
    ITransferFileStore files,
    IDataTransferHelper helper,
    IDataTransferJobService jobs) : ITransferImportService
{
    public Task<TransferUpload> CreateUploadAsync(string area, TransferUploadRequest? request, CancellationToken ct)
    {
        var (definition, _) = Importable(area);
        var name = Path.GetFileName(request?.FileName ?? string.Empty);
        if (string.IsNullOrWhiteSpace(name) || request!.Size <= 0) throw Errors.FileRequired();
        if (request.Size > definition.MaxImportFileBytes) throw Errors.FileTooLarge(definition.MaxImportFileBytes, request.Size);
        return files.CreateUploadAsync(name, definition.StorageFolder, ct);
    }

    public async Task<TransferImportPreview> PreviewAsync(string area, TransferPreviewRequest? request, CancellationToken ct)
    {
        var (definition, previewer) = Importable(area);
        if (string.IsNullOrWhiteSpace(request?.FileId)) throw Errors.FileRequired();
        var bytes = await files.ReadAsync(request.FileId, request.FileVersionId, definition.MaxImportFileBytes, ct).ConfigureAwait(false);
        var (envelope, preview) = await ReviewAsync(definition, previewer, bytes, ct).ConfigureAwait(false);
        return new TransferImportPreview
        {
            FileId = request.FileId,
            ContentHash = TransferContentHash.Of(bytes),
            Format = envelope.Format,
            SchemaVersion = envelope.SchemaVersion,
            IsLegacy = envelope.IsLegacy,
            ExportedAt = envelope.ExportedAt,
            Source = envelope.Source,
            Items = envelope.Items,
            MaskedValues = envelope.MaskedValues,
            SecretNames = envelope.SecretNames,
            Rows = preview.Rows,
            Secrets = preview.Secrets,
            Mode = preview.Mode,
            RowChoice = definition.RowChoice == TransferRowChoice.TickOnly ? "tickOnly" : "updateCopySkip",
        };
    }

    public async Task<DataTransferJobStarted> StartApplyAsync(string area, TransferApplyRequest? request, CancellationToken ct)
    {
        var (definition, previewer) = Importable(area);
        if (string.IsNullOrWhiteSpace(request?.FileId)) throw Errors.FileRequired();
        var choices = request.Rows ?? [];
        if (definition.RowChoice == TransferRowChoice.TickOnly && choices.FirstOrDefault(c => c?.Action == ImportRowChoice.ActionCopy) is { } copy)
        {
            throw Errors.InvalidChoices(copy.Key);
        }

        var bytes = await files.ReadAsync(request.FileId, null, definition.MaxImportFileBytes, ct).ConfigureAwait(false);
        if (!string.Equals(TransferContentHash.Of(bytes), request.ContentHash, StringComparison.Ordinal)) throw Errors.FileChanged();

        var (envelope, preview) = await ReviewAsync(definition, previewer, bytes, ct).ConfigureAwait(false);
        // Unknown or repeated keys are a request error; a refused choice fails its row in the job.
        helper.ValidateChoices(new ImportApplyRequest<JsonObject> { Items = envelope.Items, Rows = choices }, preview.Rows);

        var rows = preview.Rows.ToDictionary(r => r.Key, StringComparer.Ordinal);
        var changed = choices
            .Where(c => c.Action == ImportRowChoice.ActionUpdate
                && rows.TryGetValue(c.Key, out var row)
                && !string.Equals(row.CurrentHash, c.CurrentHash, StringComparison.Ordinal))
            .Select(c => c.Key)
            .ToList();
        if (changed.Count > 0) throw Errors.ChangedAfterPreview(changed);

        return await jobs.StartImportAsync(
            new StartImportJob(definition.Area, definition.Format, request.FileId, request.ContentHash, Protected(definition, choices)), ct).ConfigureAwait(false);
    }

    /// <summary>The choices with every typed-in secret encrypted (D9), so the job row never holds one in clear.</summary>
    private List<ImportRowChoice> Protected(TransferArea area, IReadOnlyList<ImportRowChoice> choices)
    {
        if (area.SecretFields.Count == 0) return [.. choices];
        return [.. choices.Select(choice => choice.Fields is not { Count: > 0 } fields ? choice : new ImportRowChoice
        {
            Key = choice.Key,
            Action = choice.Action,
            CurrentHash = choice.CurrentHash,
            Fields = fields.ToDictionary(
                f => f.Key,
                f => area.SecretFields.Contains(f.Key) && f.Value is JsonValue v && v.TryGetValue<string>(out var typed) && typed.Length > 0
                    ? JsonValue.Create(helper.ProtectInput(typed))
                    : f.Value,
                StringComparer.Ordinal),
        })];
    }

    private (TransferArea Area, ITransferImportPreviewer Previewer) Importable(string area)
    {
        var definition = areas.Find(area);
        var previewer = previewers.FirstOrDefault(p => p.Area == area);
        if (definition is null || definition.Kind == TransferAreaKind.ExportOnly || previewer is null) throw Errors.HandlerMissing();
        return (definition, previewer);
    }

    private async Task<(UnwrappedEnvelope Envelope, ImportPreview Preview)> ReviewAsync(
        TransferArea area, ITransferImportPreviewer previewer, byte[] bytes, CancellationToken ct)
    {
        var envelope = helper.Unwrap(bytes, area.ReadOptions);
        area.Prepare(envelope, helper);
        var preview = await previewer.PreviewAsync(new TransferImportInput(envelope, helper.IsSamePlace(envelope.Source)), ct).ConfigureAwait(false);
        if (area.Kind == TransferAreaKind.UpdateOnly)
        {
            foreach (var row in preview.Rows.Where(r => r.Status == PreviewRow.StatusNew))
            {
                row.Status = PreviewRow.StatusBlocked;
                row.ReasonCode = DataTransferCodes.NotFoundHere;
            }
        }

        return (envelope, preview);
    }
}

public static class TransferAreaServiceCollectionExtensions
{
    /// <summary>
    /// Registers an area's definition (singleton), and once the registry and the import service. Register it in the Api
    /// and in the worker part that runs the area's jobs.
    /// </summary>
    public static IServiceCollection AddTransferArea<TArea>(this IServiceCollection services)
        where TArea : TransferArea, new()
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<TransferArea, TArea>());
        services.TryAddSingleton<TransferAreaRegistry>();
        services.TryAddScoped<ITransferImportService, TransferImportService>();
        return services;
    }

    /// <summary>Registers an area's import preview (scoped), used by preview and apply.</summary>
    public static IServiceCollection AddTransferImportPreviewer<TPreviewer>(this IServiceCollection services)
        where TPreviewer : class, ITransferImportPreviewer
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ITransferImportPreviewer, TPreviewer>());
        return services;
    }
}
