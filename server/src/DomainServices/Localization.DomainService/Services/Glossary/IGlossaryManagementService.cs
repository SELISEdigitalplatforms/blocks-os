using Blocks.Genesis;
using Localization.DomainService.Shared;

namespace Localization.DomainService.Services
{
    public interface IGlossaryManagementService
    {
        Task<GetGlossariesResponse> GetGlossariesAsync(GetGlossariesRequest request);
        Task<Glossary?> GetGlossaryByIdAsync(string itemId);

        /// <summary>The existing glossaries in request order (one query); missing ids are omitted.</summary>
        Task<List<Glossary>> GetGlossariesByIdsAsync(IReadOnlyList<string> itemIds);

        /// <summary>Null when the glossary doesn't exist.</summary>
        Task<GlossaryUsageResponse?> GetGlossaryUsageAsync(GlossaryUsageRequest request);
        Task<ApiResponse> SaveGlossaryAsync(Glossary glossary);

        /// <summary>The same save, recorded in the glossary history with the given source and operation id.</summary>
        Task<ApiResponse> SaveGlossaryAsync(Glossary glossary, GlossaryChangeOrigin origin);

        /// <summary>
        /// Puts the term back to the entry's recorded version (scope and modules stay current), through the validated
        /// save path with origin Restore. <paramref name="version"/> must be the term's stored version.
        /// </summary>
        Task<ApiResponse> RestoreGlossaryAsync(Repositories.GlossaryHistoryEntry entry, int version);
        Task<BaseMutationResponse> DeleteGlossaryAsync(DeleteGlossaryRequest request);
    }
}
