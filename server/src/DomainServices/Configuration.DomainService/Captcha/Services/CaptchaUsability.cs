using Blocks.Genesis;
using Blocks.Secrets;
using Configuration.DomainService.Captcha.ResponseModel;
using Configuration.DomainService.Captcha.V3;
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
    /// The one definition of "captcha is configured" (spec §6.4 of blocks-os#653): the version that would be checked is
    /// usable. When the reCAPTCHA v3 settings are on or damaged, they are that version (<see cref="IsV3UsableAsync"/>);
    /// otherwise today's configuration (<see cref="IsUsableAsync"/>), the same selection as the shared check of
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

        /// <summary>The environment's reCAPTCHA v3 rows (one read). A failed read throws, never counts as off.</summary>
        Task<CaptchaV3Rows> ReadV3Async(CancellationToken cancellationToken);

        /// <summary>
        /// Whether <paramref name="settings"/> are usable: not damaged, with a site key, a threshold from 0.0 to 1.0 and
        /// a linked secret with status <c>active</c> (one secret status read, only when the rest is there). Whether v3
        /// is on does not matter here.
        /// </summary>
        Task<bool> IsV3UsableAsync(CaptchaV3Settings? settings, CancellationToken cancellationToken);

        /// <summary>
        /// Captcha is configured: the v3 settings when they are on or damaged (today's configuration is then not read),
        /// otherwise today's configuration, exactly as <see cref="IsUsableAsync"/>.
        /// </summary>
        Task<bool> IsConfiguredAsync(CancellationToken cancellationToken);
    }

    public sealed class CaptchaUsability : ICaptchaUsability
    {
        public const string OlderCollectionName = "Secrets";

        private static readonly string[] _providers = ["recaptcha", "hcaptcha"];

        private readonly IKeyValueStore _store;
        private readonly IDbContextProvider _dbContextProvider;
        private readonly ISecretService _secretService;
        private readonly ILogger<CaptchaUsability> _logger;
        private readonly ICaptchaV3Store _v3Store;

        public CaptchaUsability(
            IKeyValueStore store, IDbContextProvider dbContextProvider, ISecretService secretService, ILogger<CaptchaUsability> logger, ICaptchaV3Store? v3Store = null)
        {
            _store = store;
            _dbContextProvider = dbContextProvider;
            _secretService = secretService;
            _logger = logger;
            _v3Store = v3Store ?? new CaptchaV3Store(store, dbContextProvider);
        }

        public Task<CaptchaV3Rows> ReadV3Async(CancellationToken cancellationToken) => _v3Store.ReadAsync(cancellationToken);

        public async Task<bool> IsV3UsableAsync(CaptchaV3Settings? settings, CancellationToken cancellationToken)
        {
            if (settings is not { IsComplete: true })
            {
                return false;
            }

            var status = await LinkedSecretStatus
                .ResolveAsync(_secretService, settings.SecretId, _logger, V3ConfigurationKind, CaptchaV3Store.StoreKey, cancellationToken)
                .ConfigureAwait(false);
            return status == LinkedSecretStatus.Active;
        }

        public async Task<bool> IsConfiguredAsync(CancellationToken cancellationToken)
        {
            var v3 = await ReadV3Async(cancellationToken).ConfigureAwait(false);
            if (v3.CountsAsOn)
            {
                return await IsV3UsableAsync(v3.First, cancellationToken).ConfigureAwait(false);
            }

            var records = await ReadRecordsAsync(cancellationToken).ConfigureAwait(false);
            return await IsUsableAsync(records, cancellationToken).ConfigureAwait(false);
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
        private const string V3ConfigurationKind = "captcha-v3";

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
