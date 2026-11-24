using System.Text.Encodings.Web;
using System.Text.Json;
using Blocks.Genesis;
using Blocks.Genesis.DataAccess.Rules;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.DataSources;
using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Mappers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Models.Export;
using DataGateway.DomainService.Models.Responses;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Services;
using DataGateway.DomainService.Validators;
using DataGateway.DomainService.Tests.Infrastructure;
using FluentAssertions;
using FluentValidation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;

namespace DataGateway.DomainService.Tests;

/// <summary>
/// Saving cross-schema access rules (EXISTS_IN / NOT_EXISTS_IN) through the gateway policy API and schema import
/// (design sections 8 and 9): both run the same checks, the switch <c>DataGateway:CrossSchemaAccessRules</c> decides
/// where they may be saved, and every existing policy saves and imports exactly as before.
/// </summary>
[Collection("Mongo")]
public class CrossSchemaPolicySaveTests
{
    private const string Tenant = "tenant-1";
    private readonly IMongoDatabase _db;
    private readonly DbRepository _repository;
    private readonly Level _level = new(CrossSchemaAccessLevel.Off);

    public CrossSchemaPolicySaveTests(MongoFixture fixture)
    {
        _db = fixture.CreateDatabase();
        var contextProvider = new Mock<IDbContextProvider>();
        contextProvider.Setup(p => p.GetDatabase(It.IsAny<string>())).Returns(_db);
        contextProvider.Setup(p => p.GetDatabase()).Returns(_db);
        _repository = new DbRepository(contextProvider.Object, Mock.Of<IBlocksSecret>());
        BlocksTestContext.Set(tenantId: Tenant);
    }

    // ── Fixtures ──

