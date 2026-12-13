using Blocks.Genesis;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using System.Text;

namespace Localization.DomainService.Services
{
    /// <summary>
    /// <see cref="IBlocksAgentsModelCatalog"/> over <c>BlocksLLMModelConfigs</c>, as Blocks Studio's
    /// <c>LLMModelConfigRepository</c> reads system models: by <c>_id</c>, first match, decoded right after the read.
    /// The database provider is taken from the container on first use, so a host without one still builds the
    /// assistant (each call then falls back to Azure).
    /// </summary>
    public sealed class BlocksAgentsModelCatalog : IBlocksAgentsModelCatalog
    {
        public const string CollectionName = "BlocksLLMModelConfigs";

        private readonly IServiceProvider _services;

        public BlocksAgentsModelCatalog(IServiceProvider services)
        {
            _services = services;
        }

        public async Task<BlocksAgentModel?> FindAsync(string catalogTenantId, string modelId, CancellationToken cancellationToken)
        {
            var collection = _services.GetRequiredService<IDbContextProvider>().GetCollection<BlocksAgentModel>(catalogTenantId, CollectionName);
            var model = await collection.Find(Builders<BlocksAgentModel>.Filter.Eq(m => m.Id, modelId))
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (model == null)
                return null;

            model.ApiBase = DecodeBase64IfNeeded(model.ApiBase);
            model.ApiKeyInline = DecodeBase64IfNeeded(model.ApiKeyInline);
            return model;
        }

        public async Task<IReadOnlyList<BlocksAgentModel>> FindNamesAsync(string catalogTenantId, IReadOnlyCollection<string> modelIds,
            CancellationToken cancellationToken)
        {
            var collection = _services.GetRequiredService<IDbContextProvider>().GetCollection<BlocksAgentModel>(catalogTenantId, CollectionName);
            var names = Builders<BlocksAgentModel>.Projection
                .Include(m => m.Id)
                .Include(m => m.ModelName)
                .Include(m => m.ModelNameLabel);
            return await collection.Find(Builders<BlocksAgentModel>.Filter.In(m => m.Id, modelIds))
                .Project<BlocksAgentModel>(names)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Blocks Studio's (and blocks-agents') rule: the UTF-8 text of a base64 value, or the value unchanged when it
        /// is empty, not base64, or decodes to text holding the replacement character U+FFFD.
        /// </summary>
        public static string DecodeBase64IfNeeded(string? value)
        {
            if (string.IsNullOrEmpty(value))
                return value ?? string.Empty;

            try
            {
                var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(value));
                return decoded.Contains('�') ? value : decoded;
            }
            catch (FormatException)
            {
                return value;
            }
        }
    }
}
