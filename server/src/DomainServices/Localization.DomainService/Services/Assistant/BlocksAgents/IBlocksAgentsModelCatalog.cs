namespace Localization.DomainService.Services
{
    /// <summary>Reads the Blocks Agents model catalogue (read only).</summary>
    public interface IBlocksAgentsModelCatalog
    {
        /// <summary>
        /// The catalogue entry <paramref name="modelId"/> from <c>BlocksLLMModelConfigs</c> in the database of
        /// <paramref name="catalogTenantId"/>, with <c>ApiBase</c> and <c>ApiKey</c> decoded; null when there is none.
        /// A database failure is thrown.
        /// </summary>
        Task<BlocksAgentModel?> FindAsync(string catalogTenantId, string modelId, CancellationToken cancellationToken);

        /// <summary>
        /// The entries among <paramref name="modelIds"/> that exist, in one query, with only <c>Id</c>, <c>ModelName</c>
        /// and <c>ModelNameLabel</c> read (no endpoint, key or version). In no particular order. A database failure is thrown.
        /// </summary>
        Task<IReadOnlyList<BlocksAgentModel>> FindNamesAsync(string catalogTenantId, IReadOnlyCollection<string> modelIds,
            CancellationToken cancellationToken);
    }
}
