using Blocks.Genesis;
using Blocks.Genesis.DataAccess;
using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.DataAccess.Lookups;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService;
using DataGateway.DomainService.DataSources;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Schemas;
using DataGateway.DomainService.Services;
using DataGateway.DomainService.Tests.Infrastructure;
using DataGateway.Rest.Entities;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using StackExchange.Redis;

namespace DataGateway.DomainService.Tests.Gateway;

/// <summary>
/// The gateway's side of cross-schema access rules (EXISTS_IN / NOT_EXISTS_IN): the runner on <see cref="GqlDbRepository"/>
/// (system targets in the tenant's default database), the per-request <see cref="AccessLookupStep"/>, and the entity
/// views / REST entity models that carry the rules' targets.
/// </summary>
[Collection("Mongo")]
public class AccessLookupStepTests
{
    private readonly MongoFixture _fixture;

    public AccessLookupStepTests(MongoFixture fixture) => _fixture = fixture;

    // ---------- helpers ----------

    private static readonly AccessPrincipal Principal = new("u1", "user", "tenant-1", "org-1", ["User"], [], true, false) { HasContext = true };

    private static PolicyRule Lookup(string left, string schema, string field = "ItemId", PolicyOperator op = PolicyOperator.EXISTS_IN) => new()
    {
        LeftSource = ConditionSource.SCHEMA_FIELD,
        LeftOperand = left,
        Operator = op,
        Reference = new PolicyReference { SchemaName = schema, FieldName = field },
    };

    private static DataAccessPolicy Allow(PolicyOperation operation, params PolicyRule[] rules) => new()
    {
        ItemId = Guid.NewGuid().ToString("N"),
        PolicyName = "p",
        PolicyType = PolicyType.RLS,
        Operation = operation,
        IsAllowPolicy = true,
        RuleGroup = new PolicyRuleGroup { Rules = [.. rules] },
    };

    private static SchemaDefinitionExtended Employee(params DataAccessPolicy[] policies) => new()
    {
        ItemId = "id-Employee",
        SchemaName = "Employee",
        SchemaType = SchemaType.Entity,
        CollectionName = "Employees",
        Fields = [new FieldDefinitionResponse { Name = "DepartmentId", Type = "String" }],
        Policies = [.. policies],
    };

    /// <summary>Employee rows may be read when their department is one some employee has: a rule looking into Employee itself.</summary>
    private static SchemaDefinitionExtended SelfLookupEmployee() =>
        Employee(Allow(PolicyOperation.READ, Lookup("DepartmentId", "Employee", "DepartmentId")));

