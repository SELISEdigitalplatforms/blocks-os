using Blocks.Genesis;
using Localization.DomainService.Repositories.LocalizationAi;
using Microsoft.Extensions.Configuration;

namespace Localization.DomainService.Services
{
    /// <summary>
    /// <see cref="ILocalizationAiSettingsService"/>. The configuration is localization's view (the host's area view),
    /// the same values the model resolver reads.
    /// </summary>
    public sealed class LocalizationAiSettingsService : ILocalizationAiSettingsService
    {
        private readonly IConfiguration _configuration;
        private readonly IBlocksAgentsModelCatalog _catalog;
        private readonly ILocalizationAiSettingsRepository _repository;
        private readonly ITranslationModelResolver _resolver;
        private readonly TimeProvider _timeProvider;

        public LocalizationAiSettingsService(IConfiguration configuration, IBlocksAgentsModelCatalog catalog,
            ILocalizationAiSettingsRepository repository, ITranslationModelResolver resolver, TimeProvider? timeProvider = null)
        {
            _configuration = configuration;
            _catalog = catalog;
            _repository = repository;
            _resolver = resolver;
            _timeProvider = timeProvider ?? TimeProvider.System;
        }

        public bool SelectionEnabled => Settings.ModelSelectionEnabled;

        private LocalizationAiSettings Settings => LocalizationAiSettings.Read(_configuration);

        private static string ProjectId => BlocksContext.GetContext()?.TenantId ?? string.Empty;

        public async Task<IReadOnlyList<LocalizationAiModel>> GetModelsAsync(CancellationToken cancellationToken)
        {
            var settings = Settings;
            var allowed = settings.AllowedModelIds.Distinct(StringComparer.Ordinal).ToList();
            if (settings.CatalogTenantId.Length == 0 || allowed.Count == 0)
                return Array.Empty<LocalizationAiModel>();

            var entries = await _catalog.FindNamesAsync(settings.CatalogTenantId, allowed, cancellationToken).ConfigureAwait(false);
            var byId = entries.GroupBy(entry => entry.Id, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            return allowed
                .Where(byId.ContainsKey)
                .Select(id => new LocalizationAiModel(id, DisplayName(byId[id]), id == settings.DefaultModelId))
                .ToList();
        }

        /// <summary><c>ModelNameLabel</c>, else <c>ModelName</c>.</summary>
        internal static string DisplayName(BlocksAgentModel entry) =>
            string.IsNullOrWhiteSpace(entry.ModelNameLabel) ? entry.ModelName : entry.ModelNameLabel;

        public async Task<LocalizationAiProjectSettingsView> GetSettingsAsync(CancellationToken cancellationToken)
        {
            var settings = Settings;
            var defaultModelId = settings.DefaultModelId.Length == 0 ? null : settings.DefaultModelId;
            var saved = await _repository.FindAsync(ProjectId, cancellationToken).ConfigureAwait(false);
            if (saved == null)
                return new LocalizationAiProjectSettingsView(null, true, defaultModelId, null, null);

            var modelId = string.IsNullOrEmpty(saved.ModelId) ? null : saved.ModelId;
            var isAllowed = modelId == null || settings.IsAllowed(modelId);
            return new LocalizationAiProjectSettingsView(modelId, isAllowed, defaultModelId, saved.UpdatedBy,
                DateTime.SpecifyKind(saved.UpdatedDate, DateTimeKind.Utc));
        }

        public bool CanSave(string? modelId)
        {
            var trimmed = Trimmed(modelId);
            return trimmed == null || Settings.IsAllowed(trimmed);
        }

        public async Task SaveAsync(string? modelId, CancellationToken cancellationToken)
        {
            var projectId = ProjectId;
            await _repository.SaveAsync(projectId, Trimmed(modelId), BlocksContext.GetContext()?.UserId,
                _timeProvider.GetUtcNow().UtcDateTime, cancellationToken).ConfigureAwait(false);
            _resolver.Forget(projectId);
        }

        private static string? Trimmed(string? value)
        {
            var trimmed = value?.Trim();
            return string.IsNullOrEmpty(trimmed) ? null : trimmed;
        }
    }
}
