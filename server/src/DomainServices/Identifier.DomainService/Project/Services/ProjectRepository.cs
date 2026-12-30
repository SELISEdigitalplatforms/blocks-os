using Blocks.Genesis;
using Identifier.DomainService.Dtos;
using Identifier.DomainService.Entities;
using Identifier.DomainService.Shared;
using Identifier.DomainService.Shared.Entities;
using Identifier.DomainService.Shared.Services;
using Microsoft.Extensions.Configuration;
using MongoDB.Bson;
using MongoDB.Driver;
using Pipelines.Sockets.Unofficial.Arenas;
using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Blocks.Genesis.Entities.Os;
using Blocks.DataAccess;

namespace Identifier.DomainService.Projects
{
    public class ProjectRepository : IProjectRepository
    {
        private readonly IDbContextProvider _dbContextProvider;
        private readonly IBlocksSecret _blocksSecret;
        private readonly IConfiguration _configuration;
        private readonly IEncodingService _urlEncodingService;
        private readonly IMongoDatabase _clientDb;
        private readonly IDataGatewayRootProvisioner _dataGatewayRoot;
        private readonly IBlocksDataAccess _dataAccess;
        private readonly IStorageConfigurationSeedCopier _storageSeedCopier;
        private readonly IMailConfigurationSeedCopier _mailSeedCopier;
        private readonly ITenantDbConnectionProtector _connectionProtector;

        private const string _projectStatusTraceCollectionName = "ProjectStatusTracers";
        private const string _legacyDefaultUserRoleSlug = "user";
        private const string _cloudUserRoleSlug = "clouduser";
        // Mongo field name; must match the stored documents exactly.
        private const string LastUpdatedDateField = "LastUpdatedDate";

        [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "DI constructor: each parameter is an injected dependency.")]
        public ProjectRepository(IDbContextProvider dbContextProvider,
                                 IConfiguration configuration,
                                 IBlocksSecret blocksSecret,
                                 IEncodingService urlEncodingService,
                                 IDataGatewayRootProvisioner dataGatewayRoot,
                                 IBlocksDataAccess dataAccess,
                                 IStorageConfigurationSeedCopier storageSeedCopier,
                                 IMailConfigurationSeedCopier mailSeedCopier,
                                 ITenantDbConnectionProtector connectionProtector)
        {
            _dataAccess = dataAccess;
            _connectionProtector = connectionProtector;
            _storageSeedCopier = storageSeedCopier;
            _mailSeedCopier = mailSeedCopier;
            _dbContextProvider = dbContextProvider;
            _blocksSecret = blocksSecret;
            _configuration = configuration;
            _urlEncodingService = urlEncodingService;
            _dataGatewayRoot = dataGatewayRoot;
            // Registry, memberships, assets, and provisioning metadata have one owner:
            // main/root. Never bind this singleton to the first caller's tenant.
            _clientDb = _dbContextProvider.GetDatabase(_blocksSecret.DatabaseConnectionString, _blocksSecret.RootDatabaseName);
        }

        // Genesis resolves this collection from the caller's tenant database when it maps an
        // external token's claims, so it must never be served from the impersonated root db.
        private IMongoCollection<ThirdPartyJWTClaims> ResolveThirdPartyJWTClaimsCollection()
        {
            var tenantId = BlocksContext.GetContext()?.TenantId;

            if (string.IsNullOrWhiteSpace(tenantId))
            {
                throw new InvalidOperationException("Tenant ID is missing in the current context.");
            }

            return _dbContextProvider
                .GetDatabase(tenantId)
                .GetCollection<ThirdPartyJWTClaims>(IdentifierConstants.ThirdPartyJWTClaimsCollectionName);
        }

        public async Task<Tenant> GetByIdAsync(string itemId)
        {
            var collection = _clientDb.GetCollection<Tenant>(IdentifierConstants.TenantCollectionName);

            var filter = Builders<Tenant>.Filter.Eq(mc => mc.ItemId, itemId);
            return await collection.Find(filter).FirstOrDefaultAsync();
        }

        // Live environments only. Deleting an environment just disables its row, so a group keeps
        // it, and adding that environment back inserts a second row under the same TenantId.
        // Ne(true) rather than Eq(false): a row without the flag is live, which is how Genesis reads it.
        public async Task<List<Tenant>> GetByGroupIdAsync(string tenantGroupId)
        {
            var collection = _clientDb.GetCollection<Tenant>(IdentifierConstants.TenantCollectionName);

            var filter = Builders<Tenant>.Filter.Eq(mc => mc.TenantGroupId, tenantGroupId)
                       & Builders<Tenant>.Filter.Ne(mc => mc.IsDisabled, true);
            return await collection.Find(filter).ToListAsync();
        }

        public async Task<Tenant> GetByDomainAsync(string name)
        {
            var collection = _clientDb.GetCollection<Tenant>(IdentifierConstants.TenantCollectionName);
            var listDomain = new List<string> { name };
            var filter = Builders<Tenant>.Filter.ElemMatch(x => x.Applications, app => listDomain.Contains(app.Domain))
                       & Builders<Tenant>.Filter.Ne(mc => mc.IsDisabled, true);
            return await collection.Find(filter).FirstOrDefaultAsync();
        }

        public async Task<bool> IsCustomDomainVerifiedByAnotherProjectAsync(string normalizedDomain, string tenantId)
        {
            if (IdentifierHelper.ResolveDomainType(normalizedDomain) != DomainType.Custom)
            {
                return false;
            }

            var collection = _clientDb.GetCollection<Tenant>(IdentifierConstants.TenantCollectionName);

            // Domains are stored as "x", "http://x" or "https://x", with or without a trailing
            // slash and in any case, so the match covers every form. Live projects only: disabling
            // a project takes its hosts off the proxy, nothing turns a project back on, and
            // GetByDomainAsync no longer routes to it, so its domains are free to reuse.
            // Ne(true) rather than Eq(false): a row without the flag is live, which is how Genesis reads it.
            var pattern = new BsonRegularExpression($"^(https?://)?{Regex.Escape(normalizedDomain)}/?$", "i");
            // The stored type is checked too: a deployment's own hosts can sit outside the platform
            // domains above. Rows saved before the type existed are Unspecified and still count.
            var application = Builders<Applications>.Filter;
            var verifiedCustomDomain = application.Regex(a => a.Domain, pattern)
                       & application.Eq(a => a.IsDomainVerified, true)
                       & application.Nin(a => a.DomainType, [DomainType.PlatformDefault, DomainType.PlatformSubdomain]);
            var filter = Builders<Tenant>.Filter.ElemMatch(x => x.Applications, verifiedCustomDomain)
                       & Builders<Tenant>.Filter.Ne(x => x.TenantId, tenantId)
                       & Builders<Tenant>.Filter.Ne(x => x.IsDisabled, true);

            return await collection.Find(filter).AnyAsync();
        }

