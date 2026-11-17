using Blocks.Genesis;
using Identifier.DomainService.Projects;
using Identifier.DomainService.Shared;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Api.Composition.Logic;

/// <summary>The project as logic's reads answered it, with the <c>IsProduction</c> key os's project no longer has.</summary>
[BsonIgnoreExtraElements]
public class LogicProject : BaseEntity
{
    public string? Name { get; set; }
    public List<Applications>? Applications { get; set; }
    public bool IsProduction { get; set; }
    public string? TenantId { get; set; }
    public string? TenantGroupId { get; set; }
    public bool IsDomainVerified { get; set; }
    public string? CookieDomain { get; set; }
    public bool IsCookieEnable { get; set; }
    public string? Environment { get; set; }
    public bool IsDisabled { get; set; }
    public string? CustomDomain { get; set; }
}

public sealed class LogicProjectData : LogicProject
{
    public string? TenantSlug { get; set; }
}

public sealed class LogicProjectResponse : BaseQueryResponse<LogicProjectData>
{
}

public sealed class LogicGroupedProjects
{
    public string TenantGroupId { get; set; } = string.Empty;
    public List<LogicProject> Projects { get; set; } = [];
    public bool IsShared { get; set; }

    /// <summary>The caller's grants in this group, unioned across their rows. Empty for a group they own.</summary>
    public List<string> AccessPolicies { get; set; } = [];

    public List<LogicProject> NonSharedProject { get; set; } = [];
}

/// <summary>
/// Logic's reads of <c>Project/Get</c> and <c>Project/Gets</c>, as they were before Phase 5 (live clients keep what they
/// get today): the tenant document's own <c>CreatedBy</c>, the unfiltered applications (PlatformDefault included), the
/// owned/shared split by <c>CreatedBy == userId</c>, and a document without <c>IsDisabled: false</c> is not found
/// (<c>project_not_exist</c>). The tenant is read once.
/// </summary>
public sealed class LogicProjectReader
{
    public const string ContextNotFound = "context_not_found";
    public const string ProjectNotExist = "project_not_exist";
    private const string TenantCollection = "Tenants";
    private const string PeopleCollection = "ProjectPeoples";

    private readonly IMongoDatabase _rootDb;

    public LogicProjectReader(IDbContextProvider dbContextProvider, IBlocksSecret blocksSecret)
    {
        _rootDb = dbContextProvider.GetDatabase(blocksSecret.DatabaseConnectionString, blocksSecret.RootDatabaseName);
    }

    public async Task<LogicProjectResponse> GetAsync()
    {
        var context = BlocksContext.GetContext();
        if (context is null)
        {
            return new LogicProjectResponse { Errors = new Dictionary<string, string> { { ContextNotFound, "BlocksContext is null" } } };
        }

        var tenantId = context.TenantId;
        var tenant = await GetTenantAsync(tenantId);
        if (tenant == null)
        {
            return new LogicProjectResponse
            {
                Errors = new Dictionary<string, string> { { ProjectNotExist, $"project_with_id_{tenantId}_not_exist_into_our_system" } }
            };
        }

        var tenantSlug = string.Empty;
        var blocksGuid = await _rootDb.GetCollection<BlocksGuid>($"{nameof(BlocksGuid)}s")
            .Find(Builders<BlocksGuid>.Filter.Eq(g => g.TenantGroupId, tenant.TenantGroupId)).FirstOrDefaultAsync();
        if (blocksGuid is not null)
        {
            tenantSlug = $"{IdentifierHelper.EnvironmentMapper(tenant.Environment)}{blocksGuid.EncodedValue}";
        }

        return new LogicProjectResponse
        {
            Data = new LogicProjectData
            {
                Name = tenant.Name,
                Applications = tenant.Applications,
                ItemId = tenant.ItemId,
                CreatedDate = tenant.CreatedDate,
                LastUpdatedDate = tenant.LastUpdatedDate,
                LastUpdatedBy = tenant.LastUpdatedBy,
                CreatedBy = tenant.CreatedBy,
                Tags = tenant.Tags,
                TenantId = tenant.TenantId,
                IsDomainVerified = tenant.Applications.FirstOrDefault()?.IsDomainVerified ?? false,
                IsDisabled = tenant.IsDisabled,
                Environment = tenant.Environment,
                TenantGroupId = tenant.TenantGroupId,
                TenantSlug = tenantSlug,
            }
        };
    }