    /// <summary>A switch the test can flip, read the way the services read it (no restart).</summary>
    private sealed class Level(CrossSchemaAccessLevel value) : IOptionsMonitor<CrossSchemaAccessOptions>
    {
        public CrossSchemaAccessLevel Value { get; set; } = value;
        public CrossSchemaAccessOptions CurrentValue => new() { CrossSchemaAccessRules = Value };
        public CrossSchemaAccessOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<CrossSchemaAccessOptions, string?> listener) => null;
    }

    private static FieldDefinition Field(string name, string type = "String", bool array = false) => new() { Name = name, Type = type, IsArray = array };

    private static SchemaDefinition Schema(string id, string name, bool system = false, params FieldDefinition[] fields) => new()
    {
        ItemId = id, SchemaName = name, CollectionName = name + "s", SchemaType = SchemaType.Entity, IsSystemEntity = system, Fields = [.. fields],
    };

    private static SchemaDefinition Employee() => Schema("sch-employee", "Employee", false, Field("UserId"), Field("DepartmentId"), Field("Salary", "Int"), Field("Name"));

    private Task SeedAsync() => _db.GetCollection<SchemaDefinition>("SchemaDefinitions").InsertManyAsync(
    [
        Employee(),
        Schema("sch-department", "Department", false, Field("Name"), Field("MemberUserIds", array: true)),
        Schema("sch-user", "User", true, Field("Email"), Field("Password")),
        Schema("sch-role", "Role", true, Field("Name"), Field("Slug")),
    ]);

    private static PolicyRule Where(string field, string authName) =>
        new() { LeftSource = ConditionSource.SCHEMA_FIELD, LeftOperand = field, Operator = PolicyOperator.EQUAL, RightSource = ConditionSource.AUTH, RightOperand = authName };

    private static PolicyRuleGroup Lookup(string left, string schema, string field, PolicyRule? where = null, PolicyOperator op = PolicyOperator.EXISTS_IN) => new()
    {
        Rules =
        [
            new PolicyRule
            {
                LeftSource = ConditionSource.SCHEMA_FIELD, LeftOperand = left, Operator = op,
                Reference = new PolicyReference
                {
                    SchemaName = schema, FieldName = field,
                    Filter = where is null ? null : new PolicyRuleGroup { Rules = [where] },
                },
            },
        ],
    };

    /// <summary>The driving case: a user sees the employees of their own departments.</summary>
    private static PolicyRuleGroup EmployeeRule() => Lookup("DepartmentId", "Employee", "DepartmentId", Where("UserId", "UserId"));

    private static CreateDataAccessPolicyRequest Create(PolicyRuleGroup rules, bool allow = true, string schemaId = "sch-employee", string schemaName = "Employee") => new()
    {
        PolicyName = "Same department", SchemaId = schemaId, SchemaName = schemaName,
        PolicyType = PolicyType.RLS, Operation = PolicyOperation.READ, RuleGroup = rules, IsAllowPolicy = allow,
    };

    private static RequestValidator Validators()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IValidator<CreateDataAccessPolicyRequest>, CreateDataAccessPolicyRequestValidator>();
        services.AddSingleton<IValidator<UpdateDataAccessPolicyRequest>, UpdateDataAccessPolicyRequestValidator>();
        return new RequestValidator(services.BuildServiceProvider());
    }

    private DataAccessService Service(IOptionsMonitor<CrossSchemaAccessOptions>? level = null) =>
        new(_repository, Validators(), Mock.Of<ISchemaChangeLogService>(), null, level ?? _level);

    private SchemaImportService Import(IOptionsMonitor<CrossSchemaAccessOptions>? level = null) =>
        new(Mock.Of<IMessageClient>(), _repository, NullLogger<SchemaImportService>.Instance, new SchemaImportValidator(_repository), level ?? _level);

    private static readonly JsonSerializerOptions ExportJson = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private Task<int> ImportAsync(SchemaImportService import, IEnumerable<SchemaExportDocument> documents) =>
        import.ProcessImportAsync(new SchemaImportEvent { FileId = "f", ProjectKey = Tenant }, JsonSerializer.SerializeToUtf8Bytes(documents.ToList(), ExportJson));

    private static SchemaExportDocument EmployeeDocument(PolicyRuleGroup rules, bool allow = true) => new()
    {
        SchemaName = "Employee", CollectionName = "Employees", SchemaType = SchemaType.Entity,
        Fields =
        [
            new ExportFieldDefinition { Name = "UserId", Type = "String" },
            new ExportFieldDefinition { Name = "DepartmentId", Type = "String" },
            new ExportFieldDefinition { Name = "Salary", Type = "Int" },
            new ExportFieldDefinition { Name = "Name", Type = "String" },
        ],
        RowLevelPolicies = [new ExportAccessPolicy { PolicyName = "Same department", PolicyType = PolicyType.RLS, Operation = PolicyOperation.READ, RuleGroup = rules, IsAllowPolicy = allow }],
    };

    private static List<string> Messages(ServiceResponse<ActionResponse> response) =>
        response.Errors?.Select(e => e.ErrorMessage).ToList() ?? [];

    private Task<List<DataAccessPolicy>> StoredPoliciesAsync() =>
        _repository.GetItemsAsync<DataAccessPolicy, DataAccessPolicy>(Builders<DataAccessPolicy>.Filter.Empty, databaseName: Tenant);

    // ── The policy API ──

    [Fact]
    public async Task Create_ExistsIn_LevelOff_Refused()
    {
        await SeedAsync();

        var response = await Service().CreateDataAccessPolicyAsync(Create(EmployeeRule()));

        response.IsSuccess.Should().BeFalse();
        response.HttpStatusCode.Should().Be(400);
        Messages(response).Should().Equal(PolicyLookupRuleCheck.NotAvailableMessage);
        (await StoredPoliciesAsync()).Should().BeEmpty();

        // Unconfigured is Off too.
        var unconfigured = new DataAccessService(_repository, Validators(), Mock.Of<ISchemaChangeLogService>());
        Messages(await unconfigured.CreateDataAccessPolicyAsync(Create(EmployeeRule()))).Should().Equal(PolicyLookupRuleCheck.NotAvailableMessage);
    }

    [Fact]
    public async Task Create_EmployeeRule_TenantSchemas_Saved()
    {
        await SeedAsync();
        _level.Value = CrossSchemaAccessLevel.TenantSchemas;
        var service = Service();

        var response = await service.CreateDataAccessPolicyAsync(Create(EmployeeRule()));

        response.IsSuccess.Should().BeTrue(string.Join(" | ", Messages(response)));
        var stored = (await StoredPoliciesAsync()).Should().ContainSingle().Subject;
        stored.RuleGroup.ToJson().Should().Be(EmployeeRule().ToJson());

        // Membership kept on Department, and a permitted system entity: both need only TenantSchemas.
        (await service.CreateDataAccessPolicyAsync(Create(Lookup("DepartmentId", "Department", "ItemId", Where("MemberUserIds", "UserId"))))).IsSuccess.Should().BeTrue();
        (await service.CreateDataAccessPolicyAsync(Create(Lookup("UserId", "User", "ItemId", Where("Email", "Email"))))).IsSuccess.Should().BeTrue();

        // An unknown target and a secret are refused.
        Messages(await service.CreateDataAccessPolicyAsync(Create(Lookup("UserId", "Nowhere", "ItemId"))))
            .Should().Equal("looks into schema 'Nowhere', which does not exist");
        Messages(await service.CreateDataAccessPolicyAsync(Create(Lookup("UserId", "User", "ItemId", Where("Password", "Email")))))
            .Should().Equal("has a filter on 'Password', which isn't a property of 'User'");
        (await StoredPoliciesAsync()).Should().HaveCount(3);
    }

    [Fact]
    public async Task Update_AppliesTheSameChecksToTheChangedPolicy()
    {
        await SeedAsync();
        _level.Value = CrossSchemaAccessLevel.TenantSchemas;
        var service = Service();
        var plain = new PolicyRuleGroup { Rules = [new PolicyRule { LeftOperand = "Name", Operator = PolicyOperator.EQUAL, StaticValue = "x" }] };
        var deny = (await service.CreateDataAccessPolicyAsync(Create(plain, allow: false))).Data!.ItemId;
        var allow = (await service.CreateDataAccessPolicyAsync(Create(plain))).Data!.ItemId;

        // The stored policy denies: a lookup rule may not be added to it.
        Messages(await service.UpdateDataAccessPolicyAsync(new UpdateDataAccessPolicyRequest { ItemId = deny, RuleGroup = EmployeeRule() }))
            .Should().Equal(PolicyLookupRuleCheck.AllowOnlyMessage);
        Messages(await service.UpdateDataAccessPolicyAsync(new UpdateDataAccessPolicyRequest { ItemId = allow, RuleGroup = Lookup("Salary", "Department", "Name") }))
            .Should().ContainSingle().Which.Should().StartWith("looks into 'Department.Name': ");
        (await service.UpdateDataAccessPolicyAsync(new UpdateDataAccessPolicyRequest { ItemId = allow, RuleGroup = EmployeeRule() })).IsSuccess.Should().BeTrue();

        // Switched off again: the stored lookup rule can't be saved, not even with only a new name.
        _level.Value = CrossSchemaAccessLevel.Off;
        var rename = await service.UpdateDataAccessPolicyAsync(new UpdateDataAccessPolicyRequest { ItemId = allow, PolicyName = "Renamed" });
        rename.HttpStatusCode.Should().Be(400);
        Messages(rename).Should().Equal(PolicyLookupRuleCheck.NotAvailableMessage);
    }

    [Fact]
    public async Task Create_ExistsIn_InDenyPolicy_Refused()
    {
        await SeedAsync();
        _level.Value = CrossSchemaAccessLevel.AllSchemas;

        var response = await Service().CreateDataAccessPolicyAsync(Create(EmployeeRule(), allow: false));

        response.IsSuccess.Should().BeFalse();
        response.HttpStatusCode.Should().Be(400);
        Messages(response).Should().Equal(PolicyLookupRuleCheck.AllowOnlyMessage);
        (await StoredPoliciesAsync()).Should().BeEmpty();

        // NOT_EXISTS_IN too, and the request validator alone refuses it (no database needed).
        var notExists = Create(Lookup("DepartmentId", "Department", "ItemId", op: PolicyOperator.NOT_EXISTS_IN), allow: false);
        new CreateDataAccessPolicyRequestValidator().Validate(notExists).Errors.Select(e => e.ErrorMessage)
            .Should().Equal(PolicyLookupRuleCheck.AllowOnlyMessage);
    }

    [Fact]
    public async Task Create_ExistsIn_OnSystemSchema_RequiresAllSchemas()
    {
        await SeedAsync();
        var service = Service();
        var onUser = Create(Lookup("Email", "Role", "Name"), schemaId: "sch-user", schemaName: "User");

        _level.Value = CrossSchemaAccessLevel.TenantSchemas;
        Messages(await service.CreateDataAccessPolicyAsync(onUser)).Should().Equal(PolicyLookupRuleCheck.NotAvailableMessage);

        _level.Value = CrossSchemaAccessLevel.AllSchemas;
        (await service.CreateDataAccessPolicyAsync(onUser)).IsSuccess.Should().BeTrue();

        // A policy on a system schema may only look into system schemas.
        var intoTenant = await service.CreateDataAccessPolicyAsync(Create(Lookup("Email", "Employee", "Name"), schemaId: "sch-user", schemaName: "User"));
        intoTenant.HttpStatusCode.Should().Be(400);
        Messages(intoTenant).Should().Equal(PolicyLookupRuleCheck.SystemOnlyMessage);
        (await StoredPoliciesAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task Create_TargetFieldTypeMismatch_Refused()
    {
        await SeedAsync();
        _level.Value = CrossSchemaAccessLevel.TenantSchemas;

        var response = await Service().CreateDataAccessPolicyAsync(Create(Lookup("Salary", "Department", "Name")));

        response.IsSuccess.Should().BeFalse();
        response.HttpStatusCode.Should().Be(400);
        Messages(response).Should().ContainSingle().Which.Should().StartWith("looks into 'Department.Name': ");
        (await StoredPoliciesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Create_SeveralProblems_AllReturned()
    {
        await SeedAsync();   // Off: not available, and the target doesn't fit either
        var rules = Lookup("Salary", "Department", "Name");
        rules.Rules.Add(Lookup("UserId", "Nowhere", "ItemId").Rules[0]);

        Messages(await Service().CreateDataAccessPolicyAsync(Create(rules))).Should().BeEquivalentTo(
            PolicyLookupRuleCheck.NotAvailableMessage,
            "looks into schema 'Nowhere', which does not exist",
            Messages(await Service(new Level(CrossSchemaAccessLevel.TenantSchemas)).CreateDataAccessPolicyAsync(Create(Lookup("Salary", "Department", "Name")))).Single());
    }

    // ── Import ──

    [Fact]
    public async Task Import_SameRefusalsAsApi()
    {
        await SeedAsync();
        var cases = new (string Name, CrossSchemaAccessLevel Level, PolicyRuleGroup Rules, bool Allow)[]
        {
            ("switched off", CrossSchemaAccessLevel.Off, EmployeeRule(), true),
            ("deny policy", CrossSchemaAccessLevel.TenantSchemas, EmployeeRule(), false),
            ("type mismatch", CrossSchemaAccessLevel.TenantSchemas, Lookup("Salary", "Department", "Name"), true),
            ("unknown target", CrossSchemaAccessLevel.TenantSchemas, Lookup("UserId", "Nowhere", "ItemId"), true),
            ("unknown Auth value in WHERE", CrossSchemaAccessLevel.TenantSchemas, Lookup("DepartmentId", "Department", "ItemId", Where("MemberUserIds", "Banana")), true),
            ("secret in WHERE", CrossSchemaAccessLevel.TenantSchemas, Lookup("UserId", "User", "ItemId", Where("Password", "Email")), true),
        };

        foreach (var (name, level, rules, allow) in cases)
        {
            _level.Value = level;
            var api = Messages(await Service().CreateDataAccessPolicyAsync(Create(rules, allow)));
            api.Should().NotBeEmpty(name);

            var import = () => ImportAsync(Import(), [EmployeeDocument(rules, allow)]);
            var errors = (await import.Should().ThrowAsync<SchemaImportValidationException>(name)).Which.Errors;

            errors.Select(e => e[(e.IndexOf(": ", StringComparison.Ordinal) + 2)..]).Should().BeEquivalentTo(api, name);
            errors.Should().OnlyContain(e => e.StartsWith("Document[0].RowLevelPolicy[Same department]"), name);
        }
        (await StoredPoliciesAsync()).Should().BeEmpty();
        (await _db.GetCollection<SchemaDefinition>("SchemaDefinitions").Find(s => s.SchemaName == "Employee").SingleAsync()).CollectionName.Should().Be("Employees");
    }

    [Fact]
    public async Task Import_TargetsTheFilesOwnSchemas()
    {
        _level.Value = CrossSchemaAccessLevel.TenantSchemas;
        var department = new SchemaExportDocument
        {
            SchemaName = "Team", CollectionName = "Teams", SchemaType = SchemaType.Entity,
            Fields = [new ExportFieldDefinition { Name = "MemberUserIds", Type = "String", IsArray = true }],
        };

        await ImportAsync(Import(), [EmployeeDocument(Lookup("DepartmentId", "Team", "ItemId", Where("MemberUserIds", "UserId"))), department]);

        (await StoredPoliciesAsync()).Should().ContainSingle().Which.RuleGroup.Rules[0].Reference!.SchemaName.Should().Be("Team");
    }

    // ── Existing policies ──

    /// <summary>One rule per existing operator, right sides of every kind, and groups nested 5 deep.</summary>
    private static PolicyRuleGroup EveryOperator()
    {
        object Value(PolicyOperator op) => op switch
        {
            PolicyOperator.IN or PolicyOperator.NOT_IN => new List<object> { "a", "b" },
            PolicyOperator.GREATER_THAN or PolicyOperator.GREATER_THAN_OR_EQUAL or PolicyOperator.LESS_THAN or PolicyOperator.LESS_THAN_OR_EQUAL => 5,
            PolicyOperator.REGEX or PolicyOperator.CONTAIN or PolicyOperator.NOT_CONTAIN => "^a.*",
            _ => "x",
        };
        var operators = Enum.GetValues<PolicyOperator>().Where(op => op is not (PolicyOperator.EXISTS_IN or PolicyOperator.NOT_EXISTS_IN)).ToList();
        operators.Should().HaveCount(15);

        PolicyRuleGroup Group(int depth)
        {
            var group = new PolicyRuleGroup
            {
                LogicalOperator = depth % 2 == 0 ? PolicyLogicalOperator.AND : PolicyLogicalOperator.OR,
                Rules = operators.Select(op => new PolicyRule
                {
                    LeftOperand = op is PolicyOperator.GREATER_THAN or PolicyOperator.GREATER_THAN_OR_EQUAL or PolicyOperator.LESS_THAN or PolicyOperator.LESS_THAN_OR_EQUAL ? "Salary" : "Name",
                    Operator = op, RightSource = ConditionSource.STATIC_VALUE, StaticValue = Value(op), Description = $"{op} at {depth}",
                }).ToList(),
            };
            group.Rules.Add(new PolicyRule { LeftOperand = "UserId", Operator = PolicyOperator.EQUAL, RightSource = ConditionSource.AUTH, RightOperand = "UserId" });
            group.Rules.Add(new PolicyRule { LeftSource = ConditionSource.AUTH, LeftOperand = "Roles", Operator = PolicyOperator.CONTAIN, StaticValue = "admin" });
            group.Rules.Add(new PolicyRule { LeftOperand = "Name", Operator = PolicyOperator.EQUAL, StaticValue = "{{auth.Email}}" });
            group.Rules.Add(new PolicyRule { LeftOperand = "Name", Operator = PolicyOperator.NOT_EQUAL, RightSource = ConditionSource.SCHEMA_FIELD, RightOperand = "DepartmentId" });
            if (depth < 5)
                group.NestedGroups.Add(Group(depth + 1));
            return group;
        }
        return Group(1);
    }

    [Fact]
    public async Task ExistingPolicies_SaveAndImportUnchanged()
    {
        await SeedAsync();
        var expected = EveryOperator().ToJson();
        expected.Should().NotContain("Reference");

        // The request validators: no depth limit for these rules, and no new message.
        new CreateDataAccessPolicyRequestValidator().Validate(Create(EveryOperator())).Errors.Should().BeEmpty();
        new UpdateDataAccessPolicyRequestValidator().Validate(new UpdateDataAccessPolicyRequest { ItemId = "x", RuleGroup = EveryOperator() }).Errors.Should().BeEmpty();
        var deeper = EveryOperator();
        var deepest = deeper;
        for (var i = 0; i < 4; i++) deepest = deepest.NestedGroups[0];
        deepest.NestedGroups.Add(EveryOperator());   // 10 deep
        new CreateDataAccessPolicyRequestValidator().Validate(Create(deeper)).Errors.Should().BeEmpty();

        // Every switch position, and an unconfigured service, save them the same way, allow and deny alike.
        var services = new[]
        {
            new DataAccessService(_repository, Validators(), Mock.Of<ISchemaChangeLogService>()),
            Service(new Level(CrossSchemaAccessLevel.Off)),
            Service(new Level(CrossSchemaAccessLevel.TenantSchemas)),
            Service(new Level(CrossSchemaAccessLevel.AllSchemas)),
        };
        foreach (var service in services)
        {
            foreach (var allow in new[] { true, false })
            {
                var created = await service.CreateDataAccessPolicyAsync(Create(EveryOperator(), allow));
                created.IsSuccess.Should().BeTrue(string.Join(" | ", Messages(created)));
                created.Message.Should().Be("Data_Access_Policy_Saved_Successfully");
                var updated = await service.UpdateDataAccessPolicyAsync(new UpdateDataAccessPolicyRequest { ItemId = created.Data!.ItemId, PolicyName = "Renamed", RuleGroup = EveryOperator() });
                updated.IsSuccess.Should().BeTrue(string.Join(" | ", Messages(updated)));
                updated.Message.Should().Be("Data_Access_Policy_Updated_Successfully");
            }
        }
        // A system schema's policies too.
        (await services[1].CreateDataAccessPolicyAsync(Create(new PolicyRuleGroup { Rules = [new PolicyRule { LeftOperand = "Email", StaticValue = "x" }] }, schemaId: "sch-user", schemaName: "User"))).IsSuccess.Should().BeTrue();

        var stored = await StoredPoliciesAsync();
        stored.Should().HaveCount(9);
        stored.Where(p => p.SchemaId == "sch-employee").Select(p => p.RuleGroup.ToJson()).Should().OnlyContain(json => json == expected);
        var raw = await _db.GetCollection<BsonDocument>(_db.ListCollectionNames().ToList().Single(n => n.Contains("Polic"))).Find(FilterDefinition<BsonDocument>.Empty).ToListAsync();
        raw.Should().OnlyContain(d => !d["RuleGroup"].ToString()!.Contains("Reference"));   // nothing new is stored

        // Import, with every switch position. An import file stores what JSON reads back (numbers as doubles), as before.
        var expectedImported = JsonSerializer.Deserialize<PolicyRuleGroup>(JsonSerializer.Serialize(EveryOperator()))!.ToJson();
        expectedImported.Should().NotBe(expected);
        foreach (var level in Enum.GetValues<CrossSchemaAccessLevel>())
        {
            var clsField = new ExportFieldDefinition { Name = "Salary", Type = "Int", AccessPolicies = [new ExportAccessPolicy { PolicyName = "Salary readers", PolicyType = PolicyType.CLS, Operation = PolicyOperation.READ, RuleGroup = EveryOperator(), IsAllowPolicy = true }] };
            var document = EmployeeDocument(EveryOperator(), allow: level != CrossSchemaAccessLevel.AllSchemas);
            document.Fields[2] = clsField;
            (await ImportAsync(Import(new Level(level)), [document])).Should().Be(1);
            var imported = (await StoredPoliciesAsync()).Where(p => p.SchemaName == "Employee").ToList();
            imported.Should().HaveCount(2);
            imported.Select(p => p.RuleGroup.ToJson()).Should().OnlyContain(json => json == expectedImported);
        }
        (await ImportAsync(new SchemaImportService(Mock.Of<IMessageClient>(), _repository, NullLogger<SchemaImportService>.Instance, new SchemaImportValidator(_repository)),
            [EmployeeDocument(EveryOperator())])).Should().Be(1);
    }

    [Fact]
    public void PolicyAuthNames_AreTheSharedList()
    {
        foreach (var name in PolicyLookupRuleCheck.AcceptedAuthNames)
        {
            PolicyAuthNames.IsAccepted(name).Should().BeTrue(name);
            PolicyAuthNames.IsAccepted(name.ToUpperInvariant()).Should().BeTrue(name);
        }
        // Matched ordinally after lower-casing, as the runtime reads them: no culture or case-folding look-alikes.
        foreach (var name in new[] { "Banana", "", "user id", "displayname", "phonenumber", "userıd", "ſub" })
            PolicyAuthNames.IsAccepted(name).Should().BeFalse(name);
        PolicyAuthNames.IsAccepted(null).Should().BeFalse();
    }

    // ── The switch ──

    [Fact]
    public async Task GatewayOptions_ExposesLevel()
    {
        var store = new Mock<IDataSourceConfigStore>();
        store.Setup(s => s.GetRootAsync(Tenant, false)).ReturnsAsync(new DataServiceConfiguration { CollectionNamePattern = "{SchemaName}" });
        var level = new Level(CrossSchemaAccessLevel.TenantSchemas);
        var service = new DataGatewayConfigurationService(store.Object, level);

        (await service.GetOptionsAsync())!.CrossSchemaAccessRules.Should().Be("TenantSchemas");
        level.Value = CrossSchemaAccessLevel.AllSchemas;
        (await service.GetOptionsAsync())!.CrossSchemaAccessRules.Should().Be("AllSchemas");
        level.Value = CrossSchemaAccessLevel.Off;
        var options = (await service.GetOptionsAsync())!;
        options.CrossSchemaAccessRules.Should().Be("Off");
        JsonSerializer.SerializeToElement(options).GetProperty("CrossSchemaAccessRules").GetString().Should().Be("Off");
        options.CollectionNamePattern.Should().Be("{SchemaName}");
    }

    [Fact]
    public void Switch_BoundFromConfiguration_ReloadsWithoutRestart()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddCrossSchemaAccessOptions();
        using var provider = services.BuildServiceProvider();
        var monitor = provider.GetRequiredService<IOptionsMonitor<CrossSchemaAccessOptions>>();

        monitor.CurrentValue.CrossSchemaAccessRules.Should().Be(CrossSchemaAccessLevel.Off);   // default

        configuration["DataGateway:CrossSchemaAccessRules"] = "TenantSchemas";
        configuration.Reload();
        monitor.CurrentValue.CrossSchemaAccessRules.Should().Be(CrossSchemaAccessLevel.TenantSchemas);

        configuration["DataGateway:CrossSchemaAccessRules"] = "allschemas";
        configuration.Reload();
        monitor.CurrentValue.CrossSchemaAccessRules.Should().Be(CrossSchemaAccessLevel.AllSchemas);

        // Anything that isn't one of the names stays closed.
        foreach (var wrong in new[] { "On", "1", "2", "", "Tenant" })
        {
            configuration["DataGateway:CrossSchemaAccessRules"] = wrong;
            configuration.Reload();
            monitor.CurrentValue.CrossSchemaAccessRules.Should().Be(CrossSchemaAccessLevel.Off, wrong);
        }
    }

    [Theory]
    [InlineData("TenantSchemas,AllSchemas")]
    [InlineData("TenantSchemas,TenantSchemas")]
    [InlineData("AllSchemas,")]
    [InlineData("AllSchemas, Off")]
    [InlineData("Off,AllSchemas")]
    public void Parse_AValueWithAComma_IsOff(string value) =>
        CrossSchemaAccessOptions.Parse(value).Should().Be(CrossSchemaAccessLevel.Off);

    [Theory]
    [InlineData(" TenantSchemas ", CrossSchemaAccessLevel.TenantSchemas)]
    [InlineData("ALLSCHEMAS", CrossSchemaAccessLevel.AllSchemas)]
    [InlineData("off", CrossSchemaAccessLevel.Off)]
    public void Parse_OneName_IgnoringCaseAndSpaces(string value, CrossSchemaAccessLevel expected) =>
        CrossSchemaAccessOptions.Parse(value).Should().Be(expected);

    // ── Export, import and snapshots carry Reference ──

    [Fact]
    public async Task ExportImport_RoundTripsReference()
    {
        await SeedAsync();
        _level.Value = CrossSchemaAccessLevel.TenantSchemas;
        var policy = new DataAccessPolicy
        {
            ItemId = "pol-1", PolicyName = "Same department", PolicyType = PolicyType.RLS, Operation = PolicyOperation.READ,
            SchemaName = "Employee", SchemaId = "sch-employee", RuleGroup = EmployeeRule(), IsAllowPolicy = true,
        };
        var exported = new List<SchemaDefinition> { Employee() }.MapToExportDocuments([policy], [], SchemaExportOption.AccessPolicies);
        var json = JsonSerializer.SerializeToUtf8Bytes(exported, ExportJson);
        System.Text.Encoding.UTF8.GetString(json).Should().Contain("\"Reference\"");

        await Import().ProcessImportAsync(new SchemaImportEvent { FileId = "f", ProjectKey = Tenant }, json);

        var imported = (await StoredPoliciesAsync()).Should().ContainSingle().Subject;
        imported.RuleGroup.ToJson().Should().Be(EmployeeRule().ToJson());
        imported.RuleGroup.Rules[0].Reference!.Filter!.Rules[0].RightSource.Should().Be(ConditionSource.AUTH);

        var unpacked = SchemaSnapshotStore.Unpack(SchemaSnapshotStore.Pack(new SchemaSource { SchemaDefinitions = [Employee()], DataAccessPolicies = [policy] }).CompressedBytes);
        unpacked.DataAccessPolicies.Should().ContainSingle().Which.RuleGroup.ToJson().Should().Be(EmployeeRule().ToJson());
    }
}
