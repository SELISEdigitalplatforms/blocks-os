using Localization.DomainService.Shared.Entities;

namespace Localization.DomainService.Repositories.LocalizationAi
{
    /// <summary>The <see cref="LocalizationAiProjectSettings"/> document of one project's database.</summary>
    public interface ILocalizationAiSettingsRepository
    {
        /// <summary>The project's document, or null when there is none. A database failure is thrown.</summary>
        Task<LocalizationAiProjectSettings?> FindAsync(string projectId, CancellationToken cancellationToken);

        /// <summary>
        /// Upserts the project's document by <c>_id</c> with <see cref="LocalizationAiProjectSettings.IsSystemModel"/>
        /// true. Concurrent saves: the last write wins, and a duplicate-key race is retried as a plain update.
        /// </summary>
        Task SaveAsync(string projectId, string? modelId, string? updatedBy, DateTime updatedDate, CancellationToken cancellationToken);
    }
}
