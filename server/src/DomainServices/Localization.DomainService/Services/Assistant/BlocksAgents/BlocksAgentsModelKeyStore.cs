using Blocks.Genesis;
using Blocks.Secrets;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Localization.DomainService.Services
{
    /// <summary>
    /// <see cref="IBlocksAgentsModelKeyStore"/>, ported from Blocks Studio's <c>ModelSecretStore</c>: the key records
    /// live in <c>SecretStore.Secrets</c> on the deployment connection (<see cref="IBlocksSecret.DatabaseConnectionString"/>),
    /// not the calling tenant's, so <see cref="ISecretService"/> is not used; only the vault read is shared
    /// (<see cref="ISecretValueStore"/>). The database and secret services are taken from the container on first use: the vault
    /// store connects when it is built, and a host without a vault must still build the assistant (it then falls back
    /// to Azure for that call).
    /// </summary>
    public sealed class BlocksAgentsModelKeyStore : IBlocksAgentsModelKeyStore
    {
        private static readonly HashSet<string> _applicationTypes = new(StringComparer.Ordinal) { SecretTypes.Service, SecretTypes.Both };

        private readonly IServiceProvider _services;

        public BlocksAgentsModelKeyStore(IServiceProvider services)
        {
            _services = services;
        }

        /// <summary>The key record name of a model, as blocks-agents writes it.</summary>
        public static string RecordName(string modelId) => SecretName.Normalize($"blocks-agents.model.{modelId}.api-key");

        public async Task<ModelKeyLookup> FindKeyAsync(string modelId, string projectId, string catalogTenantId, string inlineKey,
            CancellationToken cancellationToken)
        {
            var name = RecordName(modelId);
            var secrets = Secrets();

            if (!string.IsNullOrEmpty(projectId) && !string.Equals(projectId, catalogTenantId, StringComparison.Ordinal))
            {
                var own = await FindRecordAsync(secrets, projectId, name, cancellationToken).ConfigureAwait(false);
                if (own != null && !string.Equals(StringField(own, "Status"), SecretStatuses.Deleted, StringComparison.Ordinal))
                    return await UsableKeyAsync(own, cancellationToken).ConfigureAwait(false);
            }

            var shared = await FindRecordAsync(secrets, catalogTenantId, name, cancellationToken).ConfigureAwait(false);
            if (shared != null)
                return await UsableKeyAsync(shared, cancellationToken).ConfigureAwait(false);

            return string.IsNullOrEmpty(inlineKey)
                ? ModelKeyLookup.Failed(TranslationModelCauses.NoKey)
                : ModelKeyLookup.Found(inlineKey);
        }

        private IMongoCollection<BsonDocument> Secrets()
        {
            var blocksSecret = _services.GetRequiredService<IBlocksSecret>();
            return _services.GetRequiredService<IDbContextProvider>().GetDatabase(blocksSecret.DatabaseConnectionString, SecretCollections.DatabaseName)
                .GetCollection<BsonDocument>(SecretCollections.Secrets);
        }

        /// <summary>The owner's newest record of that name (<c>LastUpdatedDate</c>, then <c>_id</c>, descending).</summary>
        private static async Task<BsonDocument?> FindRecordAsync(IMongoCollection<BsonDocument> secrets, string ownerTenantId, string nameLower,
            CancellationToken cancellationToken)
        {
            var filter = Builders<BsonDocument>.Filter.Eq("TenantId", ownerTenantId)
                & Builders<BsonDocument>.Filter.Eq("NameLower", nameLower);
            var sort = Builders<BsonDocument>.Sort.Descending("LastUpdatedDate").Descending("_id");
            return await secrets.Find(filter).Sort(sort).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// A deciding record must be active, of an application type and hold a vault value; otherwise the lookup fails
        /// and never falls through to the inline key.
        /// </summary>
        private async Task<ModelKeyLookup> UsableKeyAsync(BsonDocument record, CancellationToken cancellationToken)
        {
            if (!string.Equals(StringField(record, "Status"), SecretStatuses.Active, StringComparison.Ordinal)
                || !_applicationTypes.Contains(StringField(record, "Type")))
                return ModelKeyLookup.Failed(TranslationModelCauses.KeyRecordUnusable);

            var vault = _services.GetRequiredService<ISecretValueStore>();
            var value = await vault.GetAsync(record["_id"].ToString()!, cancellationToken).ConfigureAwait(false);
            return string.IsNullOrEmpty(value)
                ? ModelKeyLookup.Failed(TranslationModelCauses.KeyRecordUnusable)
                : ModelKeyLookup.Found(value);
        }

        private static string StringField(BsonDocument record, string name) =>
            record.TryGetValue(name, out var value) && value.IsString ? value.AsString : string.Empty;
    }
}
