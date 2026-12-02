using Functions.DomainService.Events;

namespace Functions.DomainService.Repositories
{
    /// <summary>
    /// Read access to the old functions' trigger events (collection <c>FunctionEventSettings</c>), kept only for the
    /// one-time move into the Function App workspace (<c>TenantApp/Migration</c>).
    /// </summary>
    public interface IFunctionEventSettingsRepository
    {
        /// <summary>The trigger events of a function's draft (<paramref name="versionId"/> null) or of one version.</summary>
        Task<FunctionEventSettingsEntity?> GetAsync(
            string tenantId, string functionId, string? versionId, CancellationToken cancellationToken = default);
    }
}