        public async Task InsertProjectAsync(Tenant project)
        {
            var collection = _clientDb.GetCollection<Tenant>(IdentifierConstants.TenantCollectionName);

            await collection.InsertOneAsync(ToStored(project));
        }

        public async Task UpdateTenantAssetAsync(TenantAsset asset)
        {
            var collection = _clientDb.GetCollection<TenantAsset>(IdentifierConstants.TenantAssetCollectionName);
            await collection.InsertOneAsync(asset);
        }

        public async Task<(TenantAsset? assets, long totalCount)> GetTenantAssetAsync(GetAssetRequest request)
        {
            var sharedProjects = await GetProjectPeoplesAsync(request.TenantGroupId);
            if (sharedProjects == null || sharedProjects.Count == 0)
            {
                return (null, 0);
            }

            var collection = _clientDb.GetCollection<TenantAsset>(IdentifierConstants.TenantAssetCollectionName);
            var documentFilter = Builders<TenantAsset>.Filter.Eq(mc => mc.TenantGroupId, request.TenantGroupId);
            var tenantAsset = await collection.Find(documentFilter).FirstOrDefaultAsync();

            if (tenantAsset == null)
                return (null, 0);

            // Deleted repositories are archived rather than removed, so every read hides them.
            var filteredResources = tenantAsset.Resources?.Where(r => !r.IsArchived)
                                    ?? Enumerable.Empty<Resource>();

            if (request.Filter != null)
            {
                // One search box on the repositories page covers both columns, so Search matches
                // either field. Name and Link stay available as individual column filters.
                if (!string.IsNullOrWhiteSpace(request.Filter.Search))
                {
                    var search = request.Filter.Search.Trim();
                    filteredResources = filteredResources.Where(r =>
                        (r.Name != null && r.Name.Contains(search, StringComparison.OrdinalIgnoreCase)) ||
                        (r.Link != null && r.Link.Contains(search, StringComparison.OrdinalIgnoreCase)));
                }

                if (!string.IsNullOrWhiteSpace(request.Filter.Name))
                {
                    filteredResources = filteredResources.Where(r =>
                        r.Name != null && r.Name.Contains(request.Filter.Name.Trim(), StringComparison.OrdinalIgnoreCase));
                }

                if (!string.IsNullOrWhiteSpace(request.Filter.Link))
                {
                    filteredResources = filteredResources.Where(r =>
                        r.Link != null && r.Link.Contains(request.Filter.Link.Trim(), StringComparison.OrdinalIgnoreCase));
                }
            }

            var totalCount = filteredResources.Count();

            var pagedResources = filteredResources
                .Skip(request.PageSize * request.Page)
                .Take(request.PageSize)
                .ToList();

            tenantAsset.Resources = pagedResources;
            return (tenantAsset, totalCount);
        }

        // GetTenantAssetAsync pages Resources down to the requested window before it returns,
        // so it must never feed a write: saving that document back drops every resource outside
        // the page. Mutations read the whole document through here instead.
        public async Task<TenantAsset?> GetTenantAssetByGroupIdAsync(string tenantGroupId)
        {
            var collection = _clientDb.GetCollection<TenantAsset>(IdentifierConstants.TenantAssetCollectionName);
            var filter = Builders<TenantAsset>.Filter.Eq(mc => mc.TenantGroupId, tenantGroupId);

            return await collection.Find(filter).FirstOrDefaultAsync();
        }

        public async Task UpdateProjectAsync(Tenant project)
        {
            var collection = _clientDb.GetCollection<Tenant>(IdentifierConstants.TenantCollectionName);
            var filter = Builders<Tenant>.Filter.Eq(mc => mc.ItemId, project.ItemId);

            await collection.ReplaceOneAsync(filter, ToStored(project));
        }

        /// <summary>
        /// The tenant as it must be stored (see <see cref="TenantStoredForm"/>): a plain connection string from a cached
        /// tenant is never written back when a key is configured. The caller's object is not changed (it may be the
        /// cached instance, which must stay plain).
        /// </summary>
        private Tenant ToStored(Tenant project) => _connectionProtector.ToStoredCopy(project);

        /// <summary>Opens the project's own database; the stored connection string may be encrypted.</summary>
        private IMongoDatabase OpenProjectDatabase(Tenant project) =>
            _dbContextProvider.GetDatabase(_connectionProtector.Decrypt(project.TenantId, project.DbConnectionString), project.DBName);

        // Provisioning owns this one field. Setting it alone, rather than replacing the document
        // with the copy the worker was handed at creation, keeps whatever changed on the tenant
        // while provisioning ran, such as the host of a repository added in the meantime.
        public async Task SetPublicCertificatePathAsync(string itemId, string publicCertificatePath)
        {
            var collection = _clientDb.GetCollection<Tenant>(IdentifierConstants.TenantCollectionName);

            await collection.UpdateOneAsync(
                Builders<Tenant>.Filter.Eq(mc => mc.ItemId, itemId),
                Builders<Tenant>.Update.Set(mc => mc.JwtTokenParameters.PublicCertificatePath, publicCertificatePath));
        }

        // ProjectPeople.IsCreator is the single source of truth for project ownership — see
        // docs/specs/transfer-ownership-createdby-decoupling.md. Project.CreatedBy is a
        // creation-time audit stamp only and must not be read here.
        private async Task<List<string>> GetOwnedTenantIdsAsync(string? userId)
        {
            var projectPeopleCollection = _clientDb.GetCollection<ProjectPeople>(IdentifierConstants.ProjectPeopleCollectionName);
            var filter = Builders<ProjectPeople>.Filter.Eq(p => p.UserId, userId) &
                         Builders<ProjectPeople>.Filter.Eq(p => p.IsCreator, true);

            return await projectPeopleCollection.Find(filter).Project(p => p.TenantId).ToListAsync();
        }

        public async Task<ProjectPeople?> GetGroupOwnerAsync(string tenantGroupId)
        {
            if (string.IsNullOrWhiteSpace(tenantGroupId)) return null;

            var tenantIds = await GetProjectIdsByGroupId(tenantGroupId);
            if (tenantIds.Count == 0) return null;

            var projectPeopleCollection = _clientDb.GetCollection<ProjectPeople>(IdentifierConstants.ProjectPeopleCollectionName);
            var filter = Builders<ProjectPeople>.Filter.In(p => p.TenantId, tenantIds) &
                         Builders<ProjectPeople>.Filter.Eq(p => p.IsCreator, true);

            return await projectPeopleCollection.Find(filter).FirstOrDefaultAsync();
        }

