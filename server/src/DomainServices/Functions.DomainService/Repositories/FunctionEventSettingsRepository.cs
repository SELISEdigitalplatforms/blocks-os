using Blocks.Genesis;
using Functions.DomainService.Events;
using Functions.DomainService.Utils;
using MongoDB.Driver;

namespace Functions.DomainService.Repositories
{
    /// <inheritdoc cref="IFunctionEventSettingsRepository"/>
    /// <remarks>
    /// Logic-owned collection in the tenant's database, reached through <see cref="IDbContextProvider"/>. It has no
    /// Genesis schema, so no data-access policy applies to it: the access check is the endpoint's permission.
    /// </remarks>
    public class FunctionEventSettingsRepository : IFunctionEventSettingsRepository
    {
        private readonly IDbContextProvider _dbContextProvider;

        public FunctionEventSettingsRepository(IDbContextProvider dbContextProvider)
        {
            _dbContextProvider = dbContextProvider;
        }

        private IMongoCollection<FunctionEventSettingsEntity> Collection(string tenantId)
            => _dbContextProvider.GetCollection<FunctionEventSettingsEntity>(tenantId, FunctionsConstants.FunctionEventSettingsCollection);

        public async Task<FunctionEventSettingsEntity?> GetAsync(
            string tenantId, string functionId, string? versionId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(functionId)) return null;

            var id = FunctionEventSettingsEntity.IdFor(functionId, string.IsNullOrEmpty(versionId) ? null : versionId);
            return await Collection(tenantId)
                .Find(s => s.ItemId == id && s.FunctionId == functionId)
                .FirstOrDefaultAsync(cancellationToken);
        }
    }
}