    /// <summary>Not found also when the document has no <c>IsDisabled</c> field: only <c>IsDisabled == false</c> counts.</summary>
    public async Task<Tenant?> GetTenantAsync(string tenantId)
    {
        var filter = Builders<Tenant>.Filter.Eq(t => t.TenantId, tenantId) & Builders<Tenant>.Filter.Eq(t => t.IsDisabled, false);
        return await (await _rootDb.GetCollection<Tenant>(TenantCollection).FindAsync(filter)).FirstOrDefaultAsync();
    }

    public async Task<List<LogicGroupedProjects>> GetsAsync(GetProjectsRequest request)
    {
        var userId = BlocksContext.GetContext()?.UserId;
        var collection = _rootDb.GetCollection<LogicProject>(TenantCollection);

        var filter = !string.IsNullOrEmpty(request.TenantGroupId)
            ? Builders<LogicProject>.Filter.And(Builders<LogicProject>.Filter.Eq(mc => mc.CreatedBy, userId),
                                                Builders<LogicProject>.Filter.Eq(mc => mc.IsDisabled, false),
                                                Builders<LogicProject>.Filter.Eq(mc => mc.TenantGroupId, request.TenantGroupId))
            : Builders<LogicProject>.Filter.And(Builders<LogicProject>.Filter.Eq(mc => mc.CreatedBy, userId),
                                                Builders<LogicProject>.Filter.Eq(mc => mc.IsDisabled, false));

        var option = new FindOptions<LogicProject>
        {
            Skip = request.PageSize * request.Page,
            Limit = request.PageSize,
            Sort = Builders<LogicProject>.Sort.Descending(doc => doc.LastUpdatedBy)
        };

        using var cursor = await collection.FindAsync(filter, option);
        var selfProjects = await cursor.ToListAsync();
        var selfGroups = selfProjects.GroupBy(p => p.TenantGroupId ?? string.Empty)
            .Select(g => new LogicGroupedProjects
            {
                TenantGroupId = g.Key,
                Projects = g.OrderByDescending(p => p.LastUpdatedBy).ToList(),
                IsShared = false,
                NonSharedProject = []
            }).ToList();

        var sharedProjects = await GetSharedProjectsAsync(request.TenantGroupId, userId);

        // One read for every shared tenant rather than one per group.
        var sharedPolicies = await GetAccessPoliciesByTenantAsync(userId, [.. sharedProjects.Select(p => p.TenantId!)]);

        var sharedGroups = new List<LogicGroupedProjects>();
        foreach (var g in sharedProjects.GroupBy(p => p.TenantGroupId ?? string.Empty))
        {
            sharedGroups.Add(new LogicGroupedProjects
            {
                TenantGroupId = g.Key,
                AccessPolicies = [.. g.SelectMany(p => sharedPolicies.TryGetValue(p.TenantId!, out var policies) ? policies : [])
                    .Distinct(StringComparer.Ordinal).OrderBy(policy => policy, StringComparer.Ordinal)],
                Projects = g.OrderByDescending(p => p.LastUpdatedBy).ToList(),
                IsShared = true,
                NonSharedProject = await GetNonSharedProjectsAsync(sharedProjects, g.Key)
            });
        }

        return [.. selfGroups, .. sharedGroups];
    }

    private async Task<List<LogicProject>> GetNonSharedProjectsAsync(List<LogicProject> sharedProjects, string tenantGroupId)
    {
        var filter = Builders<LogicProject>.Filter.Nin(p => p.TenantId, sharedProjects.Select(doc => doc.TenantId)) &
                     Builders<LogicProject>.Filter.Where(p => p.IsDisabled == false) &
                     Builders<LogicProject>.Filter.Where(p => p.TenantGroupId == tenantGroupId);

        using var cursor = await _rootDb.GetCollection<LogicProject>(TenantCollection).FindAsync(filter, new FindOptions<LogicProject>
        {
            Sort = Builders<LogicProject>.Sort.Descending(doc => doc.LastUpdatedBy)
        });
        return await cursor.ToListAsync();
    }