        public async Task<string?> GetUserEmailAsync(string? userId)
        {
            if (string.IsNullOrWhiteSpace(userId)) return null;

            var user = await _clientDb.GetCollection<BsonDocument>("Users")
                .Find(Builders<BsonDocument>.Filter.Eq("_id", userId))
                .Project(Builders<BsonDocument>.Projection.Include("Email").Include("UserName"))
                .FirstOrDefaultAsync();
            if (user is null) return null;

            static string? Text(BsonDocument doc, string name) =>
                doc.TryGetValue(name, out var value) && value.IsString && !string.IsNullOrWhiteSpace(value.AsString) ? value.AsString.Trim() : null;
            var email = Text(user, "Email");
            if (email is not null) return email;
            var userName = Text(user, "UserName");
            return userName is not null && userName.Contains('@', StringComparison.Ordinal) ? userName : null;
        }

        public async Task<string?> GetOwnerUserIdAsync(string tenantId)
        {
            var projectPeopleCollection = _clientDb.GetCollection<ProjectPeople>(IdentifierConstants.ProjectPeopleCollectionName);
            var filter = Builders<ProjectPeople>.Filter.Eq(p => p.TenantId, tenantId) &
                         Builders<ProjectPeople>.Filter.Eq(p => p.IsCreator, true);

            var owner = await projectPeopleCollection.Find(filter).FirstOrDefaultAsync();
            return owner?.UserId;
        }

        public async Task<List<GroupedProjectsDto>> GetAllByLastModifiedDateAsync(GetProjectsRequest request)
        {
            var collection = _clientDb.GetCollection<Project>(IdentifierConstants.TenantCollectionName);
            var ownedTenantIds = await GetOwnedTenantIdsAsync(BlocksContext.GetContext()?.UserId);

            var filter = !string.IsNullOrEmpty(request.TenantGroupId) ?

                          Builders<Project>.Filter.And(Builders<Project>.Filter.In(mc => mc.TenantId, ownedTenantIds),
                                                       Builders<Project>.Filter.Eq(mc => mc.IsDisabled, false),
                                                       Builders<Project>.Filter.Eq(mc => mc.TenantGroupId, request.TenantGroupId)) :

                          Builders<Project>.Filter.And(Builders<Project>.Filter.In(mc => mc.TenantId, ownedTenantIds),
                                                       Builders<Project>.Filter.Eq(mc => mc.IsDisabled, false));

            var option = new FindOptions<Project>
            {
                Skip = request.PageSize * request.Page,
                Limit = request.PageSize,
                Sort = Builders<Project>.Sort.Descending(doc => doc.LastUpdatedBy)
            };

            using var cursor = await collection.FindAsync(filter, option);
            var selfProjects = await cursor.ToListAsync();
            var selfGroupedProjectsTasks = selfProjects.GroupBy(p => p.TenantGroupId ?? string.Empty)
                                               .Select(g => new GroupedProjectsDto
                                               {
                                                   TenantGroupId = g.Key,
                                                   Projects = g.OrderByDescending(p => p.LastUpdatedBy).ToList(),
                                                   IsShared = false,
                                                   NonSharedProject = []
                                               }).ToList();


            var sharedProjects = await GetSharedProjectsAsync(request.TenantGroupId);

            // One read for every shared tenant rather than one per group: the console renders
            // the whole list at once, so an N+1 here is an N+1 on every console load.
            var sharedPolicies = await GetAccessPoliciesByTenantAsync(
                BlocksContext.GetContext()?.UserId, [.. sharedProjects.Select(p => p.TenantId)]);

            var sharedGroupProjects = sharedProjects.GroupBy(p => p.TenantGroupId ?? string.Empty)
                                               .Select(async g => new GroupedProjectsDto
                                               {
                                                   TenantGroupId = g.Key,
                                                   AccessPolicies = [.. g.SelectMany(p =>
                                                           sharedPolicies.TryGetValue(p.TenantId, out var policies) ? policies : [])
                                                       .Distinct(StringComparer.Ordinal)
                                                       .OrderBy(policy => policy, StringComparer.Ordinal)],
                                                   Projects = g.OrderByDescending(p => p.LastUpdatedBy).ToList(),
                                                   IsShared = true,
                                                   NonSharedProject = await GetNosharedProjectsAsync(sharedProjects, g.Key)
                                               }).ToList();

            var groupedSharedProject = (await Task.WhenAll(sharedGroupProjects)).ToList();
            return [.. selfGroupedProjectsTasks, .. groupedSharedProject];
        }

        private async Task<List<Project>> GetNosharedProjectsAsync(List<Project> sharedProjects, string tenantGroupId)
        {
            var projectCollection = _clientDb.GetCollection<Project>(IdentifierConstants.TenantCollectionName);
            var filter = Builders<Project>.Filter.Nin(p => p.TenantId, sharedProjects?.Select(doc => doc?.TenantId)) &
                         Builders<Project>.Filter.Where(p => p.IsDisabled == false) &
                         Builders<Project>.Filter.Where(p => p.TenantGroupId == tenantGroupId);

            using var projectCursor = await projectCollection.FindAsync(filter, new FindOptions<Project>
            {
                Sort = Builders<Project>.Sort.Descending(doc => doc.LastUpdatedBy)
            });

            return await projectCursor.ToListAsync();
        }

        /// <summary>The caller's grants per tenant, for the tenants given.</summary>
        private async Task<Dictionary<string, List<string>>> GetAccessPoliciesByTenantAsync(string? userId, List<string> tenantIds)
        {
            if (string.IsNullOrWhiteSpace(userId) || tenantIds.Count == 0) return [];

            var filter = Builders<ProjectPeople>.Filter.Eq(p => p.UserId, userId) &
                         Builders<ProjectPeople>.Filter.In(p => p.TenantId, tenantIds);

            var rows = await _clientDb.GetCollection<ProjectPeople>(IdentifierConstants.ProjectPeopleCollectionName)
                .Find(filter).ToListAsync();

            return rows
                .GroupBy(row => row.TenantId)
                .ToDictionary(g => g.Key, g => g.SelectMany(row => row.AccessPolicies ?? []).ToList());
        }

        public async Task<List<Project>> GetSharedProjectsAsync(string? tenantGroupId = null)
        {
            var userId = BlocksContext.GetContext()?.UserId;
            var ownedTenantIds = await GetOwnedTenantIdsAsync(userId);

            var projectPeopleCollection = _clientDb.GetCollection<ProjectPeople>(IdentifierConstants.ProjectPeopleCollectionName);

            var projectPeopleFilter = Builders<ProjectPeople>.Filter.And(
                Builders<ProjectPeople>.Filter.Eq(mc => mc.UserId, userId),
                Builders<ProjectPeople>.Filter.Or(
                    Builders<ProjectPeople>.Filter.Eq(mc => mc.IsInvitationConfirmed, true),
                    Builders<ProjectPeople>.Filter.Eq(mc => mc.IsCreator, true)));

            var documentsCursor = await projectPeopleCollection.FindAsync(projectPeopleFilter);
            var documents = await documentsCursor.ToListAsync();

            var projectCollection = _clientDb.GetCollection<Project>(IdentifierConstants.TenantCollectionName);
            var filter = Builders<Project>.Filter.In(p => p.TenantId, documents?.Select(doc => doc?.TenantId)) &
                         Builders<Project>.Filter.Where(p => p.IsDisabled == false) &
                         Builders<Project>.Filter.Nin(p => p.TenantId, ownedTenantIds);

            if (!string.IsNullOrEmpty(tenantGroupId))
            {
                filter &= Builders<Project>.Filter.Eq(p => p.TenantGroupId, tenantGroupId);
            }

            using var projectCursor = await projectCollection.FindAsync(filter, new FindOptions<Project>
            {
                Sort = Builders<Project>.Sort.Descending(doc => doc.LastUpdatedBy)
            });

            return await projectCursor.ToListAsync();
        }

