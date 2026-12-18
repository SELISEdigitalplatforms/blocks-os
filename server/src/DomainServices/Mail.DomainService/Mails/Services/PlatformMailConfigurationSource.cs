using Blocks.Genesis;
using Mail.DomainService.Entities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver;

namespace Mail.DomainService.Mails
{
    /// <summary>
    /// The configuration a send actually uses, and the tenant whose Blocks Secrets hold its credential.
    /// </summary>
    /// <param name="Configuration">The record to send with. For the platform record it is a fresh copy, never stored.</param>
    /// <param name="CredentialTenantId">The tenant to read the credential in; null = the caller's own tenant.</param>
    public sealed record EffectiveMailConfiguration(MailServerConfiguration Configuration, string? CredentialTenantId);

    /// <summary>
    /// The platform mail record (<see cref="MailServerConfiguration.IsDefault"/>) lives with its transport and
    /// credential in the root tenant only. A project gets a copy with the safe fields (name, sender name and address,
    /// flags) and no host, user or credential, so the platform account never reaches a project's database or secret
    /// store. At send time the root record stands in for that copy.
    /// </summary>
    public interface IPlatformMailConfigurationSource
    {
        /// <summary>
        /// The root tenant's platform record in place of <paramref name="chosen"/> when <paramref name="chosen"/> is a
        /// project's credential-less copy of it; otherwise <paramref name="chosen"/> itself, read with the caller's
        /// tenant. Never throws for a missing root record: the send then fails on the credential as before.
        /// </summary>
        Task<EffectiveMailConfiguration> ResolveAsync(MailServerConfiguration chosen, CancellationToken cancellationToken = default);
    }

    /// <remarks>
    /// Only a record with no credential of its own stands in for the root one, so a project that still holds the older
    /// full copy (with its own secret) sends exactly as before until that copy is cleaned up. Everything about the
    /// transport comes from the root record, never from the project's copy: a project cannot point the platform
    /// credential at a host of its choosing. Only the sender name, which blocks-os lets a project change on this
    /// record, is taken from the project's copy.
    /// </remarks>
    public sealed class PlatformMailConfigurationSource : IPlatformMailConfigurationSource
    {
        public const string CollectionName = "MailServerConfigurations";
        public const string RootTenantIdKey = "RootTenantId";

        // Ids only on these lines: the root record's host and user are not the project's to see.
        private static readonly Action<ILogger, string?, string, Exception?> _logNotResolved = LoggerMessage.Define<string?, string>(
            LogLevel.Error, new EventId(0, "PlatformMailRecordNotResolved"),
            "[mail-config] platform-record config={ConfigId} result=not-resolved reason={Reason}");

        private static readonly Action<ILogger, string?, string?, Exception?> _logResolved = LoggerMessage.Define<string?, string?>(
            LogLevel.Information, new EventId(0, "PlatformMailRecordResolved"),
            "[mail-config] platform-record config={ConfigId} root-config={RootConfigId}");

        private readonly IDbContextProvider _dbContextProvider;
        private readonly IBlocksSecret _blocksSecret;
        private readonly IConfiguration _configuration;
        private readonly ILogger<PlatformMailConfigurationSource> _logger;

        public PlatformMailConfigurationSource(
            IDbContextProvider dbContextProvider,
            IBlocksSecret blocksSecret,
            IConfiguration configuration,
            ILogger<PlatformMailConfigurationSource>? logger = null)
        {
            _dbContextProvider = dbContextProvider;
            _blocksSecret = blocksSecret;
            _configuration = configuration;
            _logger = logger ?? NullLogger<PlatformMailConfigurationSource>.Instance;
        }

        public async Task<EffectiveMailConfiguration> ResolveAsync(MailServerConfiguration chosen, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(chosen);
            var own = new EffectiveMailConfiguration(chosen, null);

            if (!IsPlatformCopy(chosen))
                return own;

            var rootTenantId = _configuration[RootTenantIdKey];
            if (string.IsNullOrWhiteSpace(rootTenantId))
            {
                _logNotResolved(_logger, chosen.ItemId, "RootTenantIdNotConfigured", null);
                return own;
            }

            // The root tenant reads its own record directly.
            if (string.Equals(BlocksContext.GetContext()?.TenantId, rootTenantId, StringComparison.Ordinal))
                return own;

            var root = await ReadRootRecordAsync(chosen.ItemId, cancellationToken).ConfigureAwait(false);
            if (root is null)
            {
                _logNotResolved(_logger, chosen.ItemId, "NoRootPlatformRecord", null);
                return own;
            }

            _logResolved(_logger, chosen.ItemId, root.ItemId, null);
            return new EffectiveMailConfiguration(AsProjectRecord(root, chosen), rootTenantId);
        }

        /// <summary>A project's copy of the platform record: outbound, <c>IsDefault</c>, and no credential of its own.</summary>
        public static bool IsPlatformCopy(MailServerConfiguration configuration) =>
            configuration is not null
            && configuration.IsDefault
            && !configuration.IsInbound
            && string.IsNullOrEmpty(configuration.AccountPasswordReference)
            && string.IsNullOrEmpty(configuration.AccountPassword)
            && string.IsNullOrEmpty(configuration.ClientSecretReference);

        /// <summary>
        /// The root record with the same id as the project's copy (they share the seed's id), else the root's outbound
        /// platform record with the lowest id.
        /// </summary>
        private async Task<MailServerConfiguration?> ReadRootRecordAsync(string? copyId, CancellationToken cancellationToken)
        {
            var collection = _dbContextProvider
                .GetDatabase(_blocksSecret.DatabaseConnectionString, _blocksSecret.RootDatabaseName)
                .GetCollection<MailServerConfiguration>(CollectionName);
            var filter = Builders<MailServerConfiguration>.Filter;
            var records = await collection
                .Find(filter.Eq(c => c.IsDefault, true) & filter.Ne(c => c.IsInbound, true))
                .Sort(Builders<MailServerConfiguration>.Sort.Ascending(c => c.ItemId))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            return records.Find(c => c.ItemId == copyId) ?? records.FirstOrDefault();
        }

        /// <summary>The root record under the project's id and organization, with the project's sender name when it set one.</summary>
        private static MailServerConfiguration AsProjectRecord(MailServerConfiguration root, MailServerConfiguration copy)
        {
            root.ItemId = copy.ItemId;
            root.OrganizationId = copy.OrganizationId;
            if (!string.IsNullOrWhiteSpace(copy.SenderName))
                root.SenderName = copy.SenderName;
            return root;
        }
    }
}
