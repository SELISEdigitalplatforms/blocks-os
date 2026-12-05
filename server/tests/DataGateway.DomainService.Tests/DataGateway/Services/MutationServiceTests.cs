using Blocks.Genesis.Entities.Data;
using Blocks.Genesis.DataAccess.Evaluation;
using System.Collections.Immutable;
using System.Diagnostics;
using Blocks.Genesis;
using DataGateway.DomainService;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Constants;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Notifications;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Resolvers;
using DataGateway.DomainService.Services;
using FluentAssertions;
using HotChocolate;
using HotChocolate.Execution.Processing;
using HotChocolate.Language;
using HotChocolate.Resolvers;
using HotChocolate.Types;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using DataGateway.DomainService.Tests.Infrastructure;
using static DataGateway.DomainService.Tests.TestSupport;
using Blocks.Genesis.DataAccess.Rules;

namespace DataGateway.DomainService.Tests.Services;

/// <summary>
/// Exercises <see cref="MutationService"/> end to end. A real HotChocolate schema is built
/// from seeded schema definitions to obtain genuine InputObjectTypes; the repository and
/// event publisher are mocked so no live broker is required.
/// </summary>
[Collection("Mongo")]
public class MutationServiceTests
{
    private readonly InputObjectType _insertInput;
    private readonly InputObjectType _deleteInput;

    public MutationServiceTests(MongoFixture fixture)
    {
        BlocksTestContext.Set();
        SetBlocksCloud(false);
        var db = fixture.CreateDatabase();
        var provider = new Mock<IDbContextProvider>();
        provider.Setup(p => p.GetDatabase()).Returns(db);
        provider.Setup(p => p.GetDatabase(It.IsAny<string>())).Returns(db);
        provider.Setup(p => p.GetDatabase(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>())).Returns(db);
        var repo = new DbRepository(provider.Object, new Mock<IBlocksSecret>().Object);
        SeedAsync(repo).GetAwaiter().GetResult();

        var hcSchema = BuildHcSchema(repo);
        _insertInput = hcSchema.GetType<InputObjectType>("PersonInsertInput");
        _deleteInput = hcSchema.GetType<InputObjectType>("PersonDeleteInput");
    }

    private static async Task SeedAsync(DbRepository repo)
    {
        var person = new SchemaDefinition
        {
            ItemId = Guid.NewGuid().ToString(),
            SchemaName = "Person",
            CollectionName = "Persons",
            SchemaType = SchemaType.Entity,
            Fields = new()
            {
                new FieldDefinition { Name = "Name", Type = "String" },
                new FieldDefinition { Name = "Age", Type = "Int" },
                new FieldDefinition { Name = "Email", Type = "String" }
            }
        };
        await repo.InsertManyAsync(new List<SchemaDefinition> { person });
    }

    private static ISchema BuildHcSchema(DbRepository repo)
    {
        var resolver = new SchemaResolver(new Mock<IMutationService>().Object, new Mock<IQueryService>().Object);
        var builder = new GraphqlSchemaBuilder(resolver, repo, NullLogger<GraphqlSchemaBuilder>.Instance);
        var schemaBuilder = SchemaBuilder.New();
        builder.BuildSchema("", schemaBuilder, CancellationToken.None).GetAwaiter().GetResult();
        return schemaBuilder.Create();
    }

    private static MutationService NewService(Mock<IGqlDbRepository> repo, Mock<IDataChangeEventPublisher> pub) =>
        new(repo.Object, pub.Object, Resolver(), Principals(), NullLogger<MutationService>.Instance);

    private static ObjectValueNode ObjectLiteral(string body)
    {
        var doc = Utf8GraphQLParser.Parse($"{{ x(input: {body}) {{ y }} }}");
        var op = (OperationDefinitionNode)doc.Definitions[0];
        var field = (FieldNode)op.SelectionSet.Selections[0];
        return (ObjectValueNode)field.Arguments[0].Value;
    }

    private static ListValueNode ListLiteral(string body)
    {
        var doc = Utf8GraphQLParser.Parse($"{{ x(input: {body}) {{ y }} }}");
        var op = (OperationDefinitionNode)doc.Definitions[0];
        var field = (FieldNode)op.SelectionSet.Selections[0];
        return (ListValueNode)field.Arguments[0].Value;
    }

    private static Mock<IResolverContext> ContextWith(IValueNode inputLiteral)
    {
        var field = new Mock<IObjectField>();
        field.Setup(f => f.Name).Returns("mutationField");
        var selection = new Mock<ISelection>();
        selection.Setup(s => s.Field).Returns(field.Object);

        var ctx = new Mock<IResolverContext>();
        ctx.Setup(c => c.Selection).Returns(selection.Object);
        ctx.Setup(c => c.ArgumentLiteral<IValueNode>(GraphQlConstant.InputFieldName)).Returns(inputLiteral);
        ctx.Setup(c => c.ArgumentValue<object?>(GraphQlConstant.WhereFieldName)).Returns((object?)null);
        ctx.Setup(c => c.ArgumentValue<string?>(GraphQlConstant.FilterFieldName)).Returns((string?)null);
        ctx.Setup(c => c.ScopedContextData).Returns(ImmutableDictionary<string, object?>.Empty);
        return ctx;
    }

    private static Mock<IGqlDbRepository> Repo() => new();

    private static BsonDocument PersonDoc(string id, string name, int age) =>
        new() { { GraphQlConstant.DbEntityIdFieldName, id }, { "Name", name }, { "Age", age } };

