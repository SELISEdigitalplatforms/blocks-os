using Blocks.Genesis;
using Identifier.DomainService.Shared;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using Workflow.DomainService.Import;

namespace Logic.Worker.Consumers.Workflow
{
    /// <summary>
    /// The workflow import's tenant slug, read as old logic read it (logic's Identifier copy at the cut-off): the project
    /// in the root <c>Tenants</c> collection only when it is stored with <c>IsDisabled: false</c>. A document without the
    /// field is not found, unlike os's project read (<c>IsDisabled != true</c>), so the import behaves as before.
    /// </summary>
    public sealed class ProjectTenantSlugResolver : IWorkflowImportTenantSlugResolver
    {
        private const string TenantCollection = "Tenants";

        private readonly IMongoDatabase _rootDb;

        public ProjectTenantSlugResolver(IDbContextProvider dbContextProvider, IBlocksSecret blocksSecret)
        {
            ArgumentNullException.ThrowIfNull(dbContextProvider);
            ArgumentNullException.ThrowIfNull(blocksSecret);
            _rootDb = dbContextProvider.GetDatabase(blocksSecret.DatabaseConnectionString, blocksSecret.RootDatabaseName);
        }

        public async Task<string?> ResolveAsync(string tenantId)
        {
            if (string.IsNullOrWhiteSpace(tenantId))
            {
                return null;
            }

            var filter = Builders<LogicTenant>.Filter.Eq(t => t.TenantId, tenantId)
                & Builders<LogicTenant>.Filter.Eq(t => t.IsDisabled, false);
            var project = await _rootDb.GetCollection<LogicTenant>(TenantCollection).Find(filter).FirstOrDefaultAsync();
            if (project is null || string.IsNullOrWhiteSpace(project.TenantGroupId))
            {
                return null;
            }

            var blocksGuid = await _rootDb.GetCollection<BlocksGuid>($"{nameof(BlocksGuid)}s")
                .Find(Builders<BlocksGuid>.Filter.Eq(g => g.TenantGroupId, project.TenantGroupId)).FirstOrDefaultAsync();
            if (blocksGuid is null || string.IsNullOrWhiteSpace(blocksGuid.EncodedValue))
            {
                return null;
            }

            return $"{IdentifierHelper.EnvironmentMapper(project.Environment)}{blocksGuid.EncodedValue}";
        }

        /// <summary>The fields of a root <c>Tenants</c> document this read needs.</summary>
        [BsonIgnoreExtraElements]
        private sealed class LogicTenant
        {
            [BsonId]
            public string? Id { get; set; }

            public string? TenantId { get; set; }

            public string? TenantGroupId { get; set; }

            public string? Environment { get; set; }

            public bool IsDisabled { get; set; }
        }
    }
}
