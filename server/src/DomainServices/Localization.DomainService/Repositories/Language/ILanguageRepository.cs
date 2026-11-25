using Localization.DomainService.Services;

namespace Localization.DomainService.Repositories
{
    /// <summary>
    /// The current tenant's languages (<c>BlocksLanguages</c>). Writes are single-document and conditional;
    /// the unique indexes of <see cref="LanguageIndexInitializer"/> reject duplicate codes, duplicate names
    /// and a second default with a duplicate-key <c>MongoWriteException</c>.
    /// </summary>
    public interface ILanguageRepository
    {
        /// <summary>Ensures the language indexes for the current tenant. Never throws; returns true when all exist.</summary>
        Task<bool> EnsureIndexesAsync();

        Task<BlocksLanguage?> GetLanguageByIdAsync(string itemId);
        Task<BlocksLanguage> GetLanguageByNameAsync(string languageName);
        Task<BlocksLanguage?> GetDefaultLanguageAsync();
        Task<bool> AnyLanguageAsync();
        Task<List<Language>> GetAllLanguagesAsync();
        Task<List<Language>> GetAllLanguagesAsync(string projectKey);

        /// <summary>Whether another language (not <paramref name="excludeItemId"/>) has this code, case-insensitively.</summary>
        Task<bool> CodeExistsAsync(string languageCode, string? excludeItemId);

        /// <summary>Whether another language (not <paramref name="excludeItemId"/>) has this name, case-insensitively.</summary>
        Task<bool> NameExistsAsync(string languageName, string? excludeItemId);

        Task InsertAsync(BlocksLanguage language);

        /// <summary>Sets only the name, code and last update date of the language. Returns false when it no longer exists.</summary>
        Task<bool> UpdateNameAndCodeAsync(string itemId, string languageName, string languageCode);

        /// <summary>Clears <c>IsDefault</c> on every language except <paramref name="itemId"/>.</summary>
        Task ClearDefaultExceptAsync(string itemId);

        /// <summary>Sets <c>IsDefault</c> on the language. Returns false when it no longer exists.</summary>
        Task<bool> SetDefaultAsync(string itemId);

        /// <summary>Deletes the language unless it is the default. Returns true when a row was deleted.</summary>
        Task<bool> DeleteNonDefaultAsync(string itemId);
    }
}
