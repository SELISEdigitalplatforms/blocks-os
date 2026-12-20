using Microsoft.Extensions.Configuration;

namespace Localization.DomainService.Services
{
    /// <summary>
    /// The <c>Ai</c> section of localization's configuration (stored as <c>Areas:Localization:Ai</c> in both hosts and read
    /// through localization's area view). Read again for every resolution, so a fixed value is picked up once the
    /// cached result has expired.
    /// </summary>
    public sealed class LocalizationAiSettings
    {
        public const string SectionName = "Ai";
        public const string ProviderKey = SectionName + ":Provider";
        public const string AllowedModelIdsKey = SectionName + ":AllowedModelIds";
        public const string DefaultModelIdKey = SectionName + ":DefaultModelId";
        public const string CatalogTenantIdKey = SectionName + ":CatalogTenantId";
        public const string ModelSelectionEnabledKey = SectionName + ":ModelSelectionEnabled";

        /// <summary>The catalogue tenant when <see cref="CatalogTenantIdKey"/> is not set, as in Blocks Studio.</summary>
        public const string CatalogTenantFallbackKey = "FrontendRuntime:BLOCKS_X_BLOCKS_KEY";

        public const string BlocksAgentsProvider = "BlocksAgents";
        public const string AzureProvider = "Azure";

        private LocalizationAiSettings()
        {
        }

        /// <summary>The trimmed <c>Provider</c> value; empty when absent.</summary>
        public string Provider { get; private init; } = string.Empty;

        /// <summary><c>Provider</c> is <see cref="BlocksAgentsProvider"/> (any case): resolve from the catalogue, with the Azure fallback.</summary>
        public bool UsesBlocksAgents => string.Equals(Provider, BlocksAgentsProvider, StringComparison.OrdinalIgnoreCase);

        /// <summary><c>Provider</c> is set to something other than the two known values (it then means the Azure path).</summary>
        public bool ProviderUnrecognised => Provider.Length > 0 && !UsesBlocksAgents
            && !string.Equals(Provider, AzureProvider, StringComparison.OrdinalIgnoreCase);

        /// <summary>Catalogue ids localization may use: trimmed, empty entries left out.</summary>
        public IReadOnlyList<string> AllowedModelIds { get; private init; } = Array.Empty<string>();

        public string DefaultModelId { get; private init; } = string.Empty;

        /// <summary><see cref="CatalogTenantIdKey"/>, else <see cref="CatalogTenantFallbackKey"/>, trimmed; empty when neither is set.</summary>
        public string CatalogTenantId { get; private init; } = string.Empty;

        /// <summary>Carried by both hosts now; read from Phase 2 on.</summary>
        public bool ModelSelectionEnabled { get; private init; }

        public bool IsAllowed(string modelId) => AllowedModelIds.Contains(modelId, StringComparer.Ordinal);

        public static LocalizationAiSettings Read(IConfiguration configuration)
        {
            ArgumentNullException.ThrowIfNull(configuration);
            var catalogTenantId = Trimmed(configuration[CatalogTenantIdKey]);
            return new LocalizationAiSettings
            {
                Provider = Trimmed(configuration[ProviderKey]),
                // A configuration double may return no section at all.
                AllowedModelIds = (configuration.GetSection(AllowedModelIdsKey)?.GetChildren() ?? Enumerable.Empty<IConfigurationSection>())
                    .Select(child => Trimmed(child.Value))
                    .Where(id => id.Length > 0)
                    .ToList(),
                DefaultModelId = Trimmed(configuration[DefaultModelIdKey]),
                CatalogTenantId = catalogTenantId.Length > 0 ? catalogTenantId : Trimmed(configuration[CatalogTenantFallbackKey]),
                ModelSelectionEnabled = bool.TryParse(configuration[ModelSelectionEnabledKey], out var enabled) && enabled
            };
        }

        private static string Trimmed(string? value) => value?.Trim() ?? string.Empty;
    }
}
