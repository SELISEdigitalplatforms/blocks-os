using System.Text.Json.Nodes;
using Blocks.DataTransfer.Contracts;
using Microsoft.AspNetCore.Http;

namespace Blocks.DataTransfer;

/// <summary>
/// The shared transfer toolkit, with no business logic: Envelope, Secrets, Redaction and Diff. Request errors
/// are <see cref="DataTransferException"/>s; <see cref="Mvc.DataTransferErrorFilterAttribute"/> answers them.
/// </summary>
public interface IDataTransferHelper
{
    DataTransferOptions Limits { get; }

    // ---- Envelope ----

    /// <summary>The upload's bytes. <c>FILE_REQUIRED</c> when null or empty; reads at most MaxImportFileBytes + 1 bytes, <c>FILE_TOO_LARGE</c> above the limit.</summary>
    Task<byte[]> ReadUploadAsync(IFormFile? file, CancellationToken ct);

    /// <summary>The caller's tenant environment and project name; empty strings when the tenant is unknown.</summary>
    Task<EnvelopeSource> GetSourceAsync(CancellationToken ct);

    /// <summary>
    /// An envelope stamped now (UTC), with one <see cref="ComputeHash{T}"/> per item (leaving out <paramref name="hashIgnore"/>).
    /// <c>EXPORT_NO_ITEMS</c> / <c>EXPORT_TOO_MANY_ITEMS</c>; never truncates.
    /// </summary>
    DataTransferEnvelope<TItem> Wrap<TItem>(string format, int schemaVersion, IReadOnlyList<TItem> items,
        IReadOnlyList<string> secretNames, IReadOnlyList<MaskedValue> maskedValues, EnvelopeSource source, IEnumerable<string>? hashIgnore = null);

    /// <summary>
    /// Lowercase hex SHA-256 of the item's canonical JSON (keys sorted, nulls left out), without the top-level
    /// properties in <paramref name="ignore"/> (wire names, e.g. <c>sourceId</c>). Same content, same hash.
    /// </summary>
    string ComputeHash<T>(T item, IEnumerable<string>? ignore = null);

    /// <summary>Indented UTF-8 JSON. <c>EXPORT_TOO_LARGE</c> above MaxImportFileBytes, and no bytes.</summary>
    byte[] Serialize<TItem>(DataTransferEnvelope<TItem> envelope);

    /// <summary>Checks a file in the order size, JSON, legacy or format, version, items, count.</summary>
    UnwrappedEnvelope Unwrap(ReadOnlyMemory<byte> file, EnvelopeReadOptions options);

    /// <summary><c>NO_ITEMS</c> for 0, <c>TOO_MANY_ITEMS</c> above MaxImportItems.</summary>
    void EnsureItemCount(int count);

    /// <summary>One check per item, in item order, against rows the server recomputed. <c>INVALID_CHOICES</c> for an unknown or repeated key.</summary>
    IReadOnlyList<ImportRowChoiceCheck> ValidateChoices<TItem>(ImportApplyRequest<TItem> request, IReadOnlyList<PreviewRow> recomputed);

    // ---- Secrets ----

    bool IsSensitiveKey(string? key);

    string? MaskValue(string? key, string? value);

    bool IsMasked(string? value);

    bool LooksLikeLiteralCredential(string? key, string? value);

    IReadOnlyList<string> FindSecretNames(string? text);

    IReadOnlyList<string> FindSecretNames(JsonNode? node);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054:URI-like parameters should not be strings", Justification = "The spec contract (#282 6.7) takes and returns URL text byte for byte; a Uri would re-encode it.")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1055:URI-like return values should not be strings", Justification = "The spec contract (#282 6.7) takes and returns URL text byte for byte; a Uri would re-encode it.")]
    string MaskUrlCredentials(string? url, out bool masked);

    Task<SecretNameCheck> CheckSecretNamesAsync(IReadOnlyCollection<string> names, CancellationToken ct);

    // ---- Redaction ----

    string RedactText(string? text);

    // ---- Diff ----

    IReadOnlyList<FieldChange> CheckDiff<T>(T? mine, T? incoming, IEnumerable<string> properties);
}
