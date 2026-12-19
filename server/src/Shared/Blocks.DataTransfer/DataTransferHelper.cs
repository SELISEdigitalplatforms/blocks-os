using System.Text.Json.Nodes;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Internal;
using Blocks.Genesis;
using Blocks.Lmt.Utilities;
using Blocks.Secrets;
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

    public Task<EnvelopeSource> GetSourceAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var context = BlocksContext.GetContext();
        var tenantId = context?.TenantId;
        var tenant = string.IsNullOrEmpty(tenantId) ? null : _tenants.GetTenantByID(tenantId);
        return Task.FromResult(new EnvelopeSource
        {
            Environment = tenant?.Environment ?? string.Empty,
            ProjectName = tenant?.Name ?? string.Empty,
            TenantId = string.IsNullOrEmpty(tenantId) ? null : tenantId,
            OrganizationId = string.IsNullOrEmpty(context?.OrganizationId) ? null : context.OrganizationId,
        });
    }

    public bool IsSamePlace(EnvelopeSource? source)
    {
        var context = BlocksContext.GetContext();
        return source is { TenantId.Length: > 0 }
            && string.Equals(source.TenantId, context?.TenantId, StringComparison.Ordinal)
            && string.Equals(source.OrganizationId ?? string.Empty, context?.OrganizationId ?? string.Empty, StringComparison.Ordinal);
    }

    public DataTransferEnvelope<TItem> Wrap<TItem>(string format, int schemaVersion, IReadOnlyList<TItem> items,
        IReadOnlyList<string> secretNames, IReadOnlyList<MaskedValue> maskedValues, EnvelopeSource source, IEnumerable<string>? hashIgnore = null) =>
        _envelope.Wrap(format, schemaVersion, items, secretNames, maskedValues, source, hashIgnore);

    public string ComputeHash<T>(T item, IEnumerable<string>? ignore = null) => ItemHash.Compute(item, ignore);

    public byte[] Serialize<TItem>(DataTransferEnvelope<TItem> envelope, long? maxBytes = null) => _envelope.Serialize(envelope, maxBytes);

    public UnwrappedEnvelope Unwrap(ReadOnlyMemory<byte> file, EnvelopeReadOptions options) => _envelope.Unwrap(file, options);

    public IReadOnlyList<ImportRowChoiceCheck> ValidateChoices<TItem>(ImportApplyRequest<TItem> request, IReadOnlyList<PreviewRow> recomputed) =>
        EnvelopeCodec.ValidateChoices(request, recomputed);

    // ---- Typed-in secrets (D9) ----

    private const string InputPrefix = "dt1:";

    public string ProtectInput(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var key = InputKey();
        var plain = System.Text.Encoding.UTF8.GetBytes(value);
        var nonce = System.Security.Cryptography.RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using (var aes = new System.Security.Cryptography.AesGcm(key, tag.Length))
        {
            aes.Encrypt(nonce, plain, cipher, tag);
        }

        return InputPrefix + Convert.ToBase64String([.. nonce, .. tag, .. cipher]);
    }

    public string UnprotectInput(string protectedValue)
    {
        if (protectedValue is null || !protectedValue.StartsWith(InputPrefix, StringComparison.Ordinal))
        {
            throw new System.Security.Cryptography.CryptographicException("The value is not a protected transfer input.");
        }

        var bytes = Convert.FromBase64String(protectedValue[InputPrefix.Length..]);
        if (bytes.Length < 28) throw new System.Security.Cryptography.CryptographicException("The protected transfer input is too short.");
        var plain = new byte[bytes.Length - 28];
        using (var aes = new System.Security.Cryptography.AesGcm(InputKey(), 16))
        {
            aes.Decrypt(bytes.AsSpan(0, 12), bytes.AsSpan(28), bytes.AsSpan(12, 16), plain);
        }

        return System.Text.Encoding.UTF8.GetString(plain);
    }

    /// <summary>A key of the caller's tenant: its salt (read by the Api and the Worker alike), hashed with a purpose.</summary>
    private byte[] InputKey()
    {
        var tenantId = BlocksContext.GetContext()?.TenantId;
        var salt = string.IsNullOrEmpty(tenantId) ? null : _tenants.GetTenantByID(tenantId)?.TenantSalt;
        if (string.IsNullOrEmpty(salt)) throw new InvalidOperationException("The tenant has no salt to protect transfer inputs with.");
        return System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"blocks.data-transfer.inputs:{tenantId}:{salt}"));
    }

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
