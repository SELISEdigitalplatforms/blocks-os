using System.Text.Json;
using System.Text.Json.Nodes;
using Api.Composition.Logic;
using Blocks.Genesis;
using Blocks.Secrets;
using FluentAssertions;
using Identifier.DomainService.ManagedService;
using Identifier.DomainService.People;
using Identifier.DomainService.Projects;
using Identifier.DomainService.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver;
using Moq;

namespace Api.Tests.Logic;

/// <summary>
/// Live logic clients keep what Project/Get, Project/Gets, People/Gets and Service/GetAll answered before Phase 5. The
/// fixtures were recorded from logic's old Identifier code (Logic.Identifier at the cut-off) on <see cref="LogicIdentifierSeed"/>;
/// these tests run the logic readers on the same seed with the real repositories on EphemeralMongo.
/// </summary>
public class IdentifierParityTests : IClassFixture<MongoIntegrationFixture>
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private readonly MongoIntegrationFixture _mongo;

    public IdentifierParityTests(MongoIntegrationFixture mongo) => _mongo = mongo;

    private static JsonNode Fixture(string name) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Logic", "Fixtures", name + ".json")))!;

    private static void ShouldEqualFixture(object? actual, string fixture)
    {
        var node = JsonSerializer.SerializeToNode(actual, Web);
        JsonNode.DeepEquals(node, Fixture(fixture)).Should().BeTrue(
            $"{fixture}.json is what the old logic code answered.\nExpected: {Fixture(fixture).ToJsonString()}\nActual:   {node?.ToJsonString()}");
    }

    /// <summary>Every key and value of the fixture is in the answer; extra keys are additive and allowed.</summary>
    private static void ShouldContainFixture(object? actual, string fixture)
    {
        var node = JsonSerializer.SerializeToNode(actual, Web);
        Missing(Fixture(fixture), node, "$").Should().BeEmpty($"{fixture}.json must be a subset of the answer; actual: {node?.ToJsonString()}");
    }

    private static List<string> Missing(JsonNode? expected, JsonNode? actual, string path)
    {
        switch (expected)
        {
            case JsonObject eo:
                if (actual is not JsonObject ao) return [path + " is not an object"];
                return eo.SelectMany(p => ao.ContainsKey(p.Key) ? Missing(p.Value, ao[p.Key], path + "." + p.Key) : [path + "." + p.Key + " is missing"]).ToList();
            case JsonArray ea:
                if (actual is not JsonArray aa || aa.Count != ea.Count) return [path + " differs in length"];
                return ea.SelectMany((e, i) => Missing(e, aa[i], $"{path}[{i}]")).ToList();
            default:
                return JsonNode.DeepEquals(expected, actual) ? [] : [$"{path}: expected {expected?.ToJsonString()} but was {actual?.ToJsonString()}"];
        }
    }

    private static Mock<IBlocksSecret> Secret()
    {
        var s = new Mock<IBlocksSecret>();
        s.SetupGet(x => x.DatabaseConnectionString).Returns("mongodb://x");
        s.SetupGet(x => x.RootDatabaseName).Returns("BlocksRootDb");
        return s;
    }

    private static Mock<ITenants> Tenants()
    {
        var t = new Mock<ITenants>();
        foreach (var (id, env, salt) in new[] { ("t-own", "dev", ""), ("t-own2", "stg", ""), ("t-shared", "dev", ""), ("t-transfer", "dev", ""), ("t-shared-b", "prod", ""), ("ctx-t", "dev", LogicIdentifierSeed.ContextSalt), ("root-t", "dev", LogicIdentifierSeed.RootSalt), ("row-t", "dev", "salt-row") })
        {
            t.Setup(x => x.GetTenantByID(id)).Returns(new Tenant { TenantId = id, Environment = env, TenantSalt = salt, DbConnectionString = "u", JwtTokenParameters = new JwtTokenParameters { PublicCertificatePassword = "", PrivateCertificatePassword = "", IssueDate = DateTime.UtcNow } });
        }

        return t;
    }

    private async Task<(LogicProjectReader Projects, LogicPeopleReader People, MongoIntegrationFixture Db)> SeededAsync()
    {
        var db = new MongoIntegrationFixture();
        await LogicIdentifierSeed.SeedProjectsAsync(db.Database);
        await LogicIdentifierSeed.SeedPeopleAsync(db.Database);
        var projects = new LogicProjectReader(db.DbContextProvider, Secret().Object);
        return (projects, new LogicPeopleReader(db.DbContextProvider, Tenants().Object, projects), db);
    }

    // ---- C1: Project/Get and Project/Gets ----

    [Theory]
    [InlineData("t-own")]       // PlatformDefault IAM and Studio stay in applications; isProduction is false on the detail
    [InlineData("t-transfer")]  // CreatedBy is the tenant document's, not the current owner's
    [InlineData("t-own2")]
    [InlineData("t-nofield")]   // a document without IsDisabled is not found
    [InlineData("t-disabled")]
    public async Task Project_Get_answers_what_logic_answered(string tenant)
    {
        var (projects, _, db) = await SeededAsync();
        using var _ = db;
        using var ctx = new IntegrationContext(tenant, userId: "u-1");

        ShouldEqualFixture(await projects.GetAsync(), "identifier-project-get-" + tenant);
    }

    [Fact]
    public async Task Project_Get_carries_isProduction_false_even_for_a_project_stored_as_production()
    {
        // t-own is seeded with IsProduction: true. Old logic's detail had the isProduction key but never copied the
        // stored value, so it always answered false (the recorded fixture); the logic reader keeps that.
        Fixture("identifier-project-get-t-own")["data"]!["isProduction"]!.GetValue<bool>().Should().BeFalse();

        var (projects, _, db) = await SeededAsync();
        using var _ = db;
        using var ctx = new IntegrationContext("t-own", userId: "u-1");

        var node = JsonSerializer.SerializeToNode(await projects.GetAsync(), Web)!;
        node["data"]!.AsObject().ContainsKey("isProduction").Should().BeTrue();
        node["data"]!["isProduction"]!.GetValue<bool>().Should().BeFalse();
    }

    [Theory]
    [InlineData("identifier-project-gets-all", 0, 10, null)]
    [InlineData("identifier-project-gets-g2", 0, 10, "g-2")]
    [InlineData("identifier-project-gets-page1size1", 1, 1, null)]
    public async Task Project_Gets_answers_what_logic_answered(string fixture, int page, int size, string? group)
    {
        var (projects, _, db) = await SeededAsync();
        using var _ = db;
        using var ctx = new IntegrationContext("t-own", userId: "u-1");

        var response = await projects.GetsAsync(new GetProjectsRequest { Page = page, PageSize = size, TenantGroupId = group });

        ShouldEqualFixture(response, fixture);
    }

    [Fact]
    public async Task Project_Gets_keeps_isProduction_the_owned_shared_split_and_the_unfiltered_applications()
    {
        var (projects, _, db) = await SeededAsync();
        using var _ = db;
        using var ctx = new IntegrationContext("t-own", userId: "u-1");

        var groups = await projects.GetsAsync(new GetProjectsRequest { Page = 0, PageSize = 10 });

        groups.Single(g => g.TenantGroupId == "g-1").IsShared.Should().BeFalse();
        groups.Single(g => g.TenantGroupId == "g-2").IsShared.Should().BeTrue();
        groups.Single(g => g.TenantGroupId == "g-1").Projects.Single(p => p.TenantId == "t-own").IsProduction.Should().BeTrue();
        groups.Single(g => g.TenantGroupId == "g-1").Projects.Single(p => p.TenantId == "t-own").Applications.Should().HaveCount(3, "PlatformDefault IAM and Studio included");
    }

    // ---- C2: People/Gets ----

    [Theory]
    [InlineData("all-p0s3", 0, 3, null)]
    [InlineData("all-p1s3", 1, 3, null)]   // page boundary: the second page of ProjectPeople rows
    [InlineData("all-p2s3", 2, 3, null)]
    [InlineData("term-a", 0, 10, "a")]     // one character
    [InlineData("term-AL", 0, 10, "AL")]   // two characters, case-insensitive
    [InlineData("term-corp", 0, 10, "Corp.io")]
    public async Task People_Gets_answers_what_logic_answered(string name, int page, int size, string? term)
    {
        var (_, people, db) = await SeededAsync();
        using var _ = db;
        using var ctx = new IntegrationContext("t-own", userId: "u-1");

        var response = await people.GetsAsync(new GetPeoplesRequest { ProjectGroupId = "g-1", Page = page, PageSize = size, Filter = term });

        ShouldContainFixture(response, "identifier-people-" + name);
    }

    [Fact]
    public async Task People_Gets_with_the_confirmed_and_environment_filters_and_the_error_cases()
    {
        var (_, people, db) = await SeededAsync();
        using var _ = db;
        using var ctx = new IntegrationContext("t-own", userId: "u-1");

        ShouldContainFixture(await people.GetsAsync(new GetPeoplesRequest { ProjectGroupId = "g-1", Page = 0, PageSize = 10, IsInvitationConfirmed = true }), "identifier-people-confirmed");
        ShouldContainFixture(await people.GetsAsync(new GetPeoplesRequest { ProjectGroupId = "g-1", Page = 0, PageSize = 10, EnvironmentIds = ["t-own2"] }), "identifier-people-env-own2");
        ShouldContainFixture(await people.GetsAsync(new GetPeoplesRequest { ProjectGroupId = "", Page = 0, PageSize = 10 }), "identifier-people-no-group");
        ShouldContainFixture(await people.GetsAsync(new GetPeoplesRequest { ProjectGroupId = "g-none", Page = 0, PageSize = 10 }), "identifier-people-no-projects");
    }

    [Fact]
    public async Task People_Gets_search_treats_the_term_as_text_not_as_a_pattern()
    {
        // The one allowed change from the old code (a regex built from the raw term): metacharacters are escaped.
        var (_, people, db) = await SeededAsync();
        using var _ = db;
        using var ctx = new IntegrationContext("t-own", userId: "u-1");

        var dot = await people.GetsAsync(new GetPeoplesRequest { ProjectGroupId = "g-1", Page = 0, PageSize = 10, Filter = "f.lee" });
        var wildcard = await people.GetsAsync(new GetPeoplesRequest { ProjectGroupId = "g-1", Page = 0, PageSize = 10, Filter = ".*" });
        var bad = await people.GetsAsync(new GetPeoplesRequest { ProjectGroupId = "g-1", Page = 0, PageSize = 10, Filter = "(a+)+$" });

        dot.Peoples.Select(p => p.peopleDetails.UserId).Should().Equal("u-6");
        wildcard.Peoples.Should().BeEmpty("'.*' is text now");
        bad.Peoples.Should().BeEmpty();
    }

    // ---- I1: Service/GetAll ----

    /// <summary>
    /// Encrypted with the context salt. The reader tries other salts first (root, then the fallback key) and takes the first
    /// that does not throw; AES-CBC with a random IV and a wrong key still gives valid padding about 1 time in 256, which would
    /// return garbage and fail the fixture at random. So a ciphertext is used only when the wrong salts reject it.
    /// </summary>
    private static string Encrypt(string plain)
    {
        while (true)
        {
            var cipher = EncryptionHelper.Encrypt(plain, LogicIdentifierSeed.ContextSalt);
            if (!EncryptionHelper.TryDecrypt(cipher, LogicIdentifierSeed.RootSalt, out _) && !EncryptionHelper.TryDecrypt(cipher, "LMT", out _))
            {
                return cipher;
            }
        }
    }

    private async Task<object> ServicesAsync(string scenario)
    {
        var root = _mongo.Client.GetDatabase("zz_root_" + Guid.NewGuid().ToString("N")[..8]);
        var tenantName = "zz_tenant_" + Guid.NewGuid().ToString("N")[..8];
        var provider = new SplitDatabaseContextProvider(_mongo.Client, root, tenantName);
        try
        {
            var secrets = new FakeSecrets([]);
            var reference = secrets.Add("secret-value");
            await LogicIdentifierSeed.SeedServicesAsync(root, "root", Encrypt, reference);
            if (scenario != "gone")
            {
                await LogicIdentifierSeed.SeedServicesAsync(_mongo.Client.GetDatabase(tenantName), "tenant", Encrypt, reference);
            }

            var scopes = new ServiceCollection().AddScoped<ISecretService>(_ => secrets).BuildServiceProvider();
            var reader = new LogicServiceReader(provider, Secret().Object, Tenants().Object,
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["RootTenantId"] = "root-t" }).Build(),
                NullLogger<LogicServiceReader>.Instance, scopes.GetRequiredService<IServiceScopeFactory>());

            IDisposable ctx = scenario == "impersonated"
                ? new BlocksTestContext(tenantId: "ctx-t", impersonated: true, originalTenantId: "root-t")
                : new BlocksTestContext(tenantId: "ctx-t");
            using (ctx)
            {
                var response = await reader.GetAllAsync(new GetAllServiceRequest { Page = 0, PageSize = 10 });
                return new { response.TotalCount, Data = response.Data!.ToList(), ReadTenants = secrets.GetValueTenants };
            }
        }
        finally
        {
            await _mongo.Client.DropDatabaseAsync(root.DatabaseNamespace.DatabaseName);
            provider.Drop();
        }
    }

    [Theory]
    [InlineData("present")]       // the tenant database still has BlocksManagedServices: read it
    [InlineData("gone")]          // it does not: read root
    [InlineData("impersonated")]  // an impersonating caller reads root, and salts of both the context and the root tenant are tried
    public async Task Service_GetAll_answers_what_logic_answered(string scenario)
    {
        ShouldEqualFixture(await ServicesAsync(scenario), "identifier-services-" + scenario);
    }

    [Fact]
    public async Task Service_GetAll_reads_a_referenced_secret_in_the_row_tenants_own_context()
    {
        var root = _mongo.Client.GetDatabase("zz_root_" + Guid.NewGuid().ToString("N")[..8]);
        var provider = new SplitDatabaseContextProvider(_mongo.Client, root, "zz_tenant_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var secrets = new FakeSecrets([]);
            var reference = secrets.Add("secret-value");
            await LogicIdentifierSeed.SeedServicesAsync(root, "root", Encrypt, reference);
            var scopes = new ServiceCollection().AddScoped<ISecretService>(_ => secrets).BuildServiceProvider();
            var reader = new LogicServiceReader(provider, Secret().Object, Tenants().Object, new ConfigurationBuilder().Build(),
                NullLogger<LogicServiceReader>.Instance, scopes.GetRequiredService<IServiceScopeFactory>());

            // A caller context of another tenant (impersonating into ctx-t from root-t): the read still runs as the row's tenant.
            using var ctx = new BlocksTestContext(tenantId: "ctx-t", impersonated: true, originalTenantId: "root-t");
            await reader.GetAllAsync(new GetAllServiceRequest { Page = 0, PageSize = 10 });

            secrets.GetValueTenants.Should().Equal("ctx-t");
            BlocksContext.GetContext()!.TenantId.Should().Be("ctx-t", "the caller's context is restored");
        }
        finally
        {
            await _mongo.Client.DropDatabaseAsync(root.DatabaseNamespace.DatabaseName);
            provider.Drop();
        }
    }

    // ---- I2: logic Identifier tests that have no os counterpart, as parity tests on the readers ----

    private (LogicServiceReader Reader, FakeSecrets Secrets, string Reference, SplitDatabaseContextProvider Provider, IMongoDatabase Root) ReaderWithSecrets()
    {
        var root = _mongo.Client.GetDatabase("zz_root_" + Guid.NewGuid().ToString("N")[..8]);
        var provider = new SplitDatabaseContextProvider(_mongo.Client, root, "zz_tenant_" + Guid.NewGuid().ToString("N")[..8]);
        var secrets = new FakeSecrets([]);
        var reference = secrets.Add("secret-value");
        var scopes = new ServiceCollection().AddScoped<ISecretService>(_ => secrets).BuildServiceProvider();
        var reader = new LogicServiceReader(provider, Secret().Object, Tenants().Object, new ConfigurationBuilder().Build(),
            NullLogger<LogicServiceReader>.Instance, scopes.GetRequiredService<IServiceScopeFactory>());
        return (reader, secrets, reference, provider, root);
    }

    [Fact]
    public async Task GetAllServicesAsync_TenantCollectionPresent_ReadsTheTenantDb()
    {
        var rows = (await ServicesAsync("present")) as dynamic;
        ((IEnumerable<object>)rows.Data).Select(r => (string)r.GetType().GetProperty("Name")!.GetValue(r)!).Should().OnlyContain(n => n.StartsWith("tenant-"));
    }

    [Fact]
    public async Task GetAllServicesAsync_TenantCollectionGone_ReadsRoot()
    {
        var rows = (await ServicesAsync("gone")) as dynamic;
        ((IEnumerable<object>)rows.Data).Select(r => (string)r.GetType().GetProperty("Name")!.GetValue(r)!).Should().OnlyContain(n => n.StartsWith("root-"));
    }

    [Fact]
    public async Task GetAllServicesAsync_Impersonated_ReadsRoot_WithoutTheTenantCheck()
    {
        // The tenant database has the collection too, with other rows: an impersonating caller still reads root.
        var rows = (await ServicesAsync("impersonated")) as dynamic;
        ((IEnumerable<object>)rows.Data).Select(r => (string)r.GetType().GetProperty("Name")!.GetValue(r)!).Should().OnlyContain(n => n.StartsWith("root-"));
    }

    [Fact]
    public async Task GetAllServicesAsync_RowTenantDiffersFromTheContextTenant_ReadsInTheRowsTenant()
    {
        var (reader, secrets, reference, provider, root) = ReaderWithSecrets();
        try
        {
            using var ctx = new BlocksTestContext(tenantId: "ctx-t");

            var value = await reader.ReadReferencedAsync(new Identifier.DomainService.Shared.Entities.BlocksManagedService { ServiceId = "R1", TenantId = "row-t", ServiceBusConnectionStringReference = reference }, "ctx-t");

            value.Should().Be("secret-value");
            secrets.GetValueTenants.Should().Equal("row-t");
            BlocksContext.GetContext()!.TenantId.Should().Be("ctx-t");
        }
        finally
        {
            await _mongo.Client.DropDatabaseAsync(root.DatabaseNamespace.DatabaseName);
            provider.Drop();
        }
    }

    [Fact]
    public async Task ServiceBusResolver_WhitespaceReference_IsReadAsAReference_AndItsFailureBlanksTheRow()
    {
        var (reader, secrets, _, provider, root) = ReaderWithSecrets();
        try
        {
            secrets.GetValueThrows = new SecretNotFoundException("   ");
            using var ctx = new BlocksTestContext(tenantId: "ctx-t");

            var value = await reader.ReadReferencedAsync(new Identifier.DomainService.Shared.Entities.BlocksManagedService { ServiceId = "R1", TenantId = "ctx-t", ServiceBusConnectionStringReference = "   " }, "ctx-t");

            value.Should().BeEmpty();
            secrets.GetValueTenants.Should().HaveCount(1);
        }
        finally
        {
            await _mongo.Client.DropDatabaseAsync(root.DatabaseNamespace.DatabaseName);
            provider.Drop();
        }
    }

    [Fact]
    public async Task ServiceBusResolver_NoTenantAnywhere_IsBlankedWithoutARead()
    {
        var (reader, secrets, reference, provider, root) = ReaderWithSecrets();
        try
        {
            var value = await reader.ReadReferencedAsync(new Identifier.DomainService.Shared.Entities.BlocksManagedService { ServiceId = "R1", TenantId = "", ServiceBusConnectionStringReference = reference }, null);

            value.Should().BeEmpty();
            secrets.GetValueTenants.Should().BeEmpty();
        }
        finally
        {
            await _mongo.Client.DropDatabaseAsync(root.DatabaseNamespace.DatabaseName);
            provider.Drop();
        }
    }

    [Fact]
    public async Task PeopleRepositoryTests_GetPeoplesAsync_WithSearchFilter_NarrowsByMatchingUserIds()
    {
        var (_, people, db) = await SeededAsync();
        using var _ = db;
        using var ctx = new IntegrationContext("t-own", userId: "u-1");

        var response = await people.GetsAsync(new GetPeoplesRequest { ProjectGroupId = "g-1", Page = 0, PageSize = 10, Filter = "alvarez" });

        response.Peoples.Select(p => p.peopleDetails.UserId).Should().Equal("u-4");
        response.TotalCount.Should().Be(1);
    }

    [Fact]
    public async Task ProjectRepositoryTests_GetAllByLastModifiedDateAsync_GroupsOwnedAndSharedProjects()
    {
        var (projects, _, db) = await SeededAsync();
        using var _ = db;
        using var ctx = new IntegrationContext("t-own", userId: "u-1");

        var groups = await projects.GetsAsync(new GetProjectsRequest { Page = 0, PageSize = 10 });

        groups.Where(g => !g.IsShared).Select(g => g.TenantGroupId).Should().Equal("g-1");
        groups.Where(g => g.IsShared).Select(g => g.TenantGroupId).Should().BeEquivalentTo("g-2", "g-3");
        groups.Single(g => g.TenantGroupId == "g-2").NonSharedProject.Select(p => p.TenantId).Should().Equal("t-shared-b");
        groups.Single(g => g.TenantGroupId == "g-2").AccessPolicies.Should().Equal("read", "write");
    }

    [Fact]
    public void The_logic_registration_adds_content_access_certificate_storage_the_secret_catalog_and_the_readers()
    {
        var services = new ServiceCollection();
        services.AddLogicSharedServices();
        services.AddLogicSharedServices();

        var names = services.Select(d => d.ServiceType.Name).ToList();
        names.Should().Contain(["IContentAccessResolver", "IContentAccessRepository", "ICertificateStorageService", "ISecretCatalogService",
            nameof(LogicProjectReader), nameof(LogicPeopleReader), nameof(LogicServiceReader)]);
        names.Count(n => n == "IContentAccessResolver").Should().Be(1);
    }
}
