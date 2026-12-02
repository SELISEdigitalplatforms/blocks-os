using Blocks.Genesis.Entities.Logic;

namespace Functions.DomainService.Repositories
{
    /// <summary>
    /// Read access to the old functions (collection <c>Functions</c>), kept only for the one-time move into the
    /// Function App workspace (<c>TenantApp/Migration</c>). Every method takes <c>tenantId</c> explicitly.
    /// </summary>
    public interface IFunctionRepository
    {
        /// <summary>A page of the functions that are not deleted, without their source.</summary>
        Task<(IReadOnlyList<FunctionEntity> Items, long TotalCount)> GetAllAsync(
            string tenantId, string? searchKey, string? status, string? sortBy,
            int pageNumber, int pageSize, CancellationToken cancellationToken = default);

        /// <summary>One function that is not deleted, with its source.</summary>
        Task<FunctionEntity?> GetByIdAsync(string tenantId, string functionId, CancellationToken cancellationToken = default);
    }
}
