using Blocks.Genesis;
using FluentAssertions;
using Logic.Worker.Consumers.Workflow;
using MongoDB.Bson;
using Moq;

namespace Workers.Tests.LogicHost;

/// <summary>
/// The workflow import's tenant slug keeps old logic's project read: only a project stored with <c>IsDisabled: false</c>
/// is found (<c>Eq(IsDisabled, false)</c>), so a document without the field is not resolved, as in old logic. os's
/// project read (<c>Ne(IsDisabled, true)</c>) would resolve it.
/// </summary>
public sealed class ProjectTenantSlugResolverTests : IDisposable
{
    private readonly MongoIntegrationFixture _db = new();

    public void Dispose() => _db.Dispose();

    private async Task SeedAsync()
    {
        await _db.Database.GetCollection<BsonDocument>("Tenants").InsertManyAsync(
        [
            Tenant("t-enabled", "g-1", disabled: false),
            Tenant("t-nofield", "g-1", disabled: null),
            Tenant("t-disabled", "g-1", disabled: true),
        ]);
        await _db.Database.GetCollection<BsonDocument>("BlocksGuids").InsertOneAsync(
            new BsonDocument { { "_id", "bg-1" }, { "TenantGroupId", "g-1" }, { "OriginalValue", "o1" }, { "EncodedValue", "ENC1" } });
    }

    private static BsonDocument Tenant(string tenantId, string group, bool? disabled)
    {
        var doc = new BsonDocument
        {
            { "_id", "p-" + tenantId }, { "TenantId", tenantId }, { "TenantGroupId", group }, { "Name", "Name " + tenantId },
            { "Environment", "dev" }, { "Applications", new BsonArray() }, { "Tags", new BsonArray() },
        };
        if (disabled.HasValue)
        {
            doc["IsDisabled"] = disabled.Value;
        }

        return doc;
    }

    private ProjectTenantSlugResolver CreateResolver()
    {
        var secret = new Mock<IBlocksSecret>();
        secret.SetupGet(s => s.DatabaseConnectionString).Returns(MongoIntegrationFixture.ConnectionString);
        secret.SetupGet(s => s.RootDatabaseName).Returns("BlocksRootDb");
        return new ProjectTenantSlugResolver(_db.DbContextProvider, secret.Object);
    }

    [Fact]
    public async Task An_enabled_project_resolves_to_its_slug()
    {
        await SeedAsync();

        (await CreateResolver().ResolveAsync("t-enabled")).Should().Be("dENC1");
    }

    [Fact]
    public async Task A_project_without_IsDisabled_is_not_resolved_as_in_old_logic()
    {
        await SeedAsync();

        (await CreateResolver().ResolveAsync("t-nofield")).Should().BeNull();
    }

    [Fact]
    public async Task A_disabled_project_is_not_resolved()
    {
        await SeedAsync();

        (await CreateResolver().ResolveAsync("t-disabled")).Should().BeNull();
    }
}
