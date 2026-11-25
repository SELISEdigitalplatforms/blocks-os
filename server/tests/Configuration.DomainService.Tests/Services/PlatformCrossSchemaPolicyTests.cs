using System.Text.Json;
using Blocks.Genesis.DataAccess.Rules;
using Blocks.Genesis.Entities.Data;
using Blocks.TestSupport;
using Configuration.DomainService.DataGateway.RequestModel;
using Configuration.DomainService.DataGateway.ResponseModel;
using Configuration.DomainService.DataGateway.Services;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Configuration.DomainService.Tests.Services;

/// <summary>
/// Cross-schema access rules (EXISTS_IN / NOT_EXISTS_IN) saved from Identity and Access > Data Access, which keeps
/// policies on system schemas: the same checks as the Data Gateway's save paths, with the policy on a system schema
/// (system entities only). Available with no setting. Policies without such rules save exactly as before.
/// </summary>
[Collection(MongoIntegrationCollection.Name)]
public sealed class PlatformCrossSchemaPolicyTests
{
    private readonly MongoIntegrationFixture _fixture;
    private readonly string _run = Guid.NewGuid().ToString("N")[..8];

    public PlatformCrossSchemaPolicyTests(MongoIntegrationFixture fixture)
    {
        _fixture = fixture;
        // The fixture's database is shared by the collection: only this class's names are replaced.
        Schemas.DeleteMany(s => s.SchemaName == "User" || s.SchemaName == "Role" || s.SchemaName == "Employee");
        Schemas.InsertMany(
        [
            Schema(UserId, "User", system: true, "Email", "Password"),
            Schema(RoleId, "Role", system: true, "Name", "Slug", "Description"),
            Schema($"sch-employee-{_run}", "Employee", system: false, "Name", "Email"),
        ]);
    }

    private string UserId => $"sch-user-{_run}";
    private string RoleId => $"sch-role-{_run}";

    private IMongoCollection<SchemaDefinition> Schemas => _fixture.Collection<SchemaDefinition>("SchemaDefinitions");
    private IMongoCollection<DataAccessPolicy> Policies => _fixture.Collection<DataAccessPolicy>("DataAccessPolicys");

    private static SchemaDefinition Schema(string id, string name, bool system, params string[] fields) => new()
    {
        ItemId = id,
        SchemaName = name,
        CollectionName = name + "s",
        SchemaType = SchemaType.Entity,
        IsSystemEntity = system,
        Fields = fields.Select(f => new FieldDefinition { Name = f, Type = "String" }).ToList(),
    };

    /// <summary>The service with no settings at all.</summary>
    private PlatformDataAccessService Service() =>
        new(_fixture.DbContextProvider, new ConfigurationBuilder().AddInMemoryCollection().Build());

    private static PolicyRuleGroup Lookup(string left, string schema, string field, PolicyRule? where = null) => new()
    {
        Rules =
        [
            new PolicyRule
            {
                LeftSource = ConditionSource.SCHEMA_FIELD, LeftOperand = left, Operator = PolicyOperator.EXISTS_IN,
                Reference = new PolicyReference
                {
                    SchemaName = schema, FieldName = field,
                    Filter = where is null ? null : new PolicyRuleGroup { Rules = [where] },
                },
            },
        ],
    };

    private SavePlatformPolicyRequest Request(PolicyRuleGroup rules, bool allow = true, PolicyType type = PolicyType.RLS, string[]? fields = null) => new()
    {
        SchemaId = UserId,
        PolicyName = "Users with a role",
        Operation = PolicyOperation.READ,
        PolicyType = type,
        FieldNames = fields ?? [],
        RuleGroup = rules,
        IsAllowPolicy = allow,
    };

    private Task<List<DataAccessPolicy>> StoredAsync() => Policies.Find(p => p.SchemaId == UserId).ToListAsync();

    private async Task<SchemaAccessLevel> UserReadLevelAsync() => (await Schemas.Find(s => s.ItemId == UserId).SingleAsync()).ReadAccessLevel;

    private static IEnumerable<string> Messages(PlatformDataAccessResult result)
    {
        result.Outcome.Should().Be(PlatformDataAccessOutcome.Refused);
        return result.Errors!.Values;
    }

    [Fact]
    public async Task Save_SystemPolicy_ExistsInRole_Saved_WithNoSetting()
    {
        var rules = Lookup("Email", "Role", "Name", new PolicyRule
        {
            LeftSource = ConditionSource.SCHEMA_FIELD, LeftOperand = "Description", Operator = PolicyOperator.EQUAL,
            RightSource = ConditionSource.STATIC_VALUE, RightOperand = "admin",
        });

        var result = await Service().SavePolicyAsync(Request(rules), null, default);

        result.Outcome.Should().Be(PlatformDataAccessOutcome.Ok, string.Join(" | ", result.Errors?.Values.ToList() ?? []));
        var stored = (await StoredAsync()).Should().ContainSingle().Subject;
        stored.RuleGroup.ToJson().Should().Be(rules.ToJson());
        (await UserReadLevelAsync()).Should().Be(SchemaAccessLevel.Custom);

        // Updated the same way.
        var update = await Service().SavePolicyAsync(Request(Lookup("Email", "Role", "ItemId")), stored.ItemId, default);
        update.Outcome.Should().Be(PlatformDataAccessOutcome.Ok);
        (await StoredAsync()).Should().ContainSingle().Which.RuleGroup.ToJson().Should().Be(Lookup("Email", "Role", "ItemId").ToJson());
    }

