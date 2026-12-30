namespace Localization.DomainService.Services
{
    /// <summary>Finds a Blocks Agents model's API key in the shared secret store.</summary>
    public interface IBlocksAgentsModelKeyStore
    {
        /// <summary>
        /// The key of <paramref name="modelId"/>: the project's own usable record, else the catalogue tenant's record,
        /// else <paramref name="inlineKey"/> when neither record exists. A failure is returned as a cause
        /// (<c>no_key</c>, <c>key_record_unusable</c>); a database or vault failure is thrown.
        /// </summary>
        Task<ModelKeyLookup> FindKeyAsync(string modelId, string projectId, string catalogTenantId, string inlineKey,
            CancellationToken cancellationToken);
    }

    /// <summary>
    /// The outcome of a key lookup: the key, or the cause it failed. Deliberately not a record, so no generated
    /// <c>ToString</c> can put the key in a log.
    /// </summary>
    public sealed class ModelKeyLookup
    {
        private ModelKeyLookup(string? key, string? cause)
        {
            Key = key;
            Cause = cause;
        }

        public string? Key { get; }
        public string? Cause { get; }

        public static ModelKeyLookup Found(string key) => new(key, null);
        public static ModelKeyLookup Failed(string cause) => new(null, cause);
    }
}