        public async Task<List<Project>> GetProjectPeoplesAsync(string tenantGroupId)
        {
            var projectPeopleCollection = _clientDb.GetCollection<ProjectPeople>(IdentifierConstants.ProjectPeopleCollectionName);

            var projectPeopleFilter = Builders<ProjectPeople>.Filter.And(
                Builders<ProjectPeople>.Filter.Eq(mc => mc.UserId, BlocksContext.GetContext()?.UserId),
                Builders<ProjectPeople>.Filter.Or(
                    Builders<ProjectPeople>.Filter.Eq(mc => mc.IsInvitationConfirmed, true),
                    Builders<ProjectPeople>.Filter.Eq(mc => mc.IsCreator, true)));

            var documentsCursor = await projectPeopleCollection.FindAsync(projectPeopleFilter);
            var documents = await documentsCursor.ToListAsync();

            var projectCollection = _clientDb.GetCollection<Project>(IdentifierConstants.TenantCollectionName);
            var filter = Builders<Project>.Filter.In(p => p.TenantId, documents?.Select(doc => doc?.TenantId)) &
                         Builders<Project>.Filter.Where(p => p.IsDisabled == false);

            filter &= Builders<Project>.Filter.Eq(p => p.TenantGroupId, tenantGroupId);

            using var projectCursor = await projectCollection.FindAsync(filter, new FindOptions<Project>
            {
                Sort = Builders<Project>.Sort.Descending(doc => doc.LastUpdatedBy)
            });

            return await projectCursor.ToListAsync();
        }

        public async Task SaveStatusTracerAsync(ProjectStatusTracer statusTrace)
        {
            var collection = _clientDb.GetCollection<ProjectStatusTracer>(_projectStatusTraceCollectionName);

            var filter = Builders<ProjectStatusTracer>.Filter.Eq(tracer => tracer.ProjectId, statusTrace.ProjectId);
            await collection.ReplaceOneAsync(filter, statusTrace, new ReplaceOptions { IsUpsert = true });
        }

        public async Task<List<ProjectStatusTracer>> GetAllUnfinishedProjectAsync()
        {
            var collection = _clientDb.GetCollection<ProjectStatusTracer>(_projectStatusTraceCollectionName);

            var filter = Builders<ProjectStatusTracer>.Filter.Eq(mc => mc.IsProjectCreationSuccess, false);
            var unfinishedList = await collection.FindAsync(filter);
            return await unfinishedList.ToListAsync();
        }

        public async Task<ProjectStatusTracer?> GetUnfinishedProjectByIdAsync(string itemId)
        {
            var collection = _clientDb.GetCollection<ProjectStatusTracer>(_projectStatusTraceCollectionName);

            var filter = Builders<ProjectStatusTracer>.Filter.Eq(mc => mc.ProjectId, itemId);
            var unfinishedList = await collection.FindAsync(filter);
            return await unfinishedList.FirstOrDefaultAsync();
        }

        public async Task CreateDefaultConfigurationAsync(ProjectStatusTracer statusTracer, Tenant project)
        {
            if (statusTracer.IsDefaultConfigurationCopied && statusTracer.IsSeedSchemaApplied) return;

            var dataBase = OpenProjectDatabase(project);

            if (!statusTracer.IsDefaultConfigurationCopied)
            {
                await InitializeDefaultConfigurationsAsync(dataBase, project);
                statusTracer.IsDefaultConfigurationCopied = true;
            }

            // After the document copy on purpose: CopyDocumentAsync skips any collection that
            // already exists, so creating the seed collections first would stop the copy.
            if (!statusTracer.IsSeedSchemaApplied)
            {
                var seedDb = _dbContextProvider.GetDatabase(_blocksSecret.DatabaseConnectionString, "BlocksConfiguration");
                var result = await SeedSchemaReplicator.ApplyAsync(seedDb, dataBase);
                statusTracer.SeedSchemaErrors = result.Errors;
                statusTracer.IsSeedSchemaApplied = true;
            }
        }

        private async Task InitializeDefaultConfigurationsAsync(IMongoDatabase consumerDb, Tenant project)
        {
            var sourceDatabase = _dbContextProvider.GetDatabase(_blocksSecret.DatabaseConnectionString, "BlocksConfiguration");

            await Task.WhenAll(
                // Safe fields only, no transport or credential (the platform record sends with the root tenant's).
                CopyMailConfigurationsAsync(sourceDatabase, consumerDb, project),
                CopyDocumentAsync(sourceDatabase, consumerDb, "EmailTemplates", project),
                // Settings rows only, no secrets (the platform storage credential is read in the root tenant at use).
                CopyStorageConfigurationsAsync(sourceDatabase, consumerDb, project),
                // Built-in notification configs + MFA config: without them the project's notifications find no config.
                KeyValueSeedCopier.CopyAsync(sourceDatabase, consumerDb, project.CreatedBy),
                // Texts of the built-in push messages (Localization module "notifications"), insert-only.
                NotificationLocalizationSeedCopier.CopyAsync(sourceDatabase, consumerDb, project.TenantId, project.CreatedBy),
                CopyDocumentAsync(sourceDatabase, consumerDb, "BlocksLanguages", project),
                // The remaining localization collections (UilmFiles, BlocksLanguageModules,
                // BlocksLanguageKeys) are deliberately not seeded here. DataCleanupAsync still
                // copies them from BlocksConfiguration on demand.
                CopyDocumentAsync(sourceDatabase, consumerDb, "Roles", project),
                CopyDocumentAsync(sourceDatabase, consumerDb, "Permissions", project),
                // Only the platform (system entity) schemas: the seed's own app schemas stay in the seed.
                CopySystemSchemasAsync(sourceDatabase, consumerDb),
                // Also carries the tenant configuration; TenantConfigurations itself is no longer copied.
                CopyAndCustomizeIdentityConfigurationAsync(sourceDatabase, consumerDb, project),
                // CopyAndCustomizeResourceLimitsAsync(sourceDatabase, consumerDb, project),
                CopyDocumentAsync(sourceDatabase, consumerDb, "LinkBasedActionConfigs", project),
                CopyDocumentAsync(sourceDatabase, consumerDb, "FileDirectories", project),
                CopyDocumentAsync(sourceDatabase, consumerDb, "ObjectItems", project),
                // Data source: default root doc (BlocksRootDb, _id = TenantId) + secret, not a copy of a seed tenant doc.
                _dataGatewayRoot.EnsureAsync(project.TenantId, project.CreatedBy));

        }

