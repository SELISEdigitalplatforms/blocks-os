using Blocks.Genesis;
using Blocks.Genesis.DataAccess.Rules;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Validators;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Responses;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Services;
using DataGateway.DomainService.Tests.Infrastructure;
using FluentAssertions;
using FluentValidation.Results;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;

namespace DataGateway.DomainService.Tests;

/// <summary>
/// Renaming a schema carries cross-schema policy rules (EXISTS_IN / NOT_EXISTS_IN) that look into it over to the new name;
/// policies that don't point at it are not touched, and a field rename rewrites nothing.
/// </summary>
[Collection("Mongo")]
public class RenamePolicyReferenceTests
{
    private const string Tenant = "tenant-1";
    private readonly IMongoDatabase _db;
    private readonly SchemaDefinitionService _service;
    private readonly Mock<ISchemaChangeLogService> _changeLog = new();

    public RenamePolicyReferenceTests(MongoFixture fixture)
    {
        _db = fixture.CreateDatabase();
        var contextProvider = new Mock<IDbContextProvider>();
        contextProvider.Setup(p => p.GetDatabase(It.IsAny<string>())).Returns(_db);
        contextProvider.Setup(p => p.GetDatabase()).Returns(_db);
        var repository = new DbRepository(contextProvider.Object, Mock.Of<IBlocksSecret>());
        BlocksTestContext.Set(tenantId: Tenant);

        var validator = new Mock<IRequestValidator>();
        validator.Setup(v => v.ValidateAsync(It.IsAny<UpdateSchemaRequest>())).ReturnsAsync(new ValidationResult());
        validator.Setup(v => v.ValidateAsync(It.IsAny<UpdateSchemaDefinitionRequest>())).ReturnsAsync(new ValidationResult());
        _changeLog.Setup(c => c.CreateSchemaChangeLogAsync(It.IsAny<string>(), It.IsAny<SchemaChangeType>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SchemaChangeLog());
        _service = new SchemaDefinitionService(repository, validator.Object, _changeLog.Object,
            new SchemaDefinitionReferenceHelper(repository, _changeLog.Object), Mock.Of<ISchemaIndexService>(),
            NullLogger<SchemaDefinitionService>.Instance);
    }

    private IMongoCollection<BsonDocument> Policies => _db.GetCollection<BsonDocument>("DataAccessPolicys");

    private static PolicyRule Lookup(string schema, PolicyOperator op = PolicyOperator.EXISTS_IN) => new()
    {
        LeftSource = ConditionSource.SCHEMA_FIELD, LeftOperand = "DepartmentId", Operator = op,
        Reference = new PolicyReference { SchemaName = schema, FieldName = "DepartmentId" },
    };

    private async Task SeedAsync(params DataAccessPolicy[] policies)
    {
        await _db.GetCollection<SchemaDefinition>("SchemaDefinitions").InsertOneAsync(new SchemaDefinition
        {
            ItemId = "sch-employee", SchemaName = "Employee", CollectionName = "Employees", SchemaType = SchemaType.Entity,
            Fields = [new FieldDefinition { Name = "DepartmentId", Type = "String" }],
        });
        if (policies.Length > 0)
            await _db.GetCollection<DataAccessPolicy>("DataAccessPolicys").InsertManyAsync(policies);
    }

    private static DataAccessPolicy Policy(string id, string schemaName, PolicyRuleGroup group) => new()
    {
        ItemId = id, PolicyName = id, SchemaId = "sch-" + schemaName, SchemaName = schemaName,
        PolicyType = PolicyType.RLS, Operation = PolicyOperation.READ, RuleGroup = group,
    };

    private Task<ServiceResponse<ActionResponse>> RenameEmployee(string newName) => _service.UpdateSchemaAsync(new UpdateSchemaRequest
    {
        ItemId = "sch-employee", SchemaName = newName, CollectionName = "Employees", SchemaType = SchemaType.Entity,
    });

    private async Task<DataAccessPolicy> StoredAsync(string id) =>
        await _db.GetCollection<DataAccessPolicy>("DataAccessPolicys").Find(p => p.ItemId == id).SingleAsync();

    [Fact]
    public async Task Rename_RewritesReferenceSchemaName_Nested()
    {
        var nested = new PolicyRuleGroup
        {
            LogicalOperator = PolicyLogicalOperator.OR,
            Rules = [Lookup("Employee"), Lookup("Other")],
            NestedGroups = [new PolicyRuleGroup { NestedGroups = [new PolicyRuleGroup { Rules = [Lookup("Employee", PolicyOperator.NOT_EXISTS_IN)] }] }],
        };
        await SeedAsync(Policy("p1", "Report", nested));

        var response = await RenameEmployee("Staff");

        response.IsSuccess.Should().BeTrue();
        var stored = await StoredAsync("p1");
        stored.RuleGroup.Rules.Select(r => r.Reference!.SchemaName).Should().Equal("Staff", "Other");
        stored.RuleGroup.NestedGroups[0].NestedGroups[0].Rules[0].Reference!.SchemaName.Should().Be("Staff");
        stored.RuleGroup.NestedGroups[0].NestedGroups[0].Rules[0].Operator.Should().Be(PolicyOperator.NOT_EXISTS_IN);
        _changeLog.Verify(c => c.CreateSchemaChangeLogAsync("sch-Report", SchemaChangeType.SchemaPolicyUpdate, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Rename_LeavesOtherPolicies_ByteIdentical()
    {
        var plain = new PolicyRuleGroup { Rules = [new PolicyRule { LeftOperand = "Name", Operator = PolicyOperator.EQUAL, StaticValue = "x" }] };
        await SeedAsync(Policy("p-plain", "Report", plain), Policy("p-other", "Report", new PolicyRuleGroup { Rules = [Lookup("Other")] }),
            Policy("p-hit", "Report", new PolicyRuleGroup { Rules = [Lookup("Employee")] }));
        var before = await Policies.Find(Builders<BsonDocument>.Filter.In("_id", new[] { "p-plain", "p-other" })).ToListAsync();

        await RenameEmployee("Staff");

        var after = await Policies.Find(Builders<BsonDocument>.Filter.In("_id", new[] { "p-plain", "p-other" })).ToListAsync();
        after.Select(d => d.ToJson()).Should().BeEquivalentTo(before.Select(d => d.ToJson()));
        (await StoredAsync("p-hit")).RuleGroup.Rules[0].Reference!.SchemaName.Should().Be("Staff");
        _changeLog.Verify(c => c.CreateSchemaChangeLogAsync("sch-Report", SchemaChangeType.SchemaPolicyUpdate, It.IsAny<CancellationToken>()), Times.Once);
        _changeLog.Verify(c => c.CreateSchemaChangeLogAsync(It.IsAny<string>(), SchemaChangeType.SchemaPolicyUpdate, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task FieldRename_DoesNotRewrite()
    {
        await SeedAsync(Policy("p1", "Report", new PolicyRuleGroup { Rules = [Lookup("Employee")] }));
        var before = (await Policies.Find(FilterDefinition<BsonDocument>.Empty).SingleAsync()).ToJson();

        var response = await _service.UpdateSchemaDefinitionAsync(new UpdateSchemaDefinitionRequest
        {
            ItemId = "sch-employee", SchemaName = "Employee", CollectionName = "Employees", SchemaType = SchemaType.Entity,
            Fields = [new FieldDefinitionRequest { Name = "DeptId", Type = "String" }],
        });

        response.IsSuccess.Should().BeTrue();
        (await Policies.Find(FilterDefinition<BsonDocument>.Empty).SingleAsync()).ToJson().Should().Be(before);
    }

    private static BsonDocument RawPolicy(string id, bool? deleted = null)
    {
        var doc = new BsonDocument
        {
            { "_id", id }, { "PolicyName", "raw" }, { "SchemaId", "sch-Report" }, { "SchemaName", "Report" },
            { "FutureField", new BsonDocument("a", 1) },
            { "RuleGroup", new BsonDocument
                {
                    { "LogicalOperator", "OR" },
                    { "Rules", new BsonArray
                        {
                            new BsonDocument { { "LeftOperand", "Amount" }, { "Operator", "EQUAL" }, { "StaticValue", new BsonArray { BsonDecimal128.Create(1.50m), "x" } }, { "RuleExtra", true } },
                            new BsonDocument { { "LeftOperand", "DepartmentId" }, { "Operator", "EXISTS_IN" }, { "Reference", new BsonDocument { { "SchemaName", "Other" }, { "FieldName", "F" } } } },
                        } },
                    { "NestedGroups", new BsonArray
                        {
                            new BsonDocument("Rules", new BsonArray
                            {
                                new BsonDocument { { "LeftOperand", "DepartmentId" }, { "Operator", "EXISTS_IN" }, { "Reference", new BsonDocument { { "SchemaName", "Employee" }, { "FieldName", "F" }, { "Extra", 5 } } } },
                            }),
                        } },
                } },
        };
        if (deleted is not null) doc.Add("IsDeleted", deleted.Value);
        return doc;
    }

    [Fact]
    public async Task Rename_ChangesOnlyTheReferenceSchemaName_InTheRawDocument()
    {
        await SeedAsync();
        var original = RawPolicy("raw1");
        await Policies.InsertOneAsync(original.DeepClone().AsBsonDocument);

        await RenameEmployee("Staff");

        var expected = original.DeepClone().AsBsonDocument;
        expected["RuleGroup"]["NestedGroups"][0]["Rules"][0]["Reference"]["SchemaName"] = "Staff";
        (await Policies.Find(FilterDefinition<BsonDocument>.Empty).SingleAsync()).ToJson().Should().Be(expected.ToJson());
    }

    [Fact]
    public async Task Rename_LeavesSoftDeletedPolicies_Unchanged()
    {
        await SeedAsync();
        var deleted = RawPolicy("gone", deleted: true);
        await Policies.InsertOneAsync(deleted.DeepClone().AsBsonDocument);

        await RenameEmployee("Staff");

        (await Policies.Find(FilterDefinition<BsonDocument>.Empty).SingleAsync()).ToJson().Should().Be(deleted.ToJson());
        _changeLog.Verify(c => c.CreateSchemaChangeLogAsync(It.IsAny<string>(), SchemaChangeType.SchemaPolicyUpdate, It.IsAny<CancellationToken>()), Times.Never);
    }
    /// <summary>
    /// An IDbRepository that runs <see cref="AfterPolicyRead"/> once, right after the rename has read the policies:
    /// a concurrent edit landing between the read and the write.
    /// </summary>
    public class ConcurrentEditRepository : System.Reflection.DispatchProxy
    {
        public IDbRepository Inner { get; set; } = null!;
        public Func<Task>? AfterPolicyRead { get; set; }

        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
        {
            var result = targetMethod!.Invoke(Inner, args);
            if (targetMethod.Name == nameof(IDbRepository.GetItemsAsync) && args is { Length: > 0 } && args[0] is "DataAccessPolicys"
                && AfterPolicyRead is { } edit && result is Task<List<BsonDocument>> read)
            {
                AfterPolicyRead = null;
                return Then(read, edit);
            }
            return result;
        }

        private static async Task<List<BsonDocument>> Then(Task<List<BsonDocument>> read, Func<Task> edit)
        {
            var documents = await read;
            await edit();
            return documents;
        }
    }

    [Fact]
    public async Task Rename_AConcurrentReorder_NeverMovesTheNewNameOntoAnotherRule()
    {
        await SeedAsync(Policy("p1", "Report", new PolicyRuleGroup { Rules = [Lookup("Employee"), Lookup("Other")] }));
        var contextProvider = new Mock<IDbContextProvider>();
        contextProvider.Setup(p => p.GetDatabase(It.IsAny<string>())).Returns(_db);
        contextProvider.Setup(p => p.GetDatabase()).Returns(_db);
        var repository = System.Reflection.DispatchProxy.Create<IDbRepository, ConcurrentEditRepository>();
        var proxy = (ConcurrentEditRepository)(object)repository;
        proxy.Inner = new DbRepository(contextProvider.Object, Mock.Of<IBlocksSecret>());
        // Someone saves the policy with its two rules swapped after the rename read it.
        proxy.AfterPolicyRead = () => _db.GetCollection<DataAccessPolicy>("DataAccessPolicys").UpdateOneAsync(p => p.ItemId == "p1",
            Builders<DataAccessPolicy>.Update.Set(p => p.RuleGroup, new PolicyRuleGroup { Rules = [Lookup("Other"), Lookup("Employee")] }));
        var validator = new Mock<IRequestValidator>();
        validator.Setup(v => v.ValidateAsync(It.IsAny<UpdateSchemaRequest>())).ReturnsAsync(new ValidationResult());
        var service = new SchemaDefinitionService(repository, validator.Object, _changeLog.Object,
            new SchemaDefinitionReferenceHelper(repository, _changeLog.Object), Mock.Of<ISchemaIndexService>(),
            NullLogger<SchemaDefinitionService>.Instance);

        var response = await service.UpdateSchemaAsync(new UpdateSchemaRequest
        {
            ItemId = "sch-employee", SchemaName = "Staff", CollectionName = "Employees", SchemaType = SchemaType.Entity,
        });

        response.IsSuccess.Should().BeTrue();
        proxy.AfterPolicyRead.Should().BeNull("the concurrent edit ran");
        // "Other" stays; the rule that named Employee (now second) is the one renamed.
        (await StoredAsync("p1")).RuleGroup.Rules.Select(r => r.Reference!.SchemaName).Should().Equal("Other", "Staff");
    }
}
