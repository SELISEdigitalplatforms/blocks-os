using Localization.DomainService.Services;

namespace Localization.DomainService.Repositories
{
    /// <summary>
    /// Detects duplicate keys (same ModuleId + KeyName) and duplicate modules (same ModuleName),
    /// and creates the unique indexes that prevent new ones once a tenant has none.
    /// </summary>
    public interface ILocalizationUniquenessRepository
    {
        /// <summary>Read-only duplicate counts and index state for the tenant. Never creates indexes.</summary>
        Task<GetDuplicateSummaryResponse> GetDuplicateSummaryAsync(string tenantId);

        /// <summary>
        /// Creates <c>ux_ModuleId_KeyName</c> and <c>ux_ModuleName</c> for each collection that has no
        /// duplicates. A collection with duplicates, or whose build fails, is skipped and reported as not enforced.
        /// </summary>
        Task<EnforceUniquenessResponse> EnsureUniqueIndexesAsync(string tenantId);

        /// <summary>
        /// Ensures the unique indexes for a write without ever failing it. Returns immediately when both indexes are
        /// known to exist, or when the tenant was found not enforceable less than
        /// <see cref="LocalizationUniquenessRepository.NotEnforcedRecheckInterval"/> ago. Otherwise starts (or joins)
        /// one <see cref="EnsureUniqueIndexesAsync"/> per tenant and waits for it at most <paramref name="maxWait"/>;
        /// an attempt still running after that finishes in the background.
        /// </summary>
        Task EnsureForWriteAsync(string tenantId, TimeSpan maxWait);
    }
}