        /// <summary>Settings only: the platform storage credential stays in the root tenant and is read there at use.</summary>
        private Task CopyStorageConfigurationsAsync(IMongoDatabase sourceDb, IMongoDatabase targetDb, Tenant project) =>
            _storageSeedCopier.CopyAsync(sourceDb, targetDb, project.TenantId);

        /// <summary>Safe fields only: the platform mail transport and credential stay in the root tenant.</summary>
        private Task CopyMailConfigurationsAsync(IMongoDatabase sourceDb, IMongoDatabase targetDb, Tenant project) =>
            _mailSeedCopier.CopyAsync(sourceDb, targetDb, project.TenantId, project.CreatedBy);

        /// <summary>
        /// Copies the system entity schemas (IAM, OS, Logic, Release, Monitor) of the seed into the project, unchanged:
        /// same _id and CreatedBy "system", as the schema seed script writes them into existing tenants.
        /// Insert-only and safe to re-run: a schema the project already has (same _id) is left as it is.
        /// </summary>
        private static async Task CopySystemSchemasAsync(IMongoDatabase sourceDb, IMongoDatabase targetDb)
        {
            const string collectionName = "SchemaDefinitions";
            var filter = Builders<BsonDocument>.Filter.Eq("IsSystemEntity", true) & Builders<BsonDocument>.Filter.Ne("IsDeleted", true);
            var schemas = await (await sourceDb.GetCollection<BsonDocument>(collectionName).FindAsync(filter)).ToListAsync();
            if (schemas.Count == 0) return;

            try
            {
                await targetDb.GetCollection<BsonDocument>(collectionName)
                    .InsertManyAsync(schemas, new InsertManyOptions { IsOrdered = false });
            }
            catch (MongoBulkWriteException<BsonDocument> ex) when (ex.WriteErrors.All(e => e.Category == ServerErrorCategory.DuplicateKey) && ex.WriteConcernError is null)
            {
                // Already there from an earlier, interrupted run: that is the goal.
            }
        }

        private async Task CopyDocumentAsync(IMongoDatabase sourceDb, IMongoDatabase targetDb, string collectionName, Tenant project)
        {
            var collectionExists = await targetDb.ListCollectionNames(new ListCollectionNamesOptions { Filter = new BsonDocument("name", collectionName) }).AnyAsync();

            if (collectionExists)
            {
                return;
            }

            var sourceCollection = sourceDb.GetCollection<BsonDocument>(collectionName);
            var documents = await (await sourceCollection.FindAsync(_ => true)).ToListAsync();

            var copiedCloudUserRole = false;
            foreach (var document in documents)
            {
                NormalizeCopiedDefaultRole(collectionName, document);
                if (IsCloudUserRole(collectionName, document))
                {
                    if (copiedCloudUserRole)
                    {
                        continue;
                    }

                    copiedCloudUserRole = true;
                }

                document["CreatedBy"] = project.CreatedBy;
                document["LastUpdatedBy"] = project.CreatedBy;
                var targetCollection = targetDb.GetCollection<BsonDocument>(collectionName);
                await targetCollection.InsertOneAsync(document);
            }

        }

        private static void NormalizeCopiedDefaultRole(string collectionName, BsonDocument document)
        {
            if (!collectionName.Equals("Roles", StringComparison.Ordinal))
            {
                return;
            }

            NormalizeLegacyUserRoleValues(document);
        }

        private static void NormalizeLegacyUserRoleValues(BsonDocument document)
        {
            foreach (var element in document.ToList())
            {
                if (IsLegacyUserRoleValue(element.Value))
                {
                    document[element.Name] = _cloudUserRoleSlug;
                    continue;
                }

                if (element.Value is BsonDocument nestedDocument)
                {
                    NormalizeLegacyUserRoleValues(nestedDocument);
                    continue;
                }

                if (element.Value is BsonArray array)
                {
                    NormalizeLegacyUserRoleValues(array);
                }
            }
        }

        private static void NormalizeLegacyUserRoleValues(BsonArray array)
        {
            for (var index = 0; index < array.Count; index++)
            {
                if (IsLegacyUserRoleValue(array[index]))
                {
                    array[index] = _cloudUserRoleSlug;
                    continue;
                }

                if (array[index] is BsonDocument nestedDocument)
                {
                    NormalizeLegacyUserRoleValues(nestedDocument);
                    continue;
                }

                if (array[index] is BsonArray nestedArray)
                {
                    NormalizeLegacyUserRoleValues(nestedArray);
                }
            }
        }

        private static bool IsLegacyUserRoleValue(BsonValue value) =>
            value.IsString
            && value.AsString.Equals(_legacyDefaultUserRoleSlug, StringComparison.OrdinalIgnoreCase);

