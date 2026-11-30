using Blocks.Genesis;

namespace Identifier.DomainService.Preference.Services
{
    /// <summary>The signed-in user's own settings, by key. Every call acts on the caller only.</summary>
    public interface IBlocksUserPreferenceService
    {
        Task<GetBlocksUserPreferenceResponse> GetAsync(GetBlocksUserPreferenceRequest request, CancellationToken cancellationToken = default);

        Task<BaseResponse> SaveAsync(SaveBlocksUserPreferenceRequest request, CancellationToken cancellationToken = default);
    }
}
