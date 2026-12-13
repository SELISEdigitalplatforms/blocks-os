using System.Text.Json.Nodes;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Internal;
using Blocks.Genesis;
using Blocks.Lmt.Utilities;
using Blocks.Secrets;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Blocks.DataTransfer;

/// <summary>A thin facade over <c>Internal/</c>. Scoped, because <see cref="ISecretService"/> is.</summary>
public sealed class DataTransferHelper : IDataTransferHelper
{
    private readonly ISecretService _secrets;
    private readonly ITenants _tenants;
    private readonly ILogger<DataTransferHelper> _logger;
    private readonly EnvelopeCodec _envelope;

    public DataTransferHelper(
        IOptions<DataTransferOptions> options,
        ISecretService secrets,
        ITenants tenants,
        TimeProvider time,
        ILogger<DataTransferHelper> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        Limits = options.Value;
        _secrets = secrets;
        _tenants = tenants;
        _logger = logger;
        _envelope = new EnvelopeCodec(Limits, time);
    }

    public DataTransferOptions Limits { get; }

    // ---- Envelope ----

    public Task<byte[]> ReadUploadAsync(IFormFile? file, CancellationToken ct) => _envelope.ReadUploadAsync(file, ct);

    public Task<EnvelopeSource> GetSourceAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var tenantId = BlocksContext.GetContext()?.TenantId;
        var tenant = string.IsNullOrEmpty(tenantId) ? null : _tenants.GetTenantByID(tenantId);
        return Task.FromResult(new EnvelopeSource
        {
            Environment = tenant?.Environment ?? string.Empty,
            ProjectName = tenant?.Name ?? string.Empty,
        });
    }

    public DataTransferEnvelope<TItem> Wrap<TItem>(string format, int schemaVersion, IReadOnlyList<TItem> items,
        IReadOnlyList<string> secretNames, IReadOnlyList<MaskedValue> maskedValues, EnvelopeSource source, IEnumerable<string>? hashIgnore = null) =>
        _envelope.Wrap(format, schemaVersion, items, secretNames, maskedValues, source, hashIgnore);

    public string ComputeHash<T>(T item, IEnumerable<string>? ignore = null) => ItemHash.Compute(item, ignore);

    public byte[] Serialize<TItem>(DataTransferEnvelope<TItem> envelope) => _envelope.Serialize(envelope);

    public UnwrappedEnvelope Unwrap(ReadOnlyMemory<byte> file, EnvelopeReadOptions options) => _envelope.Unwrap(file, options);

    public void EnsureItemCount(int count) => _envelope.EnsureItemCount(count);

    public IReadOnlyList<ImportRowChoiceCheck> ValidateChoices<TItem>(ImportApplyRequest<TItem> request, IReadOnlyList<PreviewRow> recomputed) =>
        EnvelopeCodec.ValidateChoices(request, recomputed);

    // ---- Secrets ----

    public bool IsSensitiveKey(string? key) => SecretMasking.IsSensitiveKey(key);

    public string? MaskValue(string? key, string? value) => SecretMasking.MaskValue(key, value);

    public bool IsMasked(string? value) => SecretMasking.IsMasked(value);

    public bool LooksLikeLiteralCredential(string? key, string? value) => SecretMasking.LooksLikeLiteralCredential(key, value);

    public IReadOnlyList<string> FindSecretNames(string? text) => SecretRefs.Names(text);

    public IReadOnlyList<string> FindSecretNames(JsonNode? node) => SecretRefs.Names(node);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1055:URI-like return values should not be strings", Justification = "The spec contract (#282 6.7) takes and returns URL text byte for byte; a Uri would re-encode it.")]
    public string MaskUrlCredentials(string? url, out bool masked) => SecretMasking.MaskUrlCredentials(url, out masked);

    public Task<SecretNameCheck> CheckSecretNamesAsync(IReadOnlyCollection<string> names, CancellationToken ct) =>
        SecretNameLookup.CheckAsync(_secrets, names, _logger, ct);

    // ---- Redaction ----

    public string RedactText(string? text) => LogRedactor.Redact(text) ?? string.Empty;

    // ---- Diff ----

    public IReadOnlyList<FieldChange> CheckDiff<T>(T? mine, T? incoming, IEnumerable<string> properties) =>
        JsonDiff.Check(mine, incoming, properties);
}
