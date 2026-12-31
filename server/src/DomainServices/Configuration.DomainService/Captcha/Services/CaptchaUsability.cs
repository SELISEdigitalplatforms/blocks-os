using Blocks.Genesis;
using Blocks.Secrets;
using Configuration.DomainService.Captcha.ResponseModel;
using Configuration.DomainService.Shared.Secrets;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Configuration.DomainService.Captcha.Services
{
    /// <summary>One captcha configuration record as the usability rule sees it.</summary>
    /// <param name="KnownSecretStatus">The linked secret's status when it is already known (a save that sends a new
    /// value counts it as active); null to read it when needed.</param>
    public sealed record CaptchaCandidate(
        string ItemId, bool IsEnable, string? Provider, string? CaptchaKey, string? SecretId, string? KnownSecretStatus = null)
    {
        public static CaptchaCandidate Of(KeyValueItem<CaptchaConfigResult> item)
        {
            ArgumentNullException.ThrowIfNull(item);
            return new(item.ItemId, item.Value.IsEnable, item.Value.Provider, item.Value.CaptchaKey, item.Value.SecretId);
        }
    }

    /// <summary>The older captcha document (collection <c>Secrets</c>, <c>SecretKey</c> = <c>captcha</c>).</summary>
    public sealed record OlderCaptchaDocument(bool IsEnable, string? Provider, string? CaptchaKey, bool HasSecret);

    /// <summary>
    /// The one definition of a usable captcha configuration (spec §6.5), the same selection as the shared check of
    /// Genesis: the first enabled record under the key <c>captcha</c> ordered by <c>ItemId</c> (ordinal); without an
    /// enabled record, the older document when it is enabled. Usable means the selected configuration is complete:
    /// provider <c>recaptcha</c> or <c>hcaptcha</c>, a site key, and a linked secret that is active (in the older
    /// document: a stored secret value). An incomplete first record is not skipped.
    /// </summary>
    public interface ICaptchaUsability
    {
        /// <summary>The environment's records under the key <c>captcha</c> (one read).</summary>
        Task<IReadOnlyList<CaptchaCandidate>> ReadRecordsAsync(CancellationToken cancellationToken);

        /// <summary>Whether <paramref name="records"/> (plus the older document, read only when needed) give a usable configuration.</summary>
        Task<bool> IsUsableAsync(IReadOnlyList<CaptchaCandidate> records, CancellationToken cancellationToken);
    }

    public sealed class CaptchaUsability : ICaptchaUsability
    {
        public const string OlderCollectionName = "Secrets";

        private static readonly string[] _providers = ["recaptcha", "hcaptcha"];

        private readonly IKeyValueStore _store;
        private readonly IDbContextProvider _dbContextProvider;
        private readonly ISecretService _secretService;
        private readonly ILogger<CaptchaUsability> _logger;

        public CaptchaUsability(IKeyValueStore store, IDbContextProvider dbContextProvider, ISecretService secretService, ILogger<CaptchaUsability> logger)
        {
            _store = store;
            _dbContextProvider = dbContextProvider;
            _secretService = secretService;
            _logger = logger;
        }

        public async Task<IReadOnlyList<CaptchaCandidate>> ReadRecordsAsync(CancellationToken cancellationToken)
        {
            var items = await _store
                .GetAllAsync<CaptchaConfigResult>(CaptchaConfigService.StoreKey, tags: null, impersonated: true, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            return [.. items.Select(CaptchaCandidate.Of)];
        }

        public async Task<bool> IsUsableAsync(IReadOnlyList<CaptchaCandidate> records, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(records);
            var selected = Select(records);
            if (selected is not null)
            {
                if (!IsComplete(selected.Provider, selected.CaptchaKey) || string.IsNullOrEmpty(selected.SecretId))
                {
                    return false;
                }

                var status = selected.KnownSecretStatus ?? await LinkedSecretStatus
                    .ResolveAsync(_secretService, selected.SecretId, _logger, ConfigurationKind, selected.ItemId, cancellationToken)
                    .ConfigureAwait(false);
                return status == LinkedSecretStatus.Active;
            }

            var older = await ReadOlderDocumentAsync(cancellationToken).ConfigureAwait(false);
            return older is { IsEnable: true, HasSecret: true } && IsComplete(older.Provider, older.CaptchaKey);
        }

        /// <summary>The record the shared check uses: the first enabled one by <c>ItemId</c> (ordinal).</summary>
        public static CaptchaCandidate? Select(IEnumerable<CaptchaCandidate> records) =>
            records.Where(r => r.IsEnable).OrderBy(r => r.ItemId, StringComparer.Ordinal).FirstOrDefault();

        public static bool IsComplete(string? provider, string? siteKey) =>
            !string.IsNullOrWhiteSpace(siteKey)
            && _providers.Contains(provider?.Trim() ?? string.Empty, StringComparer.OrdinalIgnoreCase);

        private const string ConfigurationKind = "captcha";

        private async Task<OlderCaptchaDocument?> ReadOlderDocumentAsync(CancellationToken cancellationToken)
        {
            var collection = _dbContextProvider.GetCollection<BsonDocument>(OlderCollectionName)
                ?? throw new InvalidOperationException("No environment database in the current context.");
            var document = await collection
                .Find(new BsonDocument("SecretKey", CaptchaConfigService.StoreKey))
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
            return OlderOf(document);
        }

        /// <summary>The values of the older document's <c>KeyValuePairs</c> map; text or boolean values are both read.</summary>
        internal static OlderCaptchaDocument? OlderOf(BsonDocument? document)
        {
            if (document is null || !document.TryGetValue("KeyValuePairs", out var raw) || raw is not BsonDocument values)
            {
                return null;
            }

            string? Text(string name) =>
                values.TryGetValue(name, out var value) && value.IsString ? value.AsString : null;

            var enabled = values.TryGetValue("isEnable", out var flag)
                && ((flag.IsBoolean && flag.AsBoolean) || (flag.IsString && bool.TryParse(flag.AsString, out var parsed) && parsed));
            return new OlderCaptchaDocument(enabled, Text("provider"), Text("captchaKey"), !string.IsNullOrEmpty(Text("captchaSecret")));
        }
    }
}