    private async Task<Dictionary<string, List<string>>> GetAccessPoliciesByTenantAsync(string? userId, List<string> tenantIds)
    {
        if (string.IsNullOrWhiteSpace(userId) || tenantIds.Count == 0) return [];

        var filter = Builders<LogicProjectPeople>.Filter.Eq(p => p.UserId, userId) & Builders<LogicProjectPeople>.Filter.In(p => p.TenantId, tenantIds);
        using var cursor = await _rootDb.GetCollection<LogicProjectPeople>(PeopleCollection).FindAsync(filter);
        var rows = await cursor.ToListAsync();
        return rows.GroupBy(row => row.TenantId!)
            .ToDictionary(g => g.Key, g => g.SelectMany(row => row.AccessPolicies ?? []).ToList());
    }

    private async Task<List<LogicProject>> GetSharedProjectsAsync(string? tenantGroupId, string? userId)
    {
        var documents = await ConfirmedRowsAsync(userId);
        var filter = Builders<LogicProject>.Filter.In(p => p.TenantId, documents.Select(doc => doc.TenantId)) &
                     Builders<LogicProject>.Filter.Where(p => p.IsDisabled == false) &
                     Builders<LogicProject>.Filter.Ne(p => p.CreatedBy, userId);

        if (!string.IsNullOrEmpty(tenantGroupId))
        {
            filter &= Builders<LogicProject>.Filter.Eq(p => p.TenantGroupId, tenantGroupId);
        }

        using var cursor = await _rootDb.GetCollection<LogicProject>(TenantCollection).FindAsync(filter, new FindOptions<LogicProject>
        {
            Sort = Builders<LogicProject>.Sort.Descending(doc => doc.LastUpdatedBy)
        });
        return await cursor.ToListAsync();
    }

    private async Task<List<LogicProjectPeople>> ConfirmedRowsAsync(string? userId)
    {
        var filter = Builders<LogicProjectPeople>.Filter.And(
            Builders<LogicProjectPeople>.Filter.Eq(mc => mc.UserId, userId),
            Builders<LogicProjectPeople>.Filter.Or(
                Builders<LogicProjectPeople>.Filter.Eq(mc => mc.IsInvitationConfirmed, true),
                Builders<LogicProjectPeople>.Filter.Eq(mc => mc.IsCreator, true)));
        return await (await _rootDb.GetCollection<LogicProjectPeople>(PeopleCollection).FindAsync(filter)).ToListAsync();
    }

    /// <summary>The projects of a group the caller has a confirmed (or creator) row on.</summary>
    public async Task<List<LogicProject>> GetSharedEnvironmentsAsync(string tenantGroupId)
    {
        var documents = await ConfirmedRowsAsync(BlocksContext.GetContext()?.UserId);
        var filter = Builders<LogicProject>.Filter.In(p => p.TenantId, documents.Select(doc => doc.TenantId)) &
                     Builders<LogicProject>.Filter.Where(p => p.IsDisabled == false) &
                     Builders<LogicProject>.Filter.Eq(p => p.TenantGroupId, tenantGroupId);

        using var cursor = await _rootDb.GetCollection<LogicProject>(TenantCollection).FindAsync(filter, new FindOptions<LogicProject>
        {
            Sort = Builders<LogicProject>.Sort.Descending(doc => doc.LastUpdatedBy)
        });
        return await cursor.ToListAsync();
    }

    public async Task<List<string>> GetProjectIdsByGroupIdAsync(string projectGroupId) =>
        await _rootDb.GetCollection<Tenant>(TenantCollection)
            .Find(Builders<Tenant>.Filter.Eq(x => x.TenantGroupId, projectGroupId))
            .Project(x => x.TenantId)
            .ToListAsync();
}

[BsonIgnoreExtraElements]
public sealed class LogicProjectPeople : BaseEntity
{
    public string? UserId { get; set; }
    public string? Email { get; set; }
    public string? TenantId { get; set; }
    public bool IsInvitationSent { get; set; }
    public bool IsInvitationConfirmed { get; set; }
    public bool IsCreator { get; set; }
    public List<string> AccessPolicies { get; set; } = [];
}