    [Fact]
    public async Task InsertAsync_Valid_InsertsAndPublishes()
    {
        var repo = Repo();
        var pub = new Mock<IDataChangeEventPublisher>();
        repo.Setup(r => r.InsertAsync(It.IsAny<string>(), It.IsAny<BsonDocument>()))
            .ReturnsAsync((string _, BsonDocument d) => d);
        var schema = Schema(fields: new() { Field("Name"), Field("Age", "Int") });
        var ctx = ContextWith(ObjectLiteral("{ Name: \"John\", Age: 30 }"));

        var result = await NewService(repo, pub).InsertAsync(schema, ctx.Object, _insertInput);

        result.Acknowledged.Should().BeTrue();
        result.ItemId.Should().NotBeNullOrEmpty();
        repo.Verify(r => r.InsertAsync("Persons", It.IsAny<BsonDocument>()), Times.Once);
        pub.Verify(p => p.PublishAsync(schema, DataChangeOperation.Inserted,
            It.IsAny<List<BsonDocument>>(), null), Times.Once);
    }

    [Fact]
    public async Task InsertAsync_UniqueConflict_Throws()
    {
        var repo = Repo();
        var pub = new Mock<IDataChangeEventPublisher>();
        // A record already holds the email being inserted.
        repo.Setup(r => r.GetItemsAsync(It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>(),
                It.IsAny<BsonDocument>(), It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(new List<BsonDocument> { new() { { "Email", "a@b.com" } } });
        var schema = Schema(fields: new() { Field("Name"), Field("Email", isUnique: true) });
        var ctx = ContextWith(ObjectLiteral("{ Name: \"John\", Email: \"a@b.com\" }"));

        var act = () => NewService(repo, pub).InsertAsync(schema, ctx.Object, _insertInput);

        await act.Should().ThrowAsync<GraphQLException>();
        repo.Verify(r => r.InsertAsync(It.IsAny<string>(), It.IsAny<BsonDocument>()), Times.Never);
    }

    [Fact]
    public async Task InsertAsync_DatabaseDuplicateKey_ThrowsCleanValidationError()
    {
        var repo = Repo();
        var pub = new Mock<IDataChangeEventPublisher>();
        // Simulates a unique index created directly on the Indexes tab: it has no IsUniqueData
        // flag, so the app-level pre-check (see InsertAsync_UniqueConflict_Throws) misses it and
        // the duplicate is only rejected by MongoDB itself on the write.
        repo.Setup(r => r.InsertAsync(It.IsAny<string>(), It.IsAny<BsonDocument>()))
            .ThrowsAsync(new MongoCommandException(
                new MongoDB.Driver.Core.Connections.ConnectionId(new MongoDB.Driver.Core.Servers.ServerId(new MongoDB.Driver.Core.Clusters.ClusterId(), new System.Net.DnsEndPoint("localhost", 27017))),
                "E11000 duplicate key error collection: db.Persons index: Email_1 dup key: { Email: \"a@b.com\" }",
                new BsonDocument(),
                new BsonDocument("code", 11000)));
        var schema = Schema(fields: new() { Field("Name"), Field("Email") });
        var ctx = ContextWith(ObjectLiteral("{ Name: \"John\", Email: \"a@b.com\" }"));

        var act = () => NewService(repo, pub).InsertAsync(schema, ctx.Object, _insertInput);

        var ex = await act.Should().ThrowAsync<GraphQLException>();
        ex.Which.Errors[0].Code.Should().Be(GraphQlConstant.ValidationErrorErrorCode);
        ex.Which.Errors[0].Message.Should().Contain("Email");
    }

    [Fact]
    public async Task InsertAsync_AccessDenied_ThrowsUnauthorized()
    {
        var repo = Repo();
        var pub = new Mock<IDataChangeEventPublisher>();
        var schema = Schema(write: SchemaAccessLevel.Custom, fields: new() { Field("Name") });
        var ctx = ContextWith(ObjectLiteral("{ Name: \"John\" }"));

        var act = () => NewService(repo, pub).InsertAsync(schema, ctx.Object, _insertInput);

        var ex = await act.Should().ThrowAsync<GraphQLException>();
        ex.Which.Errors[0].Code.Should().Be(GraphQlConstant.ForbiddenErrorCode);
    }

    [Fact]
    public async Task UpdateAsync_Found_UpdatesAndPublishes()
    {
        var repo = Repo();
        var pub = new Mock<IDataChangeEventPublisher>();
        repo.Setup(r => r.GetItemAsync(It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>()))
            .ReturnsAsync(PersonDoc("id-1", "Old", 20));
        repo.Setup(r => r.UpdateAsync(It.IsAny<string>(), It.IsAny<BsonDocument>(), It.IsAny<BsonDocument>()))
            .ReturnsAsync(new ActionResponse { Acknowledged = true });
        var schema = Schema(fields: new() { Field("Name"), Field("Age", "Int") });
        var ctx = ContextWith(ObjectLiteral("{ Name: \"New\", Age: 25 }"));

        var result = await NewService(repo, pub).UpdateAsync(schema, ctx.Object, _insertInput);

        result.Acknowledged.Should().BeTrue();
        result.ItemId.Should().Be("id-1");
        pub.Verify(p => p.PublishAsync(schema, DataChangeOperation.Updated, null,
            It.IsAny<List<UpdatedDocument>>()), Times.Once);
    }

    [Fact]
    public async Task UpdateAsync_NotFound_ReturnsNotFound()
    {
        var repo = Repo();
        var pub = new Mock<IDataChangeEventPublisher>();
        repo.Setup(r => r.GetItemAsync(It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>()))
            .ReturnsAsync((BsonDocument?)null);
        var schema = Schema(fields: new() { Field("Name") });
        var ctx = ContextWith(ObjectLiteral("{ Name: \"New\" }"));

        var result = await NewService(repo, pub).UpdateAsync(schema, ctx.Object, _insertInput);

        result.Acknowledged.Should().BeFalse();
        repo.Verify(r => r.UpdateAsync(It.IsAny<string>(), It.IsAny<BsonDocument>(), It.IsAny<BsonDocument>()), Times.Never);
    }

    [Fact]
    public async Task DeleteAsync_Found_SoftDeletesArchivesAndPublishes()
    {
        var repo = Repo();
        var pub = new Mock<IDataChangeEventPublisher>();
        repo.Setup(r => r.GetItemsAsync(It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>(),
                It.IsAny<BsonDocument>(), It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(new List<BsonDocument> { PersonDoc("id-9", "Del", 40) });
        repo.Setup(r => r.InsertAsync(It.IsAny<string>(), It.IsAny<BsonDocument>()))
            .ReturnsAsync((string _, BsonDocument d) => d);
        repo.Setup(r => r.DeleteAsync(It.IsAny<string>(), It.IsAny<BsonDocument>()))
            .ReturnsAsync(new ActionResponse { Acknowledged = true });
        var schema = Schema(fields: new() { Field("Name") });
        var ctx = ContextWith(ObjectLiteral("{ isHardDelete: false }"));

        var result = await NewService(repo, pub).DeleteAsync(schema, ctx.Object, _deleteInput);

        result.Acknowledged.Should().BeTrue();
        result.ItemId.Should().Be("id-9");
        // soft delete writes one ObjectAuditLogs row (data-delete) with the deleted doc in Record
        repo.Verify(r => r.InsertAsync("ObjectAuditLogs", It.Is<BsonDocument>(d =>
            d["Action"] == "data-delete" && d["ResourceType"] == "DataRecord" && d["ResourceId"] == "id-9"
            && d["Record"]["Name"] == "Del")), Times.Once);
        repo.Verify(r => r.InsertAsync("DataMutationRecords", It.IsAny<BsonDocument>()), Times.Never);
        pub.Verify(p => p.PublishAsync(schema, DataChangeOperation.Deleted,
            It.IsAny<List<BsonDocument>>(), null), Times.Once);
    }

    [Fact]
    public async Task DeleteAsync_HardDelete_SkipsArchive()
    {
        var repo = Repo();
        var pub = new Mock<IDataChangeEventPublisher>();
        repo.Setup(r => r.GetItemsAsync(It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>(),
                It.IsAny<BsonDocument>(), It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(new List<BsonDocument> { PersonDoc("id-9", "Del", 40) });
        repo.Setup(r => r.DeleteAsync(It.IsAny<string>(), It.IsAny<BsonDocument>()))
            .ReturnsAsync(new ActionResponse { Acknowledged = true });
        var schema = Schema(fields: new() { Field("Name") });
        var ctx = ContextWith(ObjectLiteral("{ isHardDelete: true }"));

        var result = await NewService(repo, pub).DeleteAsync(schema, ctx.Object, _deleteInput);

        result.Acknowledged.Should().BeTrue();
        repo.Verify(r => r.InsertAsync(It.IsAny<string>(), It.IsAny<BsonDocument>()), Times.Never);
    }

    [Fact]
    public async Task DeleteAsync_NotFound_ReturnsNotFound()
    {
        var repo = Repo();
        var pub = new Mock<IDataChangeEventPublisher>();
        repo.Setup(r => r.GetItemsAsync(It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>(),
                It.IsAny<BsonDocument>(), It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(new List<BsonDocument>());
        var schema = Schema(fields: new() { Field("Name") });
        var ctx = ContextWith(ObjectLiteral("{ isHardDelete: false }"));

        var result = await NewService(repo, pub).DeleteAsync(schema, ctx.Object, _deleteInput);

        result.Acknowledged.Should().BeFalse();
    }

    [Fact]
    public async Task BulkInsertAsync_Valid_InsertsMany()
    {
        var repo = Repo();
        var pub = new Mock<IDataChangeEventPublisher>();
        repo.Setup(r => r.InsertManyAsync(It.IsAny<string>(), It.IsAny<List<BsonDocument>>()))
            .ReturnsAsync(new BulkActionResponse { Acknowledged = true, TotalImpactedData = 2 });
        var schema = Schema(fields: new() { Field("Name"), Field("Age", "Int") });
        var ctx = ContextWith(ListLiteral("[ { Name: \"A\", Age: 1 }, { Name: \"B\", Age: 2 } ]"));

        var result = await NewService(repo, pub).BulkInsertAsync(schema, ctx.Object, _insertInput);

        result.Acknowledged.Should().BeTrue();
        result.TotalImpactedData.Should().Be(2);
        pub.Verify(p => p.PublishAsync(schema, DataChangeOperation.Inserted,
            It.IsAny<List<BsonDocument>>(), null), Times.Once);
    }

    [Fact]
    public async Task BulkInsertAsync_RecordsHowManyDocumentsItWrote()
    {
        var repo = Repo();
        var pub = new Mock<IDataChangeEventPublisher>();
        repo.Setup(r => r.InsertManyAsync(It.IsAny<string>(), It.IsAny<List<BsonDocument>>()))
            .ReturnsAsync(new BulkActionResponse { Acknowledged = true, TotalImpactedData = 2 });
        var schema = Schema(fields: new() { Field("Name"), Field("Age", "Int") });
        var ctx = ContextWith(ListLiteral("[ { Name: \"A\", Age: 1 }, { Name: \"B\", Age: 2 } ]"));
        using var activity = new Activity("request").Start();

        await NewService(repo, pub).BulkInsertAsync(schema, ctx.Object, _insertInput);

        GatewayOperationActivity.GetOrCreate(activity).DocumentCount.Should().Be(2);
    }

    [Fact]
    public async Task BulkInsertAsync_EmptyList_ReturnsZeroImpact()
    {
        var repo = Repo();
        var pub = new Mock<IDataChangeEventPublisher>();
        var schema = Schema(fields: new() { Field("Name") });
        var ctx = ContextWith(ListLiteral("[ ]"));

        var result = await NewService(repo, pub).BulkInsertAsync(schema, ctx.Object, _insertInput);

        result.Acknowledged.Should().BeTrue();
        result.TotalImpactedData.Should().Be(0);
        repo.Verify(r => r.InsertManyAsync(It.IsAny<string>(), It.IsAny<List<BsonDocument>>()), Times.Never);
    }

    [Fact]
    public async Task BulkUpdateAsync_Found_UpdatesMany()
    {
        var repo = Repo();
        var pub = new Mock<IDataChangeEventPublisher>();
        repo.Setup(r => r.GetItemsAsync(It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>(),
                It.IsAny<BsonDocument>(), It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(new List<BsonDocument> { PersonDoc("id-1", "A", 1), PersonDoc("id-2", "B", 2) });
        repo.Setup(r => r.UpdateManyAsync(It.IsAny<string>(), It.IsAny<BsonDocument>(), It.IsAny<BsonDocument>()))
            .ReturnsAsync(new ActionResponse { Acknowledged = true });
        var schema = Schema(fields: new() { Field("Name"), Field("Age", "Int") });
        var ctx = ContextWith(ObjectLiteral("{ Name: \"Z\" }"));

        var result = await NewService(repo, pub).BulkUpdateAsync(schema, ctx.Object, _insertInput);

        result.Acknowledged.Should().BeTrue();
        pub.Verify(p => p.PublishAsync(schema, DataChangeOperation.Updated, null,
            It.IsAny<List<UpdatedDocument>>()), Times.Once);
    }

    [Fact]
    public async Task BulkUpdateAsync_NotFound_ReturnsNotFound()
    {
        var repo = Repo();
        var pub = new Mock<IDataChangeEventPublisher>();
        repo.Setup(r => r.GetItemsAsync(It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>(),
                It.IsAny<BsonDocument>(), It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(new List<BsonDocument>());
        var schema = Schema(fields: new() { Field("Name") });
        var ctx = ContextWith(ObjectLiteral("{ Name: \"Z\" }"));

        var result = await NewService(repo, pub).BulkUpdateAsync(schema, ctx.Object, _insertInput);

        result.Acknowledged.Should().BeFalse();
    }

    private static DocumentBatch Batch(params BsonDocument[] docs)
    {
        var batch = new DocumentBatch();
        foreach (var d in docs)
            batch.Add(d, d.ToBson().Length);
        return batch;
    }

    [Fact]
    public async Task BulkDeleteAsync_Found_SoftDeletesMany()
    {
        var repo = Repo();
        var pub = new Mock<IDataChangeEventPublisher>();
        repo.SetupSequence(r => r.GetItemsBatchAsync(It.IsAny<string>(), It.IsAny<BsonDocument>(),
                It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<long>()))
            .ReturnsAsync(Batch(PersonDoc("id-1", "A", 1), PersonDoc("id-2", "B", 2)))
            .ReturnsAsync(Batch());
        repo.Setup(r => r.InsertManyAsync(It.IsAny<string>(), It.IsAny<List<BsonDocument>>()))
            .ReturnsAsync(new BulkActionResponse { Acknowledged = true, TotalImpactedData = 2 });
        repo.Setup(r => r.DeleteManyAsync(It.IsAny<string>(), It.IsAny<BsonDocument>()))
            .ReturnsAsync(new ActionResponse { Acknowledged = true, TotalImpactedData = 2 });
        var schema = Schema(fields: new() { Field("Name") });
        var ctx = ContextWith(ObjectLiteral("{ isHardDelete: false }"));

        var result = await NewService(repo, pub).BulkDeleteAsync(schema, ctx.Object, _deleteInput);

        result.Acknowledged.Should().BeTrue();
        result.TotalImpactedData.Should().Be(2);
        repo.Verify(r => r.InsertManyAsync("ObjectAuditLogs", It.Is<List<BsonDocument>>(l => l.Count == 2)), Times.Once);
        pub.Verify(p => p.PublishInChunksAsync(schema, DataChangeOperation.Deleted,
            It.Is<IReadOnlyList<BsonDocument>>(l => l.Count == 2)), Times.Once);
        pub.Verify(p => p.PublishAsync(It.IsAny<SchemaDefinitionExtended>(), It.IsAny<DataChangeOperation>(),
            It.IsAny<List<BsonDocument>>(), It.IsAny<List<UpdatedDocument>>()), Times.Never);
    }

    [Fact]
    public async Task BulkDeleteAsync_NotFound_ReturnsNotFound()
    {
        var repo = Repo();
        var pub = new Mock<IDataChangeEventPublisher>();
        repo.Setup(r => r.GetItemsBatchAsync(It.IsAny<string>(), It.IsAny<BsonDocument>(),
                It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<long>()))
            .ReturnsAsync(Batch());
        var schema = Schema(fields: new() { Field("Name") });
        var ctx = ContextWith(ObjectLiteral("{ isHardDelete: false }"));

        var result = await NewService(repo, pub).BulkDeleteAsync(schema, ctx.Object, _deleteInput);

        result.Acknowledged.Should().BeFalse();
    }

    // Column (CLS) rules on Create and Edit, checked against the record: "only the creator may change Email".

    private static readonly PolicyRule CreatorOnly =
        Rule(ConditionSource.SCHEMA_FIELD, "CreatedBy", PolicyOperator.EQUAL, ConditionSource.AUTH, "UserId");

    private static SchemaDefinitionExtended RunnerSchema(PolicyOperation operation, PolicyRule rule) => Schema(
        fields: new()
        {
            Field("Name"),
            Field("Age", "Int"),
            Field("Email", write: operation == PolicyOperation.WRITE ? SchemaAccessLevel.Custom : SchemaAccessLevel.Inherited,
                edit: operation == PolicyOperation.EDIT ? SchemaAccessLevel.Custom : SchemaAccessLevel.Inherited),
        },
        policies: new() { Policy(PolicyType.CLS, operation, ["Email"], Group(PolicyLogicalOperator.AND, rule)) });

    private static BsonDocument StoredBy(string id, string createdBy, string email = "a@x.io") =>
        new() { { GraphQlConstant.DbEntityIdFieldName, id }, { "Name", "Old" }, { "Email", email }, { "CreatedBy", createdBy } };

    private static Mock<IGqlDbRepository> RepoHolding(BsonDocument stored)
    {
        var repo = Repo();
        repo.Setup(r => r.GetItemAsync(It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>())).ReturnsAsync(stored);
        repo.Setup(r => r.UpdateAsync(It.IsAny<string>(), It.IsAny<BsonDocument>(), It.IsAny<BsonDocument>()))
            .ReturnsAsync(new ActionResponse { Acknowledged = true });
        return repo;
    }

    [Fact]
    public async Task UpdateAsync_ANonCreatorChangingACreatorOnlyField_IsRefused_AndNothingIsWritten()
    {
        var repo = RepoHolding(StoredBy("r1", createdBy: "ali"));
        var ctx = ContextWith(ObjectLiteral("{ Email: \"b@x.io\", Name: \"New\" }"));

        var act = () => NewService(repo, new Mock<IDataChangeEventPublisher>()).UpdateAsync(RunnerSchema(PolicyOperation.EDIT, CreatorOnly), ctx.Object, _insertInput);

        var error = (await act.Should().ThrowAsync<GraphQLException>()).Which.Errors[0];
        error.Code.Should().Be(GraphQlConstant.ValidationErrorErrorCode);
        error.Message.Should().Contain("You don't have permission to change Email on this record");
        repo.Verify(r => r.UpdateAsync(It.IsAny<string>(), It.IsAny<BsonDocument>(), It.IsAny<BsonDocument>()), Times.Never);
    }

    [Fact]
    public async Task UpdateAsync_TheCreatorMayChangeIt()
    {
        var repo = RepoHolding(StoredBy("r1", createdBy: "user-1"));
        var ctx = ContextWith(ObjectLiteral("{ Email: \"b@x.io\" }"));

        await NewService(repo, new Mock<IDataChangeEventPublisher>()).UpdateAsync(RunnerSchema(PolicyOperation.EDIT, CreatorOnly), ctx.Object, _insertInput);

        repo.Verify(r => r.UpdateAsync("Persons", It.IsAny<BsonDocument>(), It.Is<BsonDocument>(d => d["Email"] == "b@x.io")), Times.Once);
    }

    [Fact]
    public async Task UpdateAsync_ANonCreatorSendingTheFieldBackUnchanged_SavesTheRest()
    {
        var repo = RepoHolding(StoredBy("r1", createdBy: "ali", email: "a@x.io"));
        var ctx = ContextWith(ObjectLiteral("{ Email: \"a@x.io\", Name: \"New\" }"));

        await NewService(repo, new Mock<IDataChangeEventPublisher>()).UpdateAsync(RunnerSchema(PolicyOperation.EDIT, CreatorOnly), ctx.Object, _insertInput);

        repo.Verify(r => r.UpdateAsync("Persons", It.IsAny<BsonDocument>(), It.Is<BsonDocument>(d => d["Name"] == "New")), Times.Once);
    }

    [Fact]
    public async Task BulkUpdateAsync_OneRecordTheRuleRefuses_RefusesTheWholeUpdate()
    {
        var repo = Repo();
        repo.Setup(r => r.GetItemsAsync(It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>(),
                It.IsAny<BsonDocument>(), It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(new List<BsonDocument> { StoredBy("mine", "user-1"), StoredBy("alis", "ali") });
        var ctx = ContextWith(ObjectLiteral("{ Email: \"b@x.io\" }"));

        var act = () => NewService(repo, new Mock<IDataChangeEventPublisher>()).BulkUpdateAsync(RunnerSchema(PolicyOperation.EDIT, CreatorOnly), ctx.Object, _insertInput);

        (await act.Should().ThrowAsync<GraphQLException>()).Which.Errors[0].Message.Should().Contain("Record alis: You don't have permission to change Email");
        repo.Verify(r => r.UpdateManyAsync(It.IsAny<string>(), It.IsAny<BsonDocument>(), It.IsAny<BsonDocument>()), Times.Never);
    }

    // Row (RLS) rules for Edit, checked on the row as it will be saved as well as on the stored row: an update may
    // not move a row outside the caller's Edit rule ("only rows whose Email holds my user id", Email standing in for
    // an owner field: the Person input type has no other text field).

    private static SchemaDefinitionExtended OwnRowsSchema() => Schema(
        edit: SchemaAccessLevel.Custom,
        fields: new() { Field("Name"), Field("Age", "Int"), Field("Email") },
        policies: new() { Policy(PolicyType.RLS, PolicyOperation.EDIT, [], Group(PolicyLogicalOperator.AND,
            Rule(ConditionSource.SCHEMA_FIELD, "Email", PolicyOperator.EQUAL, ConditionSource.AUTH, "userid"))) });

    private static BsonDocument OwnRow(string id, string email = "user-1") =>
        new() { { GraphQlConstant.DbEntityIdFieldName, id }, { "Name", "Old" }, { "Email", email } };

    [Fact]
    public async Task UpdateAsync_MovingTheRowOutsideTheEditRule_IsRefused_AndNothingIsWritten()
    {
        var repo = RepoHolding(OwnRow("r1"));
        var ctx = ContextWith(ObjectLiteral("{ Email: \"someone@else.io\" }"));

        var act = () => NewService(repo, new Mock<IDataChangeEventPublisher>()).UpdateAsync(OwnRowsSchema(), ctx.Object, _insertInput);

        var error = (await act.Should().ThrowAsync<GraphQLException>()).Which.Errors[0];
        error.Code.Should().Be(GraphQlConstant.ValidationErrorErrorCode);
        error.Message.Should().Contain("You don't have permission to change Email to this value");
        repo.Verify(r => r.UpdateAsync(It.IsAny<string>(), It.IsAny<BsonDocument>(), It.IsAny<BsonDocument>()), Times.Never);
    }

    [Fact]
    public async Task UpdateAsync_StayingInsideTheEditRule_Saves()
    {
        var repo = RepoHolding(OwnRow("r1"));
        var ctx = ContextWith(ObjectLiteral("{ Name: \"New\" }"));

        await NewService(repo, new Mock<IDataChangeEventPublisher>()).UpdateAsync(OwnRowsSchema(), ctx.Object, _insertInput);

        repo.Verify(r => r.UpdateAsync("Persons", It.IsAny<BsonDocument>(), It.Is<BsonDocument>(d => d["Name"] == "New")), Times.Once);
    }

    [Fact]
    public async Task BulkUpdateAsync_RowsLeavingTheEditRule_RefuseTheWholeUpdate()
    {
        var repo = Repo();
        repo.Setup(r => r.GetItemsAsync(It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>(),
                It.IsAny<BsonDocument>(), It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(new List<BsonDocument> { OwnRow("r1"), OwnRow("r2") });
        var ctx = ContextWith(ObjectLiteral("{ Email: \"someone@else.io\" }"));

        var act = () => NewService(repo, new Mock<IDataChangeEventPublisher>()).BulkUpdateAsync(OwnRowsSchema(), ctx.Object, _insertInput);

        var message = (await act.Should().ThrowAsync<GraphQLException>()).Which.Errors[0].Message;
        message.Should().Contain("Record r1: You don't have permission to change Email to this value");
        repo.Verify(r => r.UpdateManyAsync(It.IsAny<string>(), It.IsAny<BsonDocument>(), It.IsAny<BsonDocument>()), Times.Never);
    }

    [Fact]
    public async Task InsertAsync_ACreateRuleOnTheRecord_SeesCreatedByAsItWillBeStored()
    {
        var repo = Repo();
        repo.Setup(r => r.InsertAsync(It.IsAny<string>(), It.IsAny<BsonDocument>())).ReturnsAsync((string _, BsonDocument d) => d);
        var ctx = ContextWith(ObjectLiteral("{ Name: \"John\", Email: \"a@x.io\" }"));

        await NewService(repo, new Mock<IDataChangeEventPublisher>()).InsertAsync(RunnerSchema(PolicyOperation.WRITE, CreatorOnly), ctx.Object, _insertInput);

        repo.Verify(r => r.InsertAsync("Persons", It.Is<BsonDocument>(d => d["Email"] == "a@x.io")), Times.Once);
    }

    [Fact]
    public async Task InsertAsync_AFieldTheRuleRefuses_IsAnErrorNotASilentDrop()
    {
        var repo = Repo();
        var adminsOnly = Rule(ConditionSource.AUTH, "Roles", PolicyOperator.CONTAIN, ConditionSource.STATIC_VALUE, staticValue: "admin");
        var ctx = ContextWith(ObjectLiteral("{ Name: \"John\", Email: \"a@x.io\" }"));

        var act = () => NewService(repo, new Mock<IDataChangeEventPublisher>()).InsertAsync(RunnerSchema(PolicyOperation.WRITE, adminsOnly), ctx.Object, _insertInput);

        (await act.Should().ThrowAsync<GraphQLException>()).Which.Errors[0].Message.Should().Contain("You don't have permission to set Email");
        repo.Verify(r => r.InsertAsync(It.IsAny<string>(), It.IsAny<BsonDocument>()), Times.Never);
    }

    [Fact]
    public async Task InsertAsync_AnOwnCustomFieldWithoutAColumnRule_IsRefused()
    {
        // #271 (H2, spec rule 4; Q3 A): Email's own Write level is Custom and no column policy covers it, which the
        // console shows as "Nobody". It used to be written; it is now refused and nothing is written.
        var repo = Repo();
        repo.Setup(r => r.InsertAsync(It.IsAny<string>(), It.IsAny<BsonDocument>())).ReturnsAsync((string _, BsonDocument d) => d);
        var schema = RunnerSchema(PolicyOperation.WRITE, CreatorOnly);
        schema.Policies.Clear();
        var ctx = ContextWith(ObjectLiteral("{ Name: \"John\", Email: \"a@x.io\" }"));

        var act = () => NewService(repo, new Mock<IDataChangeEventPublisher>()).InsertAsync(schema, ctx.Object, _insertInput);

        var error = (await act.Should().ThrowAsync<GraphQLException>()).Which.Errors[0];
        error.Code.Should().Be(GraphQlConstant.ValidationErrorErrorCode);
        error.Message.Should().Contain("You don't have permission to set Email on this record");
        repo.Verify(r => r.InsertAsync(It.IsAny<string>(), It.IsAny<BsonDocument>()), Times.Never);
    }

    // ---- after-write queue: the response does not wait for the change event or the notification ----

    /// <summary>Records the queued work without running it, so a test decides when (and whether) it runs.</summary>
    private sealed class RecordingQueue : IAfterWriteQueue
    {
        public List<Func<Task>> Items { get; } = new();

        public Task<bool> EnqueueAsync(Func<Task> work)
        {
            Items.Add(work);
            return Task.FromResult(true);
        }

        public async Task RunAllAsync()
        {
            foreach (var item in Items.ToList())
                await item();
        }
    }

    private static MutationService NewQueuedService(
        Mock<IGqlDbRepository> repo, Mock<IDataChangeEventPublisher> pub, RecordingQueue queue, Mock<IMutationNotifier>? notifier = null) =>
        new(repo.Object, pub.Object, Resolver(), Principals(), NullLogger<MutationService>.Instance, notifier?.Object, queue);

    private static Mock<IMutationNotifier> Notifier() => new();

    [Fact]
    public async Task InsertAsync_WithQueue_ReturnsWithoutPublishing_ThenPublishesAndNotifiesWhenTheQueuedWorkRuns()
    {
        var repo = Repo();
        var pub = new Mock<IDataChangeEventPublisher>();
        var queue = new RecordingQueue();
        var notifier = Notifier();
        repo.Setup(r => r.InsertAsync(It.IsAny<string>(), It.IsAny<BsonDocument>()))
            .ReturnsAsync((string _, BsonDocument d) => d);
        var schema = Schema(fields: new() { Field("Name"), Field("Age", "Int") });
        var ctx = ContextWith(ObjectLiteral("{ Name: \"John\", Age: 30 }"));

        var result = await NewQueuedService(repo, pub, queue, notifier).InsertAsync(schema, ctx.Object, _insertInput);

        result.Acknowledged.Should().BeTrue();
        queue.Items.Should().ContainSingle();
        pub.Invocations.Should().BeEmpty();
        notifier.Invocations.Should().BeEmpty();
        await queue.RunAllAsync();
        pub.Verify(p => p.PublishAsync(schema, DataChangeOperation.Inserted,
            It.IsAny<List<BsonDocument>>(), null), Times.Once);
        notifier.Verify(n => n.NotifyRecordsChangedAsync(schema.SchemaName, RecordChangeKind.Insert, It.Is<string?>(id => !string.IsNullOrEmpty(id)), 1), Times.Once);
    }

    [Fact]
    public async Task UpdateAsync_WithQueue_ReturnsWithoutPublishing_ThenPublishesAndNotifiesWhenTheQueuedWorkRuns()
    {
        var repo = Repo();
        var pub = new Mock<IDataChangeEventPublisher>();
        var queue = new RecordingQueue();
        var notifier = Notifier();
        repo.Setup(r => r.GetItemAsync(It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>()))
            .ReturnsAsync(PersonDoc("id-1", "Old", 20));
        repo.Setup(r => r.UpdateAsync(It.IsAny<string>(), It.IsAny<BsonDocument>(), It.IsAny<BsonDocument>()))
            .ReturnsAsync(new ActionResponse { Acknowledged = true });
        var schema = Schema(fields: new() { Field("Name"), Field("Age", "Int") });
        var ctx = ContextWith(ObjectLiteral("{ Name: \"New\", Age: 25 }"));

        var result = await NewQueuedService(repo, pub, queue, notifier).UpdateAsync(schema, ctx.Object, _insertInput);

        result.Acknowledged.Should().BeTrue();
        queue.Items.Should().ContainSingle();
        pub.Invocations.Should().BeEmpty();
        notifier.Invocations.Should().BeEmpty();
        await queue.RunAllAsync();
        pub.Verify(p => p.PublishAsync(schema, DataChangeOperation.Updated, null,
            It.IsAny<List<UpdatedDocument>>()), Times.Once);
        notifier.Verify(n => n.NotifyRecordsChangedAsync(schema.SchemaName, RecordChangeKind.Update, It.Is<string?>(id => !string.IsNullOrEmpty(id)), 1), Times.Once);
    }

    [Fact]
    public async Task DeleteAsync_WithQueue_ReturnsWithoutPublishing_ThenPublishesAndNotifiesWhenTheQueuedWorkRuns()
    {
        var repo = Repo();
        var pub = new Mock<IDataChangeEventPublisher>();
        var queue = new RecordingQueue();
        var notifier = Notifier();
        repo.Setup(r => r.GetItemsAsync(It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>(),
                It.IsAny<BsonDocument>(), It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(new List<BsonDocument> { PersonDoc("id-9", "Del", 40) });
        repo.Setup(r => r.DeleteAsync(It.IsAny<string>(), It.IsAny<BsonDocument>()))
            .ReturnsAsync(new ActionResponse { Acknowledged = true });
        var schema = Schema(fields: new() { Field("Name") });
        var ctx = ContextWith(ObjectLiteral("{ isHardDelete: true }"));

        var result = await NewQueuedService(repo, pub, queue, notifier).DeleteAsync(schema, ctx.Object, _deleteInput);

        result.Acknowledged.Should().BeTrue();
        queue.Items.Should().ContainSingle();
        pub.Invocations.Should().BeEmpty();
        notifier.Invocations.Should().BeEmpty();
        await queue.RunAllAsync();
        pub.Verify(p => p.PublishAsync(schema, DataChangeOperation.Deleted,
            It.IsAny<List<BsonDocument>>(), null), Times.Once);
        notifier.Verify(n => n.NotifyRecordsChangedAsync(schema.SchemaName, RecordChangeKind.Delete, It.Is<string?>(id => !string.IsNullOrEmpty(id)), 1), Times.Once);
    }

    [Fact]
    public async Task BulkInsertAsync_WithQueue_QueuesOneItemThatPublishesAndNotifies()
    {
        var repo = Repo();
        var pub = new Mock<IDataChangeEventPublisher>();
        var notifier = Notifier();
        var queue = new RecordingQueue();
        repo.Setup(r => r.InsertManyAsync(It.IsAny<string>(), It.IsAny<List<BsonDocument>>()))
            .ReturnsAsync(new BulkActionResponse { Acknowledged = true, TotalImpactedData = 2 });
        var schema = Schema(fields: new() { Field("Name"), Field("Age", "Int") });
        var ctx = ContextWith(ListLiteral("[ { Name: \"A\", Age: 1 }, { Name: \"B\", Age: 2 } ]"));

        var result = await NewQueuedService(repo, pub, queue, notifier).BulkInsertAsync(schema, ctx.Object, _insertInput);

        result.TotalImpactedData.Should().Be(2);
        queue.Items.Should().ContainSingle();
        pub.Invocations.Should().BeEmpty();
        notifier.Invocations.Should().BeEmpty();
        await queue.RunAllAsync();
        pub.Verify(p => p.PublishAsync(schema, DataChangeOperation.Inserted,
            It.IsAny<List<BsonDocument>>(), null), Times.Once);
        notifier.Verify(n => n.NotifyBulkResultAsync(schema.SchemaName, "insert", true, 2), Times.Once);
        notifier.Verify(n => n.NotifyRecordsChangedAsync(schema.SchemaName, RecordChangeKind.Insert, null, 2), Times.Once);
    }

    [Fact]
    public async Task BulkUpdateAsync_WithQueue_QueuesOneItemThatPublishesAndNotifies()
    {
        var repo = Repo();
        var pub = new Mock<IDataChangeEventPublisher>();
        var notifier = Notifier();
        var queue = new RecordingQueue();
        repo.Setup(r => r.GetItemsAsync(It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>(),
                It.IsAny<BsonDocument>(), It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(new List<BsonDocument> { PersonDoc("id-1", "A", 1), PersonDoc("id-2", "B", 2) });
        repo.Setup(r => r.UpdateManyAsync(It.IsAny<string>(), It.IsAny<BsonDocument>(), It.IsAny<BsonDocument>()))
            .ReturnsAsync(new ActionResponse { Acknowledged = true });
        var schema = Schema(fields: new() { Field("Name"), Field("Age", "Int") });
        var ctx = ContextWith(ObjectLiteral("{ Name: \"Z\" }"));

        var result = await NewQueuedService(repo, pub, queue, notifier).BulkUpdateAsync(schema, ctx.Object, _insertInput);

        result.Acknowledged.Should().BeTrue();
        queue.Items.Should().ContainSingle();
        pub.Invocations.Should().BeEmpty();
        notifier.Invocations.Should().BeEmpty();
        await queue.RunAllAsync();
        pub.Verify(p => p.PublishAsync(schema, DataChangeOperation.Updated, null,
            It.IsAny<List<UpdatedDocument>>()), Times.Once);
        notifier.Verify(n => n.NotifyBulkResultAsync(schema.SchemaName, "update", true, It.IsAny<long>()), Times.Once);
    }

    [Fact]
    public async Task BulkDeleteAsync_WithQueue_QueuesEachBatchPublishThenOneNotification()
    {
        var repo = Repo();
        var pub = new Mock<IDataChangeEventPublisher>();
        var notifier = Notifier();
        var queue = new RecordingQueue();
        repo.SetupSequence(r => r.GetItemsBatchAsync(It.IsAny<string>(), It.IsAny<BsonDocument>(),
                It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<long>()))
            .ReturnsAsync(Batch(PersonDoc("id-1", "A", 1)))
            .ReturnsAsync(Batch(PersonDoc("id-2", "B", 2)))
            .ReturnsAsync(Batch());
        repo.Setup(r => r.InsertManyAsync(It.IsAny<string>(), It.IsAny<List<BsonDocument>>()))
            .ReturnsAsync(new BulkActionResponse { Acknowledged = true, TotalImpactedData = 1 });
        repo.Setup(r => r.DeleteManyAsync(It.IsAny<string>(), It.IsAny<BsonDocument>()))
            .ReturnsAsync(new ActionResponse { Acknowledged = true, TotalImpactedData = 1 });
        var schema = Schema(fields: new() { Field("Name") });
        var ctx = ContextWith(ObjectLiteral("{ isHardDelete: false }"));

        var result = await NewQueuedService(repo, pub, queue, notifier).BulkDeleteAsync(schema, ctx.Object, _deleteInput);

        result.TotalImpactedData.Should().Be(2);
        queue.Items.Should().HaveCount(3);
        pub.Invocations.Should().BeEmpty();
        notifier.Invocations.Should().BeEmpty();
        await queue.RunAllAsync();
        pub.Verify(p => p.PublishInChunksAsync(schema, DataChangeOperation.Deleted,
            It.IsAny<IReadOnlyList<BsonDocument>>()), Times.Exactly(2));
        notifier.Verify(n => n.NotifyBulkResultAsync(schema.SchemaName, "delete", true, 2), Times.Once);
        notifier.Verify(n => n.NotifyRecordsChangedAsync(schema.SchemaName, RecordChangeKind.Delete, null, 2), Times.Once);
    }
}