    private static Mock<IGqlDbRepository> Repository(params BsonValue[] values)
    {
        var repo = new Mock<IGqlDbRepository>(MockBehavior.Strict);
        repo.Setup(r => r.GetAccessLookupValuesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(values.ToList());
        return repo;
    }

    private static AccessLookupStep Step(Mock<IGqlDbRepository> repo, HttpContext? httpContext)
    {
        var principals = new Mock<IAccessPrincipalAccessor>();
        principals.Setup(p => p.Current).Returns(Principal);
        var http = new Mock<IHttpContextAccessor>();
        http.Setup(h => h.HttpContext).Returns(httpContext);
        return new AccessLookupStep(new GatewayAccessLookupRunner(repo.Object), principals.Object, http.Object, NullLoggerFactory.Instance);
    }

    private static void VerifyLookups(Mock<IGqlDbRepository> repo, int times) =>
        repo.Verify(r => r.GetAccessLookupValuesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Exactly(times));

    private static PolicyRule FirstRule(SchemaDefinitionExtended schema) => schema.Policies[0].RuleGroup.Rules[0];

    // ---------- step ----------

    [Fact]
    public async Task Step_NoLookups_ReturnsSameEntity_NoRepositoryCall()
    {
        var plain = Allow(PolicyOperation.READ, new PolicyRule { LeftSource = ConditionSource.SCHEMA_FIELD, LeftOperand = "DepartmentId", Operator = PolicyOperator.EQUAL, RightSource = ConditionSource.STATIC_VALUE, StaticValue = "d1" });
        var entity = new EntityModel(Employee(plain), null);
        var repo = new Mock<IGqlDbRepository>(MockBehavior.Strict);
        var httpContext = new DefaultHttpContext();

        var result = await Step(repo, httpContext).ResolveAsync(entity, [PolicyOperation.READ], CancellationToken.None);

        result.Should().BeSameAs(entity);
        result.Schema.Should().BeSameAs(entity.Schema);
        repo.VerifyNoOtherCalls();
        httpContext.Items.Should().BeEmpty("a schema without lookup rules leaves nothing in the request");
    }

    [Fact]
    public async Task Step_LookupsForOtherOperationsOnly_ReturnsSameEntity_NoRepositoryCall()
    {
        var entity = new EntityModel(SelfLookupEmployee(), null);
        var repo = new Mock<IGqlDbRepository>(MockBehavior.Strict);

        var result = await Step(repo, new DefaultHttpContext()).ResolveAsync(entity, [PolicyOperation.DELETE], CancellationToken.None);

        result.Should().BeSameAs(entity);
        repo.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Step_SameRequest_SameSchema_OneLookup()
    {
        var schema = SelfLookupEmployee();
        var repo = Repository("d1", "d2");
        var step = Step(repo, new DefaultHttpContext());

        var first = await step.ResolveAsync(new EntityModel(schema, null), [PolicyOperation.READ], CancellationToken.None);
        var second = await step.ResolveAsync(new EntityModel(schema, null), [PolicyOperation.READ], CancellationToken.None);

        VerifyLookups(repo, 1);
        first.Schema.Should().NotBeSameAs(schema, "the cached schema is never modified");
        FirstRule(schema).Resolution.Should().BeNull();
        FirstRule(first.Schema).Resolution!.Outcome.Should().Be(LookupOutcome.Values);
        FirstRule(first.Schema).Resolution!.Values.Should().Equal(new BsonString("d1"), new BsonString("d2"));
        second.Schema.Should().BeSameAs(first.Schema, "the second call in the request reuses the first resolution");
    }

    [Fact]
    public async Task Step_SameRequest_OperationsInAnyOrder_OneLookup()
    {
        var schema = Employee(Allow(PolicyOperation.READ, Lookup("DepartmentId", "Employee", "DepartmentId")), Allow(PolicyOperation.EDIT, Lookup("DepartmentId", "Employee", "DepartmentId")));
        var repo = Repository("d1");
        var step = Step(repo, new DefaultHttpContext());

        var first = await step.ResolveAsync(new EntityModel(schema, null), [PolicyOperation.EDIT, PolicyOperation.READ], CancellationToken.None);
        var second = await step.ResolveAsync(new EntityModel(schema, null), [PolicyOperation.READ, PolicyOperation.EDIT], CancellationToken.None);

        VerifyLookups(repo, 1);
        second.Schema.Should().BeSameAs(first.Schema);
    }

    [Fact]
    public async Task Step_SameRequest_ConcurrentCalls_OneLookup()
    {
        // GraphQL may run a request's root fields concurrently: they share the lookup in flight.
        var schema = SelfLookupEmployee();
        var gate = new TaskCompletionSource<IReadOnlyList<BsonValue>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var repo = new Mock<IGqlDbRepository>(MockBehavior.Strict);
        repo.Setup(r => r.GetAccessLookupValuesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Returns(gate.Task);
        var httpContext = new DefaultHttpContext();
        // DefaultHttpContext creates Items lazily and is not thread-safe; in a real request the pipeline
        // has created it before resolvers run, so do the same here rather than race its first read.
        _ = httpContext.Items;
        var step = Step(repo, httpContext);

        var calls = Enumerable.Range(0, 4)
            .Select(_ => Task.Run(() => step.ResolveAsync(new EntityModel(schema, null), [PolicyOperation.READ], CancellationToken.None)))
            .ToList();
        await Task.Delay(50);
        gate.SetResult([new BsonString("d1")]);
        var results = await Task.WhenAll(calls);

        VerifyLookups(repo, 1);
        results.Select(r => r.Schema).Distinct().Should().ContainSingle();
    }

    [Fact]
    public async Task Step_SameRequest_DifferentOperations_ResolvedSeparately()
    {
        var schema = Employee(Allow(PolicyOperation.READ, Lookup("DepartmentId", "Employee", "DepartmentId")), Allow(PolicyOperation.EDIT, Lookup("DepartmentId", "Employee", "DepartmentId")));
        var repo = Repository("d1");
        var step = Step(repo, new DefaultHttpContext());

        var read = await step.ResolveAsync(new EntityModel(schema, null), [PolicyOperation.READ], CancellationToken.None);
        var edit = await step.ResolveAsync(new EntityModel(schema, null), [PolicyOperation.EDIT], CancellationToken.None);

        VerifyLookups(repo, 2);
        edit.Schema.Should().NotBeSameAs(read.Schema);
    }

    [Fact]
    public async Task Step_TwoRequests_EachLooksUp()
    {
        var schema = SelfLookupEmployee();
        var repo = Repository("d1");

        await Step(repo, new DefaultHttpContext()).ResolveAsync(new EntityModel(schema, null), [PolicyOperation.READ], CancellationToken.None);
        await Step(repo, new DefaultHttpContext()).ResolveAsync(new EntityModel(schema, null), [PolicyOperation.READ], CancellationToken.None);

        VerifyLookups(repo, 2);
    }

    [Fact]
    public async Task Step_NoHttpContext_NoMemo_ResolvesEachCall()
    {
        var schema = SelfLookupEmployee();
        var repo = Repository("d1");
        var step = Step(repo, httpContext: null);

        var first = await step.ResolveAsync(new EntityModel(schema, null), [PolicyOperation.READ], CancellationToken.None);
        var second = await step.ResolveAsync(new EntityModel(schema, null), [PolicyOperation.READ], CancellationToken.None);

        VerifyLookups(repo, 2);
        FirstRule(first.Schema).Resolution!.Outcome.Should().Be(LookupOutcome.Values);
        FirstRule(second.Schema).Resolution!.Outcome.Should().Be(LookupOutcome.Values);
    }

    [Fact]
    public async Task Step_KeepsTheRestOfTheEntity()
    {
        var schema = SelfLookupEmployee();
        var dtos = new Dictionary<string, SchemaDefinitionExtended>();
        var targets = AccessLookupTargets.Build(schema, [schema]);
        var entity = new EntityModel(schema, null, dtos, targets);

        var result = await Step(Repository("d1"), new DefaultHttpContext()).ResolveAsync(entity, [PolicyOperation.READ], CancellationToken.None);

        result.Schema.Should().NotBeSameAs(schema);
        result.References.Should().BeNull();
        result.Dtos.Should().BeSameAs(dtos);
        result.LookupTargets.Should().BeSameAs(targets);
    }

    [Fact]
    public async Task Step_NoLookupTargets_ChecksAgainstTheSchemaItself_OtherTargetsNeverMatch_NoQuery()
    {
        // Department is not the schema itself, and the entity carries no targets: the rule never matches, no lookup is run.
        var schema = Employee(Allow(PolicyOperation.READ, Lookup("DepartmentId", "Department")));
        var repo = new Mock<IGqlDbRepository>(MockBehavior.Strict);

        var result = await Step(repo, new DefaultHttpContext()).ResolveAsync(new EntityModel(schema, null), [PolicyOperation.READ], CancellationToken.None);

        FirstRule(result.Schema).Resolution.Should().BeSameAs(LookupResolution.Never);
        repo.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Step_UsesTheEntitysLookupTargets()
    {
        var schema = Employee(Allow(PolicyOperation.READ, Lookup("DepartmentId", "Department")));
        var department = new SchemaDefinitionExtended
        {
            ItemId = "id-Department",
            SchemaName = "Department",
            SchemaType = SchemaType.Entity,
            CollectionName = "Departments",
            Fields = [new FieldDefinitionResponse { Name = "Name", Type = "String" }],
        };
        var repo = Repository("d1");

        var result = await Step(repo, new DefaultHttpContext()).ResolveAsync(
            new EntityModel(schema, null, null, AccessLookupTargets.Build(schema, [schema, department])), [PolicyOperation.READ], CancellationToken.None);

        FirstRule(result.Schema).Resolution!.Outcome.Should().Be(LookupOutcome.Values);
        repo.Verify(r => r.GetAccessLookupValuesAsync("Departments", "_id", It.IsAny<BsonDocument>(), AccessLookupResolver.QueryLimit, false, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Step_RepositoryFails_RequestFails()
    {
        var repo = new Mock<IGqlDbRepository>();
        repo.Setup(r => r.GetAccessLookupValuesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DataSourceUnavailableException("down"));

        var act = () => Step(repo, new DefaultHttpContext()).ResolveAsync(new EntityModel(SelfLookupEmployee(), null), [PolicyOperation.READ], CancellationToken.None);

        await act.Should().ThrowAsync<DataSourceUnavailableException>();
    }

    [Fact]
    public async Task Step_RepositoryWithoutLookupSupport_RequestFails()
    {
        // A repository that doesn't implement the lookup refuses it (the interface default), never skips the rule.
        var repo = new Mock<IGqlDbRepository> { CallBase = true };

        var act = () => Step(repo, new DefaultHttpContext()).ResolveAsync(new EntityModel(SelfLookupEmployee(), null), [PolicyOperation.READ], CancellationToken.None);

        await act.Should().ThrowAsync<NotSupportedException>();
    }

    // ---------- runner ----------

    [Fact]
    public async Task Runner_PassesTheQuery_DefaultDatabaseForSystemTargets()
    {
        var repo = Repository("v");
        var runner = new GatewayAccessLookupRunner(repo.Object);
        var match = new BsonDocument("A", 1);
        using var cts = new CancellationTokenSource();

        var tenant = await runner.RunAsync(new AccessLookupQuery("Departments", "Code", false, match, 7), cts.Token);
        var system = await runner.RunAsync(new AccessLookupQuery("Users", "_id", true, match, 9), cts.Token);

        tenant.Should().Equal(new BsonString("v"));
        system.Should().Equal(new BsonString("v"));
        repo.Verify(r => r.GetAccessLookupValuesAsync("Departments", "Code", match, 7, false, cts.Token), Times.Once);
        repo.Verify(r => r.GetAccessLookupValuesAsync("Users", "_id", match, 9, true, cts.Token), Times.Once);
    }

    private const string CustomTenant = "t-custom";

    /// <summary>A repository for a tenant on a custom data source: its own records in <paramref name="custom"/>, the platform's in <paramref name="byDefault"/>.</summary>
    private static GqlDbRepository CustomDataSourceRepository(IMongoDatabase byDefault, IMongoDatabase custom)
    {
        var provider = new Mock<IDbContextProvider>();
        provider.Setup(p => p.GetDatabase(It.IsAny<string>())).Returns(byDefault);
        var cache = new Mock<ICacheClient>();
        cache.Setup(c => c.GetHashValueAsync(It.IsAny<string>())).ReturnsAsync(
        [
            new HashEntry("DbConnectionSecretId", "secret-1"), new HashEntry("DatabaseName", "byo"),
            new HashEntry("ConnectionType", "Custom"), new HashEntry("Version", "1")
        ]);
        var clientCache = new Mock<IDataSourceClientCache>();
        clientCache.Setup(c => c.GetAsync(CustomTenant, "secret-1", "1", "byo", It.IsAny<CancellationToken>())).ReturnsAsync(custom);
        return new GqlDbRepository(provider.Object, cache.Object, clientCache.Object, Mock.Of<IDataSourceConfigStore>());
    }

    [Fact]
    public async Task Runner_SystemTarget_UsesDefaultDatabase_OnCustomDataSource()
    {
        var byDefault = _fixture.CreateDatabase();
        var custom = _fixture.CreateDatabase();
        // The same collection name in both databases, with different rows.
        await byDefault.GetCollection<BsonDocument>("Users").InsertManyAsync(
        [
            new BsonDocument { { "_id", "u1" }, { "Dept", "platform-a" } },
            new BsonDocument { { "_id", "u2" }, { "Dept", "platform-a" } },
            new BsonDocument { { "_id", "u3" }, { "Dept", "platform-b" } },
        ]);
        await custom.GetCollection<BsonDocument>("Users").InsertManyAsync(
        [
            new BsonDocument { { "_id", "x1" }, { "Dept", "tenant-z" } },
        ]);
        BlocksContext.SetContext(null);
        RequestContextAccessor.Current = new RequestContext { TenantId = CustomTenant };
        try
        {
            var runner = new GatewayAccessLookupRunner(CustomDataSourceRepository(byDefault, custom));
            var all = new BsonDocument();

            var system = await runner.RunAsync(new AccessLookupQuery("Users", "Dept", true, all, 10), CancellationToken.None);
            var tenant = await runner.RunAsync(new AccessLookupQuery("Users", "Dept", false, all, 10), CancellationToken.None);

            system.Select(v => v.AsString).Should().BeEquivalentTo(["platform-a", "platform-b"], "a system entity's rows are in the tenant's default database");
            tenant.Select(v => v.AsString).Should().Equal("tenant-z");
        }
        finally
        {
            RequestContextAccessor.Clear();
        }
    }

    [Fact]
    public async Task Repository_AccessLookup_MatchesGroupsAndLimits()
    {
        var db = _fixture.CreateDatabase();
        await db.GetCollection<BsonDocument>("Employees").InsertManyAsync(
        [
            new BsonDocument { { "_id", "e1" }, { "Dept", "a" }, { "Active", true } },
            new BsonDocument { { "_id", "e2" }, { "Dept", "a" }, { "Active", true } },
            new BsonDocument { { "_id", "e3" }, { "Dept", "b" }, { "Active", true } },
            new BsonDocument { { "_id", "e4" }, { "Dept", "c" }, { "Active", false } },
        ]);
        BlocksContext.SetContext(null);
        RequestContextAccessor.Clear();
        var provider = new Mock<IDbContextProvider>();
        provider.Setup(p => p.GetDatabase(It.IsAny<string>())).Returns(db);
        IGqlDbRepository repo = new GqlDbRepository(provider.Object, Mock.Of<ICacheClient>(), Mock.Of<IDataSourceClientCache>(), Mock.Of<IDataSourceConfigStore>());
        var active = new BsonDocument("Active", true);

        var values = await repo.GetAccessLookupValuesAsync("Employees", "Dept", active, 10, defaultDatabase: false);
        var limited = await repo.GetAccessLookupValuesAsync("Employees", "Dept", active, 1, defaultDatabase: false);
        var inDefault = await repo.GetAccessLookupValuesAsync("Employees", "Dept", active, 10, defaultDatabase: true);

        values.Select(v => v.AsString).Should().BeEquivalentTo(["a", "b"], "each value once, only matching rows");
        limited.Should().HaveCount(1);
        inDefault.Select(v => v.AsString).Should().BeEquivalentTo(["a", "b"]);
    }

    // ---------- entity views and REST entity models ----------

    private static SchemaDefinition Definition(string name, bool system = false, params FieldDefinition[] fields) => new()
    {
        ItemId = $"id-{name}",
        SchemaName = name,
        CollectionName = $"{name}s",
        SchemaType = SchemaType.Entity,
        IsSystemEntity = system,
        Fields = [.. fields],
    };

    private static FieldDefinition Field(string name, string type = "String") => new() { Name = name, Type = type };

    /// <summary>
    /// Employee's policy looks into the system entity User (top level) and the tenant entity Department (in a nested
    /// group); Department nests the DTO Site. Unrelated is an entity no rule points at.
    /// </summary>
    private static SchemaSource PolicySource()
    {
        var policy = Allow(PolicyOperation.READ, Lookup("ManagerId", "User"));
        policy.SchemaId = "id-Employee";
        policy.SchemaName = "Employee";
        policy.RuleGroup.NestedGroups = [new PolicyRuleGroup { Rules = [Lookup("DepartmentId", "Department")] }];
        return new SchemaSource
        {
            SchemaDefinitions =
            [
                Definition("Employee", false, Field("ManagerId"), Field("DepartmentId")),
                Definition("Department", false, Field("Name"), Field("Location", "Site")),
                new SchemaDefinition { ItemId = "id-Site", SchemaName = "Site", CollectionName = "Sites", SchemaType = SchemaType.Dto, Fields = [Field("City")] },
                Definition("Unrelated", false, Field("X")),
            ],
            DataAccessPolicies = [policy],
            SystemEntitySchemas = [Definition("User", true, Field("Email")), Definition("Role", true, Field("Name"))],
        };
    }

    [Fact]
    public void EntityView_IncludesPolicyLookupTargets()
    {
        var views = EntityViewBuilder.Build(PolicySource());

        var employee = views.Single(v => v.SchemaName == "Employee").Source;
        employee.SchemaDefinitions.Select(s => s.SchemaName).Should().BeEquivalentTo(["Employee", "Department", "Site"]);
        employee.SystemEntitySchemas.Select(s => s.SchemaName).Should().Equal("User");
        employee.DataAccessPolicies.Select(p => p.SchemaId).Should().Equal("id-Employee");

        // A target brings no lookups of its own.
        var department = views.Single(v => v.SchemaName == "Department").Source;
        department.SchemaDefinitions.Select(s => s.SchemaName).Should().BeEquivalentTo(["Department", "Site"]);
        department.SystemEntitySchemas.Should().BeEmpty();
    }

    [Fact]
    public async Task SchemaAssembler_DraftSource_HasTheSystemEntitiesPoliciesLookInto()
    {
        var db = _fixture.CreateDatabase();
        BlocksTestContext.Set();
        var source = PolicySource();
        await db.GetCollection<SchemaDefinition>("SchemaDefinitions").InsertManyAsync([.. source.SchemaDefinitions, .. source.SystemEntitySchemas]);
        await db.GetCollection<DataAccessPolicy>("DataAccessPolicys").InsertManyAsync(source.DataAccessPolicies);
        var provider = new Mock<IDbContextProvider>();
        provider.Setup(p => p.GetDatabase()).Returns(db);
        provider.Setup(p => p.GetDatabase(It.IsAny<string>())).Returns(db);
        provider.Setup(p => p.GetDatabase(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>())).Returns(db);

        var draft = await new SchemaAssembler(new DbRepository(provider.Object, new Mock<IBlocksSecret>().Object)).ReadDraftSourceAsync("tenant-1");

        draft.SystemEntitySchemas.Select(s => s.SchemaName).Should().Equal("User");
    }

    private static EntityModelProvider ModelProvider(SchemaSource full)
    {
        BlocksTestContext.Set();
        var versions = new Mock<ISchemaVersionStore>();
        versions.Setup(v => v.GetCachedAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(5L);
        var views = new Mock<IEntityViewStore>();
        views.Setup(v => v.HasVersionAsync(It.IsAny<string>(), It.IsAny<long>())).ReturnsAsync(true);
        views.Setup(v => v.LoadAsync(It.IsAny<string>(), It.IsAny<long>(), It.IsAny<string>()))
            .ReturnsAsync((string _, long _, string name) => EntityViewBuilder.Build(full).Where(v => v.SchemaName == name).Select(v => v.Source).FirstOrDefault());
        var snapshots = new Mock<ISchemaSnapshotStore>();
        snapshots.Setup(s => s.LoadAsync(It.IsAny<string>(), It.IsAny<long>(), It.IsAny<CancellationToken>())).ReturnsAsync(full);
        return new EntityModelProvider(versions.Object, views.Object, snapshots.Object,
            Options.Create(new EntityViewCacheOptions()), NullLogger<EntityModelProvider>.Instance);
    }

    [Fact]
    public async Task EntityModel_FromView_CarriesLookupTargets_OfTheSchemaItHolds()
    {
        using var provider = ModelProvider(PolicySource());

        var model = await provider.GetAsync("tenant-1", "Employee");

        model!.LookupTargets.Should().NotBeNull();
        var policy = model.Schema.Policies.Single(p => p.RuleGroup.Rules.Count > 0);
        var user = model.LookupTargets!.Find(model.Schema, policy.RuleGroup.Rules[0]);
        var department = model.LookupTargets.Find(model.Schema, policy.RuleGroup.NestedGroups[0].Rules[0]);
        department.Should().NotBeNull();
        department!.InvalidReason.Should().BeNull();
        department.CollectionName.Should().Be("Departments");
        department.IsSystemEntity.Should().BeFalse();
        user.Should().NotBeNull();
        user!.InvalidReason.Should().BeNull();
        user.CollectionName.Should().Be("Users");
        user.IsSystemEntity.Should().BeTrue();
    }

    [Fact]
    public async Task EntityModel_WithoutLookupRules_HasNoLookupTargets()
    {
        using var provider = ModelProvider(PolicySource());

        var model = await provider.GetAsync("tenant-1", "Department");

        model!.LookupTargets.Should().BeNull();
    }
}