    [Fact]
    public async Task Save_SystemPolicy_TenantTarget_Refused()
    {
        var service = Service();

        // The tenant's Employee schema exists, but a policy on a system schema sees system schemas only.
        Messages(await service.SavePolicyAsync(Request(Lookup("Email", "Employee", "Email")), null, default))
            .Should().Equal(PolicyLookupRuleCheck.SystemOnlyMessage);
        Messages(await service.SavePolicyAsync(Request(Lookup("Email", "Nowhere", "Name")), null, default))
            .Should().Equal("looks into schema 'Nowhere', which does not exist");

        // Every problem is reported, not just the first.
        var several = Lookup("Email", "Employee", "Email");
        several.Rules.Add(Lookup("Email", "Role", "Name", new PolicyRule
        {
            LeftSource = ConditionSource.SCHEMA_FIELD, LeftOperand = "Secret", Operator = PolicyOperator.EQUAL,
            RightSource = ConditionSource.STATIC_VALUE, RightOperand = "x",
        }).Rules[0]);
        Messages(await service.SavePolicyAsync(Request(several), null, default)).Should().BeEquivalentTo(
            PolicyLookupRuleCheck.SystemOnlyMessage,
            "has a filter on 'Secret', which isn't a property of 'Role'");

        (await StoredAsync()).Should().BeEmpty();
        (await UserReadLevelAsync()).Should().NotBe(SchemaAccessLevel.Custom, "nothing is written when refused");
    }

    [Fact]
    public async Task Save_SystemPolicy_ExistsIn_InDenyPolicy_Refused()
    {
        var intoRole = Lookup("Email", "Role", "Name");

        // The shape is checked first: a deny policy never takes a lookup rule.
        Messages(await Service().SavePolicyAsync(Request(intoRole, allow: false), null, default))
            .Should().Equal(PolicyLookupRuleCheck.AllowOnlyMessage);

        (await StoredAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Save_ExistingPolicyShapes_Unchanged()
    {
        var nested = new PolicyRuleGroup
        {
            Rules =
            [
                new PolicyRule { LeftSource = ConditionSource.SCHEMA_FIELD, LeftOperand = "Email", Operator = PolicyOperator.EQUAL, RightSource = ConditionSource.AUTH, RightOperand = "email" },
                new PolicyRule { LeftSource = ConditionSource.SCHEMA_FIELD, LeftOperand = "Email", Operator = PolicyOperator.CONTAIN, RightSource = ConditionSource.STATIC_VALUE, RightOperand = "@selise" },
            ],
            NestedGroups =
            [
                new PolicyRuleGroup
                {
                    Rules = [new PolicyRule { LeftSource = ConditionSource.AUTH, LeftOperand = "roles", Operator = PolicyOperator.IN, RightSource = ConditionSource.STATIC_VALUE, RightOperands = ["admin", "hr"] }],
                    NestedGroups = [new PolicyRuleGroup { Rules = [new PolicyRule { LeftSource = ConditionSource.SCHEMA_FIELD, LeftOperand = "Email", Operator = PolicyOperator.NOT_EQUAL, RightSource = ConditionSource.STATIC_VALUE, RightOperand = "" }] }],
                },
            ],
        };

        var service = Service();
        foreach (var allow in new[] { true, false })
        {
            var created = await service.SavePolicyAsync(Request(nested, allow), null, default);
            created.Outcome.Should().Be(PlatformDataAccessOutcome.Ok, $"allow {allow}");
            var itemId = JsonDocument.Parse(JsonSerializer.Serialize(created.Data)).RootElement.GetProperty("itemId").GetString();
            (await Policies.Find(p => p.ItemId == itemId).SingleAsync()).RuleGroup.ToJson().Should().Be(nested.ToJson());

            (await service.SavePolicyAsync(Request(nested, allow), itemId, default)).Outcome.Should().Be(PlatformDataAccessOutcome.Ok);
        }

        // Column rules too.
        (await service.SavePolicyAsync(Request(nested, type: PolicyType.CLS, fields: ["Email"]), null, default))
            .Outcome.Should().Be(PlatformDataAccessOutcome.Ok);

        (await StoredAsync()).Should().HaveCount(3).And.OnlyContain(p => p.RuleGroup.ToJson() == nested.ToJson());
        (await StoredAsync()).Select(p => p.RuleGroup.ToBsonDocument().ToString()).Should().NotContain(s => s.Contains("Reference"));

        // Malformed input is still refused without a reason, as before.
        var unnamed = Request(nested);
        unnamed.PolicyName = " ";
        (await Service().SavePolicyAsync(unnamed, null, default)).Should().Be(PlatformDataAccessResult.Invalid());
    }

    [Fact]
    public async Task GetSchemas_HasNoCrossSchemaLevel()
    {
        // The fields are the ones before cross-schema rules: there is no level to report.
        var user = (await SchemasJsonAsync()).Single(s => s.GetProperty("id").GetString() == UserId);
        user.EnumerateObject().Select(p => p.Name).Should().Equal(
            "id", "SchemaName", "CollectionName", "service", "readAccessLevel", "writeAccessLevel", "editAccessLevel",
            "deleteAccessLevel", "fields", "rules");
        user.GetProperty("SchemaName").GetString().Should().Be("User");
        user.GetProperty("service").GetString().Should().Be("IAM");
    }

    private async Task<List<JsonElement>> SchemasJsonAsync()
    {
        var result = await Service().GetSchemasAsync(default);
        result.Outcome.Should().Be(PlatformDataAccessOutcome.Ok);
        return JsonDocument.Parse(JsonSerializer.Serialize(result.Data)).RootElement.EnumerateArray().ToList();
    }
}
