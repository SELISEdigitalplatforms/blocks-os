using Blocks.Genesis;
using Localization.DomainService.Repositories;
using Localization.DomainService.Shared;

namespace Localization.DomainService.Services
{
    public interface IModuleManagementService
    {
        Task<ApiResponse> SaveModuleAsync(SaveModuleRequest module);
        Task<List<BlocksLanguageModule>> GetModulesAsync(string? moduleId = null);
        Task<List<BlocksLanguageModule>> GetModulesAsync(string projectKey,string? moduleId = null);
        Task<BaseMutationResponse> DeleteModuleAsync(DeleteModuleRequest request);
        Task<BaseMutationResponse> TagGlossaryAsync(TagGlossaryRequest request);
        /// <summary>Fills a blank ElementApplicationContext from the description of the request's module.</summary>
        Task ApplyModuleContextAsync(SuggestLanguageRequest query);
    }
}
