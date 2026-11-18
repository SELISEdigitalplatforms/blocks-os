using Blocks.Genesis;
using Blocks.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Blocks.Extension.DependencyInjection;
using Storage.DomainService.Certificates;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Storage.DomainService.ContentAccess;

namespace Storage.DomainService.Tests;

/// <summary>
/// Phase 5, Task 18: logic's content access code now lives in Storage.DomainService/ContentAccess. It reads and writes
/// the same collections, with the same document shape, as it did in Common.InternalService. The seeded documents are
/// written the way the old code wrote them (enums as strings, the old field names).
/// </summary>
public class ContentAccessParityTests : IClassFixture<MongoIntegrationFixture>
{
    private readonly MongoIntegrationFixture _mongo;

    public ContentAccessParityTests(MongoIntegrationFixture mongo) => _mongo = mongo;

    private ContentAccessRepository Repository() => new(_mongo.DbContextProvider);

    private static BsonDocument Policy(string tenant, string resource, string principal, string permission, string effect) => new()
    {
        { "_id", Guid.NewGuid().ToString() },
        { "ItemId", Guid.NewGuid().ToString() },
        { "TenantId", tenant },
        { "ResourceId", resource },
        { "ResourceType", "File" },
        { "PrincipalType", "User" },
        { "PrincipalId", principal },
        { "Permission", permission },
        { "Effect", effect },
        { "Priority", 0 },
        { "ExpiresAt", BsonNull.Value },
    };

    private static BsonDocument ExpiredDelete(string tenant, string resource)
    {
        var doc = Policy(tenant, resource, "alice", "Delete", "Allow");
        doc["ExpiresAt"] = DateTime.UtcNow.AddDays(-1);
        return doc;
    }

    [Fact]
    public void The_collections_keep_their_names()
    {
        ContentAccessRepository.PolicyCollectionName.Should().Be("ContentAccessPolicies");
        ContentAccessRepository.AuditCollectionName.Should().Be("ContentAuditLogs");
    }

    [Fact]
    public async Task Seeded_policies_are_read_and_resolved_as_before()
    {
        var tenant = MongoIntegrationFixture.NewTenantId();
        using var ctx = new IntegrationContext(tenant, userId: "alice");
        var resource = "file-" + Guid.NewGuid().ToString("N");
        await _mongo.Collection<BsonDocument>("ContentAccessPolicies").InsertManyAsync(
        [
            Policy(tenant, resource, "alice", "Download", "Allow"),
            Policy(tenant, resource, "bob", "Download", "Deny"),
            ExpiredDelete(tenant, resource),
        ]);

        var rows = await Repository().GetByResourceAsync(resource);
        rows.Should().HaveCount(2, "the expired grant is not read (tenants are isolated by their own database, as before)");
        rows.Should().OnlyContain(p => p.ResourceType == ContentResourceType.File);

        var resolver = new ContentAccessResolver(Repository());
        var descriptor = new ContentResourceDescriptor { ResourceId = resource, CreatedBy = "someone-else" };
        (await resolver.ResolveAsync(descriptor, ContentPermission.Download)).Should().BeTrue();
        (await resolver.ResolveAsync(descriptor, ContentPermission.Delete)).Should().BeFalse("only an expired grant had Delete");
    }

    [Fact]
    public async Task A_grant_is_stored_with_string_enums_in_ContentAccessPolicies_and_the_audit_in_ContentAuditLogs()
    {
        var tenant = MongoIntegrationFixture.NewTenantId();
        using var ctx = new IntegrationContext(tenant);
        var resource = "dir-" + Guid.NewGuid().ToString("N");
        var repository = Repository();

        await repository.GrantAsync(new ContentAccessPolicy
        {
            TenantId = tenant,
            ResourceId = resource,
            ResourceType = ContentResourceType.Directory,
            PrincipalType = ContentPrincipalType.Role,
            PrincipalId = "admin",
            Permission = ContentPermission.Manage,
            Effect = ContentEffect.Allow,
        });
        await repository.WriteAuditAsync(new ContentAuditLog
        {
            TenantId = tenant,
            ResourceId = resource,
            ResourceType = ContentResourceType.Directory,
            UserId = "u",
            Action = "Grant",
            Granted = true,
        });

        var stored = await _mongo.Collection<BsonDocument>("ContentAccessPolicies").Find(new BsonDocument("ResourceId", resource)).SingleAsync();
        stored["ResourceType"].AsString.Should().Be("Directory");
        stored["PrincipalType"].AsString.Should().Be("Role");
        stored["Permission"].AsString.Should().Be("Manage");
        stored["Effect"].AsString.Should().Be("Allow");
        stored["TenantId"].AsString.Should().Be(tenant);

        var audit = await _mongo.Collection<BsonDocument>("ContentAuditLogs").Find(new BsonDocument("ResourceId", resource)).SingleAsync();
        audit["Action"].AsString.Should().Be("Grant");
        audit["ResourceType"].AsString.Should().Be("Directory");

        var names = (await _mongo.Database.ListCollectionNames().ToListAsync()).Where(n => n.StartsWith("Content")).ToList();
        names.Should().BeEquivalentTo("ContentAccessPolicies", "ContentAuditLogs");
    }

    [Fact]
    public async Task The_registrations_resolve_the_content_access_and_certificate_services_for_real()
    {
        var tenant = MongoIntegrationFixture.NewTenantId();
        using var ctx = new IntegrationContext(tenant);
        var services = new ServiceCollection();
        services.AddSingleton(_mongo.DbContextProvider);
        // What the host provides (Genesis): the registrations below only add their own services on top of these.
        services.AddSingleton(Moq.Mock.Of<ITenants>());
        services.AddSingleton(Moq.Mock.Of<IBlocksSecret>());
        services.AddSingleton(Moq.Mock.Of<ICacheClient>());
        services.AddLogging();
        services.AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        services.AddBlocksStorageConfiguration();
        services.AddContentAccess();
        services.AddCertificateStorage();
        services.AddContentAccess();
        services.AddCertificateStorage();

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        var resolver = provider.GetRequiredService<IContentAccessResolver>();
        provider.GetRequiredService<IContentAccessRepository>().Should().BeOfType<ContentAccessRepository>();
        provider.GetRequiredService<ICertificateStorageService>().Should().BeOfType<CertificateStorageService>();
        services.Count(d => d.ServiceType == typeof(IContentAccessResolver)).Should().Be(1, "calling the registration twice adds nothing");

        // The resolved resolver reads what the old code wrote.
        var resource = "file-" + Guid.NewGuid().ToString("N");
        await _mongo.Collection<BsonDocument>("ContentAccessPolicies").InsertOneAsync(Policy(tenant, resource, ctx_UserId(), "Download", "Allow"));
        (await resolver.ResolveAsync(new ContentResourceDescriptor { ResourceId = resource, CreatedBy = "someone-else" }, ContentPermission.Download))
            .Should().BeTrue();
    }

    private static string ctx_UserId() => BlocksContext.GetContext()!.UserId;
}