        private static bool IsCloudUserRole(string collectionName, BsonDocument document)
        {
            if (!collectionName.Equals("Roles", StringComparison.Ordinal))
            {
                return false;
            }

            foreach (var fieldName in new[] { "Slug", "slug", "Fid", "fid", "FId", "FID" })
            {
                if (document.TryGetValue(fieldName, out var value)
                    && value.IsString
                    && value.AsString.Equals(_cloudUserRoleSlug, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private async Task CopyAndCustomizeIdentityConfigurationAsync(IMongoDatabase sourceDb, IMongoDatabase targetDb, Tenant project)
        {
            var sourceCollection = sourceDb.GetCollection<BsonDocument>("IdentityConfigurations");
            var identityConfiguration = await sourceCollection.Find(_ => true).FirstOrDefaultAsync();
            var userId = BlocksContext.GetContext()?.UserId;

            if (identityConfiguration != null)
            {

                var collectionExists = await targetDb.ListCollectionNames(new ListCollectionNamesOptions { Filter = new BsonDocument("name", "IdentityConfigurations") }).AnyAsync();

                if (collectionExists)
                {
                    await targetDb.DropCollectionAsync("IdentityConfigurations");
                }

                identityConfiguration["AccountActionBaseUrl"] = $"{project.Applications.FirstOrDefault().Domain}";
                identityConfiguration["CreatedBy"] = userId;
                identityConfiguration["LastUpdatedBy"] = userId;

                // Since the collection cut, blocks-iam reads the tenant configuration from this document. It is
                // the project's only copy: the seed's TenantConfigurations collection is not copied.
                var seedTenantConfiguration = await sourceDb.GetCollection<BsonDocument>(TenantConfigurationEmbedding.LegacyCollection)
                    .Find(FilterDefinition<BsonDocument>.Empty).FirstOrDefaultAsync();
                TenantConfigurationEmbedding.Apply(identityConfiguration, seedTenantConfiguration, project.CreatedBy);

                var targetCollection = targetDb.GetCollection<BsonDocument>("IdentityConfigurations");
                await targetCollection.InsertOneAsync(identityConfiguration);
            }
        }

        private async Task CopyAndCustomizeResourceLimitsAsync(IMongoDatabase sourceDb, IMongoDatabase targetDb, Tenant project)
        {
            var sourceCollection = sourceDb.GetCollection<BsonDocument>("ResourceLimits");
            var resourceLimits = await (await sourceCollection.FindAsync(_ => true)).ToListAsync();
            var userId = BlocksContext.GetContext()?.UserId;

            foreach (var resourceLimit in resourceLimits)
            {
                resourceLimit["CreatedBy"] = userId;
                resourceLimit["LastUpdatedBy"] = userId;
                resourceLimit["CreatedDate"] = DateTime.UtcNow;
                resourceLimit[LastUpdatedDateField] = DateTime.UtcNow;
                resourceLimit["Language"] = "en-US";
                resourceLimit["TenantId"] = project.TenantId;
                resourceLimit["Lifetime"] = DateTime.UtcNow.AddMonths(1);
                resourceLimit["Language"] = "en-US";

                var targetCollection = targetDb.GetCollection<BsonDocument>("ResourceLimits");
                await targetCollection.InsertOneAsync(resourceLimit);
            }
        }


        public async Task SaveRepoInfoAsync(Tenant project, List<Resource>? resources)
        {
            // This runs alongside tenant insertion, so the registry may not contain it yet.
            var targetDb = OpenProjectDatabase(project);
            var tenantSlug = await _urlEncodingService.EncodeToBase26Async(project.TenantGroupId, project.TenantGroupId, 5);

            List<BsonDocument> documents = [];
            foreach (var resource in resources ?? [])
            {
                var repoSlug = await _urlEncodingService.EncodeToBase26Async(resource.ResourceId, project.TenantGroupId, 5);
                documents.Add(GetRepoObject(resource, project, tenantSlug, repoSlug));
            }

            if (documents.Count > 0)
            {
                var applicationDomain = project.Applications.FirstOrDefault()?.Domain;
                if (applicationDomain != null)
                {
                    documents[0]["DefaultDeploymentUrl"] = applicationDomain;
                }
                var targetCollection = targetDb.GetCollection<BsonDocument>("Repos");
                await targetCollection.InsertManyAsync(documents);
            }
        }

        // Brings every live environment of the group in line with the group's entry for a
        // repository: an environment with no row for it gets one, and rows that are there get the
        // current name and link and are un-archived. A restore cannot assume a row exists to revive:
        // a new environment inherits only the repositories that are live, so one created while the
        // repository was deleted never got a row. Safe to repeat — a second call writes nothing, and
        // one that follows a partial failure fills the gap. Every environment is attempted even when
        // one fails; the failures are thrown together at the end. Returns the rows inserted or changed.
        public async Task<long> SyncRepoResourceAsync(AddAssetRequest request)
        {
            var resource = request.Resource;
            var projects = await GetByGroupIdAsync(request.TenantGroupId);
            var tenantSlug = await _urlEncodingService.EncodeToBase26Async(request.TenantGroupId, request.TenantGroupId, 5);
            var repoSlug = await _urlEncodingService.EncodeToBase26Async(resource.ResourceId, request.TenantGroupId, 5);

            long written = 0;
            var failures = new List<Exception>();

            // One pass per tenant database. GetDatabase resolves by TenantId, so two live rows under
            // one TenantId (an environment registered twice) share a database and must not insert twice.
            foreach (var project in projects.DistinctBy(p => p.TenantId))
            {
                try
                {
                    written += await SyncProjectRepoAsync(project, resource, tenantSlug, repoSlug);
                }
                catch (Exception ex)
                {
                    failures.Add(new InvalidOperationException(
                        $"Repository {resource.ResourceId} could not be written to the {project.Environment} environment ({project.TenantId}).", ex));
                }
            }

            if (failures.Count > 0)
            {
                throw new AggregateException(
                    $"Repository {resource.ResourceId} is missing from {failures.Count} environment(s) of group {request.TenantGroupId}; adding it again retries them.",
                    failures);
            }

            return written;
        }

        private async Task<long> SyncProjectRepoAsync(Tenant project, Resource resource, string tenantSlug, string repoSlug)
        {
            var repos = _dbContextProvider.GetDatabase(project.TenantId).GetCollection<BsonDocument>("Repos");
            var sameRepository = Builders<BsonDocument>.Filter.Eq("SourceRepoId", resource.ResourceId);

            // blocks-release reads an environment's repositories by ProjectId, so only a row under
            // this environment's TenantId counts as the environment having the repository.
            var hasRow = await repos
                .Find(sameRepository & Builders<BsonDocument>.Filter.Eq("ProjectId", project.TenantId))
                .AnyAsync();

            if (!hasRow)
            {
                await repos.InsertOneAsync(GetRepoObject(resource, project, tenantSlug, repoSlug));
                return 1;
            }

            // Only rows that differ, so a repeat call leaves them — and their LastUpdatedDate — alone.
            // UpdateMany because a database can hold more than one row per SourceRepoId. The
            // deployment url is derived from the id, not the name, so a rename leaves it standing.
            var stale = sameRepository & Builders<BsonDocument>.Filter.Or(
                Builders<BsonDocument>.Filter.Ne("RepoName", resource.Name),
                Builders<BsonDocument>.Filter.Ne("RepoUrl", resource.Link),
                Builders<BsonDocument>.Filter.Ne("IsArchived", false));
            var update = Builders<BsonDocument>.Update
                .Set("RepoName", resource.Name)
                .Set("RepoUrl", resource.Link)
                .Set("IsArchived", false)
                .Set(LastUpdatedDateField, DateTime.UtcNow)
                .Set("LastUpdatedBy", BlocksContext.GetContext()?.UserId ?? string.Empty);

            var result = await repos.UpdateManyAsync(stale, update);
            return result.ModifiedCount;
        }

        // Deleting a repository archives it rather than dropping the row, so the tenant copies are
        // flagged the same way the group's asset entry is. Restoring goes back through
        // SyncRepoResourceAsync, which clears the flag again.
        public async Task ArchiveRepoResourceAsync(DeleteAssetRequest request)
        {
            var update = Builders<BsonDocument>.Update
                .Set("IsArchived", true)
                .Set(LastUpdatedDateField, DateTime.UtcNow)
                .Set("LastUpdatedBy", BlocksContext.GetContext()?.UserId ?? string.Empty);

            await UpdateGroupReposAsync(request.TenantGroupId, request.ResourceId, update);
        }

        private async Task UpdateGroupReposAsync(string tenantGroupId, string resourceId, UpdateDefinition<BsonDocument> update)
        {
            var projects = await GetByGroupIdAsync(tenantGroupId);
            var filter = Builders<BsonDocument>.Filter.Eq("SourceRepoId", resourceId);

            foreach (var project in projects)
            {
                var targetedDb = _dbContextProvider.GetDatabase(project.TenantId);
                var reposCollection = targetedDb.GetCollection<BsonDocument>("Repos");
                await reposCollection.UpdateManyAsync(filter, update);
            }
        }

        private BsonDocument GetRepoObject(Resource resource, Tenant project, string tenantSlug, string repoSlug)
        {
            string deployDomain = $"https://{IdentifierHelper.EnvironmentMapper(project.Environment)}{tenantSlug}-{repoSlug}{_configuration["KbtclIdentifier"]}";

            return new BsonDocument
            {
                ["_id"] = Guid.NewGuid().ToString(),
                ["SourceRepoId"] = resource.ResourceId,
                ["RepoName"] = resource.Name,
                ["RepoUrl"] = resource.Link,
                ["IsArchived"] = false,
                ["CreatedDate"] = DateTime.UtcNow,
                [LastUpdatedDateField] = DateTime.UtcNow,
                ["CreatedBy"] = BlocksContext.GetContext()?.UserId ?? string.Empty,
                ["Branch"] = project.Environment == "prod" ? "main" : project.Environment,
                ["ProjectId"] = project.TenantId,
                ["ProjectName"] = project.Name,
                ["DeploymentType"] = "Manual",
                ["DefaultDeploymentUrl"] = deployDomain.ToLower()
            };
        }

        public async Task<long> GetOwnedProjectGroupCountAsync()
        {
            var ownedTenantIds = await GetOwnedTenantIdsAsync(BlocksContext.GetContext()?.UserId);

            var collection = _clientDb.GetCollection<Project>(IdentifierConstants.TenantCollectionName);

            var filter = Builders<Project>.Filter.And(Builders<Project>.Filter.In(mc => mc.TenantId, ownedTenantIds),
                                                      Builders<Project>.Filter.Eq(mc => mc.IsDisabled, false));

            // A project is its group, not each environment in it: one project with dev, stg and
            // prod is one project, which is what the console counts and shows.
            using var cursor = await collection.DistinctAsync(mc => mc.TenantGroupId, filter);
            var groupIds = await cursor.ToListAsync();
            return groupIds.Count(id => !string.IsNullOrEmpty(id));
        }

        public async Task<bool> IsExistingEnviroment(List<string> enviroments, string tenantGroupId)
        {
            var collection = _clientDb.GetCollection<Project>(IdentifierConstants.TenantCollectionName);
            var filter = Builders<Project>.Filter.And(Builders<Project>.Filter.In(mc => mc.Environment, enviroments),
                                                      Builders<Project>.Filter.Eq(mc => mc.TenantGroupId, tenantGroupId),
                                                      Builders<Project>.Filter.Eq(mc => mc.IsDisabled, false));
            var count = await collection.CountDocumentsAsync(filter);
            return count > 0;
        }

        public async Task InsertPeopleAsync(ProjectPeople projectPeople)
        {
            await _clientDb.GetCollection<ProjectPeople>("ProjectPeoples").InsertOneAsync(projectPeople);
        }

        // A renewal changes only the certificate path and the issue date the expiry is counted from.
        public async Task SetRenewedCertificateAsync(string itemId, string publicCertificatePath, DateTime issueDate)
        {
            var collection = _clientDb.GetCollection<Tenant>(IdentifierConstants.TenantCollectionName);

            await collection.UpdateOneAsync(
                Builders<Tenant>.Filter.Eq(mc => mc.ItemId, itemId),
                Builders<Tenant>.Update
                    .Set(mc => mc.JwtTokenParameters.PublicCertificatePath, publicCertificatePath)
                    .Set(mc => mc.JwtTokenParameters.IssueDate, issueDate)
                    .Set(mc => mc.LastUpdatedDate, DateTime.UtcNow));
        }

        public async Task ReplaceTenantCertificateAsync(string key, string value, string? userId)
        {
            var collection = _clientDb.GetCollection<TenantCertificate>("TenantCertificates");
            var now = DateTime.UtcNow;

            var result = await collection.UpdateManyAsync(
                x => x.Key == key,
                Builders<TenantCertificate>.Update
                    .Set(x => x.Value, value)
                    .Set(x => x.LastUpdatedDate, now)
                    .Set(x => x.LastUpdatedBy, userId));

            if (result.MatchedCount == 0)
            {
                await collection.InsertOneAsync(new TenantCertificate
                {
                    ItemId = Guid.NewGuid().ToString(),
                    Key = key,
                    Value = value,
                    CreatedDate = now,
                    LastUpdatedDate = now,
                    CreatedBy = userId,
                    LastUpdatedBy = userId
                });
            }
        }

        public async Task<bool> SaveTenantCertificateAsync(TenantCertificate tenantCertificate)
        {
            await _clientDb.GetCollection<TenantCertificate>("TenantCertificates")
                .ReplaceOneAsync(x => x.ItemId == tenantCertificate.ItemId, tenantCertificate, new ReplaceOptions { IsUpsert = true });

            return true;
        }

        public async Task<Tenant> GetByTenantIdAsync(string tenantId)
        {
            var collection = _clientDb.GetCollection<Tenant>(IdentifierConstants.TenantCollectionName);

            var filter = Builders<Tenant>.Filter.And(Builders<Tenant>.Filter.Eq(mc => mc.TenantId, tenantId),
                                                     Builders<Tenant>.Filter.Ne(mc => mc.IsDisabled, true));

            return await (await collection.FindAsync(filter)).FirstOrDefaultAsync();
        }

        public async Task<List<SsoInfo>> GetSsoInfoAsync()
        {
            var collection = _clientDb.GetCollection<SsoInfo>("SocialLoginCredentials");

            var filter = Builders<SsoInfo>.Filter.Eq(mc => mc.IsDisabled, false);
            return await (await collection.FindAsync(filter)).ToListAsync();
        }

        public async Task SaveTenantAssetAsync(TenantAsset asset)
        {
            var collection = _clientDb.GetCollection<TenantAsset>(IdentifierConstants.TenantAssetCollectionName);
            var filter = Builders<TenantAsset>.Filter.Eq(mc => mc.TenantGroupId, asset.TenantGroupId);
            await collection.ReplaceOneAsync(filter, asset, new ReplaceOptions { IsUpsert = true });
        }

        public async Task<BlocksGuid> GetBlocksGuidAsync(string tenantGroupId)
        {
            var collection = _clientDb.GetCollection<BlocksGuid>($"{nameof(BlocksGuid)}s");
            var filter = Builders<BlocksGuid>.Filter.Eq(mc => mc.TenantGroupId, tenantGroupId);
            return await collection.Find(filter).FirstOrDefaultAsync();
        }

        public async Task<BaseResponse> SaveJWTClaimsAsync(ThirdPartyJWTClaims mapper)
        {
            var collection = ResolveThirdPartyJWTClaimsCollection();
            var filter = Builders<ThirdPartyJWTClaims>.Filter.Eq(m => m.ItemId, mapper.ItemId);

            // The collection is the caller's own tenant DB, so the resolver applies. Upsert = update or insert.
            var editFilter = await _dataAccess.EditFilterAsync(OsSchemas.ThirdPartyJWTClaims, filter, "ProjectRepository.SaveJWTClaimsAsync");
            if (editFilter is null || !await _dataAccess.InsertAllowedAsync(OsSchemas.ThirdPartyJWTClaims, "ProjectRepository.SaveJWTClaimsAsync"))
            {
                return new BaseResponse { IsSuccess = false };
            }

            mapper = await _dataAccess.PrepareUpsertAsync(OsSchemas.ThirdPartyJWTClaims, mapper, collection, editFilter, "ProjectRepository.SaveJWTClaimsAsync");
            await collection.ReplaceOneAsync(editFilter, mapper, new ReplaceOptions { IsUpsert = true });

            return new BaseResponse { IsSuccess = true };
        }

        public async Task<ThirdPartyJWTClaims> GetThirdPartyJWTClaimsForViewAsync()
        {
            var collection = ResolveThirdPartyJWTClaimsCollection();

            // Masked: View column (property) rules clear what the caller may not see.
            var scope = await _dataAccess.ReadAsync(OsSchemas.ThirdPartyJWTClaims, Builders<ThirdPartyJWTClaims>.Filter.Empty, "ProjectRepository.GetThirdPartyJWTClaimsForViewAsync");
            return scope.Granted ? scope.ForView(await scope.Apply(collection).FirstOrDefaultAsync()) : default!;
        }

        public async Task<ThirdPartyJWTClaims> GetThirdPartyJWTClaimsAsync(string itemId)
        {
            var collection = ResolveThirdPartyJWTClaimsCollection();

            var filter = !string.IsNullOrWhiteSpace(itemId) ?
                         Builders<ThirdPartyJWTClaims>.Filter.Eq(mc => mc.ItemId, itemId) :
                         Builders<ThirdPartyJWTClaims>.Filter.Empty;

            // No projection: the claims are edited and saved back as a whole document.
            var scope = await _dataAccess.ReadAsync(OsSchemas.ThirdPartyJWTClaims, filter, "ProjectRepository.GetThirdPartyJWTClaimsAsync", useProjection: false);
            return scope.Granted ? await scope.Apply(collection).FirstOrDefaultAsync() : default!;
        }

        // Providers live in the root database beside Tenants, not in the tenant's own database:
        // Genesis reads them on the authentication path, before any tenant database is opened.
        private IMongoCollection<ThirdPartyJwtProvider> ResolveThirdPartyJwtProviderCollection() =>
            _clientDb.GetCollection<ThirdPartyJwtProvider>(IdentifierConstants.JwtThirdPartyProvidersCollectionName);

        public async Task<List<ThirdPartyJwtProvider>> GetThirdPartyJwtProvidersAsync(string tenantId)
        {
            var filter = Builders<ThirdPartyJwtProvider>.Filter.Eq(p => p.TenantId, tenantId);
            return await ResolveThirdPartyJwtProviderCollection().Find(filter).ToListAsync();
        }

        public async Task<ThirdPartyJwtProvider?> GetThirdPartyJwtProviderAsync(string tenantId, string itemId)
        {
            // Scoped by tenant as well as id: an id alone would let one tenant address another's row.
            var filter = Builders<ThirdPartyJwtProvider>.Filter.And(
                Builders<ThirdPartyJwtProvider>.Filter.Eq(p => p.TenantId, tenantId),
                Builders<ThirdPartyJwtProvider>.Filter.Eq(p => p.ItemId, itemId));

            return await ResolveThirdPartyJwtProviderCollection().Find(filter).FirstOrDefaultAsync();
        }

        public async Task SaveThirdPartyJwtProviderAsync(ThirdPartyJwtProvider provider)
        {
            var filter = Builders<ThirdPartyJwtProvider>.Filter.Eq(p => p.ItemId, provider.ItemId);
            await ResolveThirdPartyJwtProviderCollection()
                .ReplaceOneAsync(filter, provider, new ReplaceOptions { IsUpsert = true });
        }

        public async Task<bool> DeleteThirdPartyJwtProviderAsync(string tenantId, string itemId)
        {
            var filter = Builders<ThirdPartyJwtProvider>.Filter.And(
                Builders<ThirdPartyJwtProvider>.Filter.Eq(p => p.TenantId, tenantId),
                Builders<ThirdPartyJwtProvider>.Filter.Eq(p => p.ItemId, itemId));

            var result = await ResolveThirdPartyJwtProviderCollection().DeleteOneAsync(filter);
            return result.DeletedCount > 0;
        }

        public async Task<List<string>> GetProjectIdsByGroupId(string projectGroupId)
        {
            var filter = Builders<Tenant>.Filter.Eq(x => x.TenantGroupId, projectGroupId);

            var tenantIds = await _clientDb.GetCollection<Tenant>(IdentifierConstants.TenantCollectionName)
                .Find(filter)
                .Project(x => x.TenantId)
                .ToListAsync();

            return tenantIds;
        }

        public async Task UpdateTenantGroupAsync(UpdateTenantGroupRequest request)
        {
            var tenantIds = await GetProjectIdsByGroupId(request.TenantGroupId);
            var collection = _clientDb.GetCollection<Tenant>(IdentifierConstants.TenantCollectionName);

            await collection.UpdateManyAsync(
                 Builders<Tenant>.Filter.In(t => t.TenantId, tenantIds),
                 Builders<Tenant>.Update.Set(t => t.Name, request.Name)
                                        .Set(t => t.LastUpdatedBy, BlocksContext.GetContext()?.UserId)
                                        .Set(t => t.LastUpdatedDate, DateTime.UtcNow));
        }

        // `_clientDb`, not `_dbContextProvider`, exactly like every other ProjectPeoples access in
        // this repository. Disable runs impersonated -- the controller passes the impersonated
        // TenantId as the project to disable -- so the raw provider resolves to the project's own
        // tenant database, where these rows have never lived, and the delete matched nothing while
        // reporting success. The rows survived their project.
        public async Task DeletePrjectPeopleAsync(string tenantId)
        {
            var collection = _clientDb.GetCollection<ProjectPeople>(IdentifierConstants.ProjectPeopleCollectionName);
            await collection.DeleteManyAsync(Builders<ProjectPeople>.Filter.Eq(p => p.TenantId, tenantId));
        }
    }
}
