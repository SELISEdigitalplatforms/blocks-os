using Blocks.Genesis.Entities.Data;
using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Mappers;
using System.Text.Json;
using DataGateway.DomainService.Models.Export;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Services;
using DataGateway.DomainService.Validators;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using Microsoft.Extensions.DependencyInjection;
using DataGateway.DomainService.Models.Responses;
using DataGateway.DomainService.Tests.Infrastructure;

namespace DataGateway.DomainService.Tests.Services;

[Collection("ContextSerial")]
public class SchemaExportServiceTests
{
    private readonly Mock<IMessageClient> _message = new();
    private readonly Mock<IDbRepository> _repo = new();
    private readonly SchemaExportService _service;

    public SchemaExportServiceTests()
    {
        BlocksTestContext.Set();
        _service = new SchemaExportService(_message.Object, _repo.Object, NullLogger<SchemaExportService>.Instance);
    }

    [Fact]
    public async Task InitiateExport_PublishesEvent()
    {
        var result = await _service.InitiateExportAsync(new ExportSchemaRequest { ExportOption = SchemaExportOption.All, MessageCoRelationId = "c1" });

        result.IsSuccess.Should().BeTrue();
        result.Data!.ItemId.Should().NotBeNullOrEmpty();
        _message.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<SchemaExportEvent>>()), Times.Once);
    }

    private void GivenSchemas(params SchemaDefinition[] schemas) =>
        _repo.Setup(r => r.GetItemsAsync<SchemaDefinition, SchemaDefinition>(It.IsAny<FilterDefinition<SchemaDefinition>>(), null, "p"))
            .ReturnsAsync(schemas.ToList());

    private static SchemaDefinition Schema(string name, string id, params FieldDefinition[] fields) =>
        new() { SchemaName = name, ItemId = id, CollectionName = name + "s", SchemaType = SchemaType.Entity, Fields = fields.ToList() };

    private async Task<System.Text.Json.Nodes.JsonObject> ExportAsync(SchemaExportOption option, List<string>? names = null)
    {
        var (bytes, _) = await _service.BuildExportBytesAsync(new SchemaExportEvent { FileId = "f1", ProjectKey = "p", ExportOption = option, SchemaNames = names });
        return System.Text.Json.Nodes.JsonNode.Parse(bytes)!.AsObject();
    }

    private static List<SchemaExportDocument> SchemasOf(System.Text.Json.Nodes.JsonObject file) =>
        file["Schemas"].Deserialize<List<SchemaExportDocument>>()!;

    [Fact]
    public async Task BuildExportBytes_SchemaOnly_NoPolicyOrValidationFetch()
    {
        GivenSchemas(Schema("Person", "s1", new FieldDefinition { Name = "Email", Type = "String" }));

        var (bytes, fileName) = await _service.BuildExportBytesAsync(new SchemaExportEvent { FileId = "f1", ProjectKey = "p", ExportOption = SchemaExportOption.Schema });

        bytes.Should().NotBeEmpty();
        fileName.Should().StartWith("schema_export_");
        _repo.Verify(r => r.GetItemsAsync<DataAccessPolicy, DataAccessPolicy>(It.IsAny<FilterDefinition<DataAccessPolicy>>(), null, It.IsAny<string>()), Times.Never);
        _repo.Verify(r => r.GetItemsAsync<DataValidation, DataValidation>(It.IsAny<FilterDefinition<DataValidation>>(), null, It.IsAny<string>()), Times.Never);
        _repo.Verify(r => r.GetItemsAsync<SchemaIndexDefinition, SchemaIndexDefinition>(It.IsAny<FilterDefinition<SchemaIndexDefinition>>(), null, It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task BuildExportBytes_RejectsMissingTargetBeforeReading()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _service.BuildExportBytesAsync(
            new SchemaExportEvent { FileId = "f1", ProjectKey = "", ExportOption = SchemaExportOption.Schema }));
        _repo.VerifyNoOtherCalls();
    }

    private List<BsonDocument> CaptureSchemaFilters()
    {
        var sent = new List<BsonDocument>();
        _repo.Setup(r => r.GetItemsAsync<SchemaDefinition, SchemaDefinition>(It.IsAny<FilterDefinition<SchemaDefinition>>(), null, "p"))
            .Callback<FilterDefinition<SchemaDefinition>, SortDefinition<SchemaDefinition>?, string>((filter, _, _) => sent.Add(RenderFilter(filter)))
            .ReturnsAsync(new List<SchemaDefinition>());
        return sent;
    }

    [Fact]
    public async Task BuildExportBytes_NeverExportsSystemEntities()
    {
        var sent = CaptureSchemaFilters();

        await _service.BuildExportBytesAsync(new SchemaExportEvent { FileId = "f1", ProjectKey = "p", ExportOption = SchemaExportOption.Schema });

        sent.Should().ContainSingle();
        sent[0]["IsSystemEntity"].Should().Be(new BsonDocument("$ne", true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BuildExportBytes_WithoutSchemaNames_ReadsEveryNonSystemSchema(bool emptyList)
    {
        // H1: null or empty
        var sent = CaptureSchemaFilters();

        await ExportAsync(SchemaExportOption.Schema, emptyList ? [] : null);

        sent.Should().ContainSingle().Which.Should().BeEquivalentTo(new BsonDocument("IsSystemEntity", new BsonDocument("$ne", true)));
    }

    [Fact]
    public async Task BuildExportBytes_WithSchemaNames_ReadsExactlyThoseNonSystemSchemas()
    {
        // H2, C9: the names are an exact $in next to the system-entity exclusion, so a named system entity or an
        // unknown name selects nothing.
        var sent = CaptureSchemaFilters();

        await ExportAsync(SchemaExportOption.Schema, ["Order", "Nope", "User"]);

        sent.Should().ContainSingle();
        sent[0]["IsSystemEntity"].Should().Be(new BsonDocument("$ne", true));
        sent[0]["SchemaName"].Should().Be(new BsonDocument("$in", new BsonArray { "Order", "Nope", "User" }));
    }

    [Fact]
    public async Task InitiateExport_CarriesTheSchemaNames_AndNullForNone()
    {
        var sent = new List<SchemaExportEvent>();
        _message.Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<SchemaExportEvent>>()))
            .Callback<ConsumerMessage<SchemaExportEvent>>(m => sent.Add(m.Payload));

        await _service.InitiateExportAsync(new ExportSchemaRequest { ExportOption = SchemaExportOption.Indexes, SchemaNames = ["Order"] });
        await _service.InitiateExportAsync(new ExportSchemaRequest { ExportOption = SchemaExportOption.Schema, SchemaNames = [] });

        sent[0].SchemaNames.Should().Equal("Order");
        sent[0].ExportOption.Should().Be(SchemaExportOption.Indexes);
        sent[1].SchemaNames.Should().BeNull();
    }

    private static BsonDocument RenderFilter<T>(FilterDefinition<T> filter) =>
        filter.Render(new RenderArgs<T>(
            MongoDB.Bson.Serialization.BsonSerializer.SerializerRegistry.GetSerializer<T>(),
            MongoDB.Bson.Serialization.BsonSerializer.SerializerRegistry));

    [Fact]
    public async Task BuildExportBytes_All_FetchesPoliciesValidationsAndIndexes_OnceEach()
    {
        // H4 (All = 7) and the performance budget: at most one unpaged read per collection.
        SchemaExportOption.All.Should().Be((SchemaExportOption)7);
        GivenSchemas(Schema("Person", "s1", new FieldDefinition { Name = "Email", Type = "String" }));
        _repo.Setup(r => r.GetItemsAsync<DataAccessPolicy, DataAccessPolicy>(It.IsAny<FilterDefinition<DataAccessPolicy>>(), null, "p")).ReturnsAsync([]);
        _repo.Setup(r => r.GetItemsAsync<DataValidation, DataValidation>(It.IsAny<FilterDefinition<DataValidation>>(), null, "p")).ReturnsAsync([]);
        _repo.Setup(r => r.GetItemsAsync<SchemaIndexDefinition, SchemaIndexDefinition>(It.IsAny<FilterDefinition<SchemaIndexDefinition>>(), null, "p")).ReturnsAsync([]);

        var file = await ExportAsync(SchemaExportOption.All);

        file["Options"]!.AsArray().Select(o => o!.GetValue<string>()).Should().Equal("Schema", "AccessPolicies", "ValidationRules", "Indexes");
        _repo.Verify(r => r.GetItemsAsync<SchemaDefinition, SchemaDefinition>(It.IsAny<FilterDefinition<SchemaDefinition>>(), null, "p"), Times.Once);
        _repo.Verify(r => r.GetItemsAsync<DataAccessPolicy, DataAccessPolicy>(It.IsAny<FilterDefinition<DataAccessPolicy>>(), null, "p"), Times.Once);
        _repo.Verify(r => r.GetItemsAsync<DataValidation, DataValidation>(It.IsAny<FilterDefinition<DataValidation>>(), null, "p"), Times.Once);
        _repo.Verify(r => r.GetItemsAsync<SchemaIndexDefinition, SchemaIndexDefinition>(It.IsAny<FilterDefinition<SchemaIndexDefinition>>(), null, "p"), Times.Once);
        _repo.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task BuildExportBytes_WritesTheVersion2Object_WithARecomputableHash()
    {
        // H5, H6
        GivenSchemas(Schema("Person", "s1", new FieldDefinition { Name = "Email", Type = "String" }));

        var file = await ExportAsync(SchemaExportOption.Schema);

        file["Format"]!.GetValue<string>().Should().Be("blocks.data.schema-export");
        file["SchemaVersion"]!.GetValue<int>().Should().Be(2);
        DateTime.Parse(file["ExportedAt"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture).Should().BeCloseTo(DateTime.Now, TimeSpan.FromMinutes(1));
        file["Options"]!.AsArray().Select(o => o!.GetValue<string>()).Should().Equal("Schema");
        file["ContentHash"]!.GetValue<string>().Should().Be(SchemaExchangeCodec.ContentHash(file["Options"], file["Schemas"]));
        file["Schemas"]!.AsArray().Should().ContainSingle();
    }

    [Fact]
    public async Task BuildExportBytes_WithIndexes_WritesEachSchemasIndexRows_AndAnEmptyListForNone()
    {
        // H3, example 1: schemas in stored-name ordinal order.
        GivenSchemas(
            Schema("Order", "o1", new FieldDefinition { Name = "email", Type = "String", IsUniqueData = true }),
            Schema("Customer", "c1", new FieldDefinition { Name = "name", Type = "String" }));
        var filters = new List<BsonDocument>();
        _repo.Setup(r => r.GetItemsAsync<SchemaIndexDefinition, SchemaIndexDefinition>(It.IsAny<FilterDefinition<SchemaIndexDefinition>>(), null, "p"))
            .Callback<FilterDefinition<SchemaIndexDefinition>, SortDefinition<SchemaIndexDefinition>?, string>((f, _, _) => filters.Add(RenderFilter(f)))
            .ReturnsAsync(
            [
                new SchemaIndexDefinition { SchemaDefinitionItemId = "o1", Name = "name_-1_email_1", IsUnique = false, Fields = [new IndexFieldSpec { FieldName = "name", Direction = -1 }, new IndexFieldSpec { FieldName = "email", Direction = 1 }] },
                new SchemaIndexDefinition { SchemaDefinitionItemId = "o1", Name = "email_1", IsUnique = true, Fields = [new IndexFieldSpec { FieldName = "email", Direction = 1 }] },
            ]);

        var file = await ExportAsync(SchemaExportOption.Indexes);
        var schemas = SchemasOf(file);

        filters.Should().ContainSingle().Which["SchemaDefinitionItemId"].Should().Be(new BsonDocument("$in", new BsonArray { "c1", "o1" }));
        file["Options"]!.AsArray().Select(o => o!.GetValue<string>()).Should().Equal("Schema", "Indexes");
        schemas.Select(s => s.SchemaName).Should().Equal("Customer", "Order");
        schemas[0].Indexes.Should().BeEmpty();
        schemas[1].Indexes!.Select(i => i.Name).Should().Equal("email_1", "name_-1_email_1");
        schemas[1].Indexes![0].Should().BeEquivalentTo(new ExportIndexDefinition { Name = "email_1", IsUnique = true, Fields = [new ExportIndexField { FieldName = "email", Direction = 1 }] });
        schemas[1].Indexes![1].Fields.Select(f => (f.FieldName, f.Direction)).Should().Equal(("name", -1), ("email", 1));
        file["Schemas"]![0]!["Indexes"]!.AsArray().Should().BeEmpty();
    }

    [Theory]
    [InlineData(SchemaExportOption.Schema)]
    [InlineData(SchemaExportOption.AccessPolicies)]
    [InlineData(SchemaExportOption.ValidationRules)]
    [InlineData(SchemaExportOption.AccessPolicies | SchemaExportOption.ValidationRules)]
    public async Task BuildExportBytes_WithTodaysOptions_WritesTodaysDocuments_WithoutIndexes(SchemaExportOption option)
    {
        // C1, example 2: the documents are the ones the version 1 exporter built, inside the envelope.
        var person = Schema("Person", "s1", new FieldDefinition { Name = "Email", Type = "String" });
        GivenSchemas(person);
        var policy = new DataAccessPolicy { SchemaName = "Person", PolicyName = "R1", PolicyType = PolicyType.RLS, Operation = PolicyOperation.READ };
        var cls = new DataAccessPolicy { SchemaName = "Person", PolicyName = "C1", PolicyType = PolicyType.CLS, Operation = PolicyOperation.READ, FieldNames = ["Email"] };
        var validation = new DataValidation { SchemaId = "s1", FieldName = "Email", Validations = [new ValidationRule { Type = ValidationType.NotEmpty, IsActive = true }] };
        _repo.Setup(r => r.GetItemsAsync<DataAccessPolicy, DataAccessPolicy>(It.IsAny<FilterDefinition<DataAccessPolicy>>(), null, "p")).ReturnsAsync([policy, cls]);
        _repo.Setup(r => r.GetItemsAsync<DataValidation, DataValidation>(It.IsAny<FilterDefinition<DataValidation>>(), null, "p")).ReturnsAsync([validation]);

        var file = await ExportAsync(option);

        var expected = new List<SchemaDefinition> { person }.MapToExportDocuments(
            option.HasFlag(SchemaExportOption.AccessPolicies) ? [policy, cls] : [],
            option.HasFlag(SchemaExportOption.ValidationRules) ? [validation] : [],
            option);
        file["Schemas"]!.ToJsonString().Should().Be(System.Text.Json.JsonSerializer.Serialize(expected));
        file["Schemas"]![0]!.AsObject().ContainsKey("Indexes").Should().BeFalse();
        var field = file["Schemas"]![0]!["Fields"]![0]!;
        (field["AccessPolicies"] is null).Should().Be(!option.HasFlag(SchemaExportOption.AccessPolicies));
        (field["ValidationRules"] is null).Should().Be(!option.HasFlag(SchemaExportOption.ValidationRules));
        _repo.Verify(r => r.GetItemsAsync<SchemaIndexDefinition, SchemaIndexDefinition>(It.IsAny<FilterDefinition<SchemaIndexDefinition>>(), null, It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task BuildExportBytes_IgnoresOptionBitsAboveIndexes()
    {
        GivenSchemas();

        var file = await ExportAsync((SchemaExportOption)(8 | 1));

        file["Options"]!.AsArray().Select(o => o!.GetValue<string>()).Should().Equal("Schema", "AccessPolicies");
    }

    [Fact]
    public async Task BuildExportBytes_WritesEachFieldsRequiredOn()
    {
        // H7 (export side)
        GivenSchemas(Schema("Person", "s1",
            new FieldDefinition { Name = "Email", Type = "String", RequiredOn = RequiredOn.Both },
            new FieldDefinition { Name = "Nick", Type = "String" }));

        var file = await ExportAsync(SchemaExportOption.Schema);

        file["Schemas"]![0]!["Fields"]!.AsArray().Select(f => f!["RequiredOn"]!.GetValue<int>())
            .Should().Equal((int)RequiredOn.Both, (int)RequiredOn.None);
    }

    [Fact]
    public async Task BuildExportBytes_ExportsEveryRow_BeyondTheOldCaps()
    {
        // C3: 1001 schemas, 5001 policies and 5001 validations, all in the file.
        var schemas = Enumerable.Range(0, 1001).Select(i => Schema($"S{i:D4}", $"id{i}", new FieldDefinition { Name = "F", Type = "String" })).ToArray();
        GivenSchemas(schemas);
        _repo.Setup(r => r.GetItemsAsync<DataAccessPolicy, DataAccessPolicy>(It.IsAny<FilterDefinition<DataAccessPolicy>>(), null, "p"))
            .ReturnsAsync(Enumerable.Range(0, 5001).Select(i => new DataAccessPolicy { SchemaName = $"S{i % 1001:D4}", PolicyName = $"P{i}", PolicyType = PolicyType.RLS }).ToList());
        _repo.Setup(r => r.GetItemsAsync<DataValidation, DataValidation>(It.IsAny<FilterDefinition<DataValidation>>(), null, "p"))
            .ReturnsAsync(Enumerable.Range(0, 5001).Select(i => new DataValidation { SchemaId = $"id{i % 1001}", FieldName = "F", Validations = [new ValidationRule { Type = ValidationType.NotEmpty }] }).ToList());

        var written = SchemasOf(await ExportAsync(SchemaExportOption.AccessPolicies | SchemaExportOption.ValidationRules));

        written.Should().HaveCount(1001);
        written.Sum(s => s.RowLevelPolicies.Count).Should().Be(5001);
        written.Sum(s => s.Fields.Sum(f => f.ValidationRules!.Count)).Should().Be(5001);
    }

    [Fact]
    public async Task BuildExportBytes_ReferenceField_PreservesReferenceFieldType()
    {
        GivenSchemas(new SchemaDefinition
        {
            SchemaName = "Agreement",
            ItemId = "s1",
            Fields = new()
            {
                new FieldDefinition
                {
                    Name = "Signatories.Signature.CoordinateId",
                    Type = "String",
                    IsReferenceField = true,
                    ReferenceFieldType = "Signature"
                }
            }
        });

        var documents = SchemasOf(await ExportAsync(SchemaExportOption.Schema));

        documents[0].Fields[0].ReferenceFieldType.Should().Be("Signature");
    }

    [Fact]
    public async Task InsertExportRecord_WritesOneAuditRow_AndNoSchemaExportRecord()
    {
        BlocksTestContext.Set(userId: "exporter-1", tenantId: "p");
        BsonDocument? written = null;
        _repo.Setup(r => r.InsertAsync("ObjectAuditLogs", It.IsAny<BsonDocument>(), "p"))
            .Callback((string _, BsonDocument d, string _) => written = d)
            .ReturnsAsync((string _, BsonDocument d, string _) => d);

        await _service.InsertExportRecordAsync(new SchemaExportEvent { FileId = "f1", ProjectKey = "p", ExportOption = SchemaExportOption.All }, "file.json");

        _repo.Verify(r => r.InsertAsync("ObjectAuditLogs", It.IsAny<BsonDocument>(), "p"), Times.Once);
        _repo.Verify(r => r.InsertAsync("SchemaExportRecords", It.IsAny<BsonDocument>(), It.IsAny<string>()), Times.Never);
        written.Should().NotBeNull();
        written!["Action"].AsString.Should().Be("schema-export");
        written["ResourceType"].AsString.Should().Be("SchemaExport");
        written["ResourceId"].AsString.Should().Be("f1");
        written["UserId"].AsString.Should().Be("exporter-1");
        written["CreatedBy"].AsString.Should().Be("exporter-1");
        written["TenantId"].AsString.Should().Be("p");
        written["Granted"].AsBoolean.Should().BeTrue();
        written["_id"].IsString.Should().BeTrue();
        written["CreatedDate"].IsValidDateTime.Should().BeTrue();
        written.Contains("Record").Should().BeFalse();
        var detail = System.Text.Json.JsonDocument.Parse(written["Detail"].AsString).RootElement;
        detail.GetProperty("FileName").GetString().Should().Be("file.json");
        detail.GetProperty("ExportOption").GetString().Should().Be("All");
        BlocksTestContext.Clear();
    }
}

[Collection("ContextSerial")]
public class SchemaImportServiceTests
{
    private readonly Mock<IMessageClient> _message = new();
    private readonly Mock<IDbRepository> _repo = new();
    private readonly Mock<ISchemaIndexService> _indexes = new();
    private readonly Mock<IServiceScopeFactory> _scopes = new();
    private readonly List<string> _calls = [];
    private readonly SchemaImportService _service;

    public SchemaImportServiceTests()
    {
        var provider = new Mock<IServiceProvider>();
        provider.Setup(p => p.GetService(typeof(ISchemaIndexService))).Returns(_indexes.Object);
        var scope = new Mock<IServiceScope>();
        scope.Setup(x => x.ServiceProvider).Returns(provider.Object);
        _scopes.Setup(f => f.CreateScope()).Returns(scope.Object);

        BlocksTestContext.Set();
        _repo.Setup(r => r.GetItemsAsync<SchemaDefinition, SchemaDefinition>(It.IsAny<FilterDefinition<SchemaDefinition>>(), null, "p"))
            .ReturnsAsync(new List<SchemaDefinition>());
        _repo.Setup(r => r.GetItemsAsync<DataValidation, DataValidation>(It.IsAny<FilterDefinition<DataValidation>>(), null, "p"))
            .ReturnsAsync(new List<DataValidation>());
        _repo.Setup(r => r.UpsertManyAsync(It.IsAny<List<SchemaDefinition>>(), "p")).ReturnsAsync(new ActionResponse { Acknowledged = true });
        _repo.Setup(r => r.InsertManyAsync(It.IsAny<List<SchemaChangeLog>>(), "p")).ReturnsAsync(new List<SchemaChangeLog>());
        _repo.Setup(r => r.InsertManyAsync(It.IsAny<List<DataAccessPolicy>>(), "p")).ReturnsAsync(new List<DataAccessPolicy>());
        _repo.Setup(r => r.InsertManyAsync(It.IsAny<List<DataValidation>>(), "p")).ReturnsAsync(new List<DataValidation>());
        _repo.Setup(r => r.UpsertManyAsync(It.IsAny<List<SchemaDefinition>>(), "p"))
            .Callback(() => _calls.Add("upsert")).ReturnsAsync(new ActionResponse { Acknowledged = true });
        _indexes.Setup(i => i.DeleteIndexAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>()))
            .Callback((string id, string _, bool _) => _calls.Add("drop " + id))
            .ReturnsAsync(new ServiceResponse<ActionResponse>().SetSuccess(new ActionResponse { Acknowledged = true }));
        _indexes.Setup(i => i.CreateIndexAsync(It.IsAny<CreateSchemaIndexRequest>(), It.IsAny<string>(), It.IsAny<bool>()))
            .Callback((CreateSchemaIndexRequest r, string _, bool _) => _calls.Add("create " + r.Fields[0].FieldName))
            .ReturnsAsync(new ServiceResponse<ActionResponse>().SetSuccess(new ActionResponse { Acknowledged = true }));
        _service = new SchemaImportService(_message.Object, _repo.Object, NullLogger<SchemaImportService>.Instance, new SchemaImportValidator(_repo.Object), _scopes.Object);
    }

    private static byte[] Json(object o) => System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(o);

    [Fact]
    public async Task ProcessImport_RejectsMissingTargetBeforeWriting()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _service.ProcessImportAsync(
            new SchemaImportEvent { FileId = "f1", ProjectKey = "" }, Json(new List<SchemaExportDocument>())));
        _repo.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task InitiateImport_PublishesEvent()
    {
        // #99: the apply reads the file and needs the reviewed items (setup only; the assertions are unchanged).
        BlocksTestContext.Set(tenantId: "p");
        var reader = new Mock<ISchemaImportFileReader>();
        reader.Setup(r => r.ReadAsync("f1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Json(new List<SchemaExportDocument> { Doc("Tag", SchemaType.Entity, Field("Label")) }));
        var validator = new SchemaImportValidator(_repo.Object);
        var service = new SchemaImportService(_message.Object, _repo.Object, NullLogger<SchemaImportService>.Instance, validator, _scopes.Object,
            new SchemaImportAnalyzer(_repo.Object, validator), reader.Object);

        var result = await service.InitiateImportAsync(new ImportSchemaRequest { FileId = "f1", MessageCoRelationId = "c1", Items = [new ImportSchemaItem { SchemaName = "Tag" }] });

        result.IsSuccess.Should().BeTrue();
        result.Data!.ItemId.Should().Be("f1");
        _message.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<SchemaImportEvent>>()), Times.Once);
    }

    [Fact]
    public async Task ProcessImport_InvalidJson_Throws()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.ProcessImportAsync(new SchemaImportEvent { FileId = "f1", ProjectKey = "p" }, new byte[] { 0x01, 0x02 }));
    }

    [Fact]
    public async Task ProcessImport_EmptyDocuments_ReturnsZero()
    {
        var count = await _service.ProcessImportAsync(new SchemaImportEvent { FileId = "f1", ProjectKey = "p" }, Json(new List<SchemaExportDocument>()));
        count.Should().Be(0);
    }

    [Fact]
    public async Task ProcessImport_ValidationFails_Throws()
    {
        var docs = new List<SchemaExportDocument> { new() { SchemaName = "", Fields = new() } };
        await Assert.ThrowsAsync<SchemaImportValidationException>(() =>
            _service.ProcessImportAsync(new SchemaImportEvent { FileId = "f1", ProjectKey = "p" }, Json(docs)));
    }

    [Fact]
    public async Task ProcessImport_NewSchema_Upserts()
    {
        var docs = new List<SchemaExportDocument>
        {
            new()
            {
                SchemaName = "Person",
                CollectionName = "Persons",
                SchemaType = SchemaType.Entity,
                Fields = new() { new ExportFieldDefinition { Name = "Email", Type = "String" } }
            }
        };

        var count = await _service.ProcessImportAsync(new SchemaImportEvent { FileId = "f1", ProjectKey = "p" }, Json(docs));

        count.Should().Be(1);
        _repo.Verify(r => r.UpsertManyAsync(It.IsAny<List<SchemaDefinition>>(), "p"), Times.Once);
    }

    [Fact]
    public async Task ProcessImport_ReferenceFieldPathLongerThanFiftyCharacters_Upserts()
    {
        const string referenceFieldPath =
            "Signatories.Signature.SignaturePostInfoCoordinateFormFieldValues.CoordinateId";
        var docs = new List<SchemaExportDocument>
        {
            new()
            {
                SchemaName = "Agreement",
                CollectionName = "Agreements",
                SchemaType = SchemaType.Entity,
                Fields = new()
                {
                    new ExportFieldDefinition
                    {
                        Name = referenceFieldPath,
                        Type = "String",
                        IsReferenceField = true
                    }
                }
            }
        };

        var count = await _service.ProcessImportAsync(
            new SchemaImportEvent { FileId = "f1", ProjectKey = "p" }, Json(docs));

        count.Should().Be(1);
        _repo.Verify(r => r.UpsertManyAsync(
            It.Is<List<SchemaDefinition>>(schemas =>
                schemas[0].Fields.Any(field => field.Name == referenceFieldPath)), "p"), Times.Once);
    }

    [Fact]
    public async Task ProcessImport_ReferenceFieldWithSegmentLongerThanFiftyCharacters_Throws()
    {
        var docs = new List<SchemaExportDocument>
        {
            new()
            {
                SchemaName = "Agreement",
                CollectionName = "Agreements",
                SchemaType = SchemaType.Entity,
                Fields = new()
                {
                    new ExportFieldDefinition
                    {
                        Name = $"Signatories.{new string('A', 51)}.CoordinateId",
                        Type = "String",
                        IsReferenceField = true
                    }
                }
            }
        };

        var exception = await Assert.ThrowsAsync<SchemaImportValidationException>(() =>
            _service.ProcessImportAsync(
                new SchemaImportEvent { FileId = "f1", ProjectKey = "p" }, Json(docs)));

        exception.Message.Should().Contain("must be between 1 and 50 characters");
    }

    [Fact]
    public async Task ProcessImport_LegacyNestedReferenceFields_RestoresReferenceFieldType()
    {
        var docs = new List<SchemaExportDocument>
        {
            new()
            {
                SchemaName = "Agreement",
                CollectionName = "Agreements",
                SchemaType = SchemaType.Entity,
                Fields = new()
                {
                    new ExportFieldDefinition { Name = "Signatories", Type = "Signatory" },
                    new ExportFieldDefinition
                    {
                        Name = "Signatories.Signature.CoordinateId",
                        Type = "String",
                        IsReferenceField = true
                    }
                }
            },
            new()
            {
                SchemaName = "Signatory",
                SchemaType = SchemaType.Dto,
                Fields = new() { new ExportFieldDefinition { Name = "Signature", Type = "Signature" } }
            },
            new()
            {
                SchemaName = "Signature",
                SchemaType = SchemaType.Dto,
                Fields = new() { new ExportFieldDefinition { Name = "CoordinateId", Type = "String" } }
            }
        };

        var count = await _service.ProcessImportAsync(
            new SchemaImportEvent { FileId = "f1", ProjectKey = "p" }, Json(docs));

        count.Should().Be(3);
        _repo.Verify(r => r.UpsertManyAsync(
            It.Is<List<SchemaDefinition>>(schemas => schemas
                .Single(schema => schema.SchemaName == "Agreement")
                .Fields.Single(field => field.Name == "Signatories.Signature.CoordinateId")
                .ReferenceFieldType == "Signature"), "p"), Times.Once);
    }

    [Fact]
    public async Task ProcessImport_WithPoliciesAndValidations_InsertsThem()
    {
        var docs = new List<SchemaExportDocument>
        {
            new()
            {
                SchemaName = "Person",
                CollectionName = "Persons",
                SchemaType = SchemaType.Dto,
                RowLevelPolicies = new() { new ExportAccessPolicy { PolicyName = "R1", Operation = PolicyOperation.READ } },
                Fields = new()
                {
                    new ExportFieldDefinition
                    {
                        Name = "Email",
                        Type = "String",
                        AccessPolicies = new() { new ExportAccessPolicy { PolicyName = "C1", PolicyType = PolicyType.CLS, Operation = PolicyOperation.READ } },
                        ValidationRules = new() { new ExportValidationRule { Type = ValidationType.NotEmpty, IsActive = true } }
                    }
                }
            }
        };

        _repo.Setup(r => r.DeleteManyAsync(It.IsAny<FilterDefinition<DataAccessPolicy>>(), "p")).ReturnsAsync(new ActionResponse());

        var count = await _service.ProcessImportAsync(new SchemaImportEvent { FileId = "f1", ProjectKey = "p" }, Json(docs));

        count.Should().Be(1);
        _repo.Verify(r => r.InsertManyAsync(It.Is<List<DataAccessPolicy>>(l => l.Count == 2), "p"), Times.Once);
        _repo.Verify(r => r.InsertManyAsync(It.Is<List<DataValidation>>(l => l.Count == 1), "p"), Times.Once);
    }

    [Fact]
    public async Task ProcessImport_ExistingSchema_UpdatesInPlace()
    {
        _repo.Setup(r => r.GetItemsAsync<SchemaDefinition, SchemaDefinition>(It.IsAny<FilterDefinition<SchemaDefinition>>(), null, "p"))
            .ReturnsAsync(new List<SchemaDefinition> { new() { ItemId = "existing", SchemaName = "Person", SchemaType = SchemaType.Entity } });

        var docs = new List<SchemaExportDocument>
        {
            new() { SchemaName = "Person", CollectionName = "Persons", SchemaType = SchemaType.Entity, Fields = new() { new ExportFieldDefinition { Name = "Email", Type = "String" } } }
        };

        var count = await _service.ProcessImportAsync(new SchemaImportEvent { FileId = "f1", ProjectKey = "p" }, Json(docs));

        count.Should().Be(1);
        _repo.Verify(r => r.UpsertManyAsync(It.Is<List<SchemaDefinition>>(l => l[0].ItemId == "existing"), "p"), Times.Once);
    }

    // ---- #417: collection-name conflicts on import (§6.1, §6.2) ----

    private static SchemaExportDocument EntityDoc(string name, string collection) => new()
    {
        SchemaName = name, CollectionName = collection, SchemaType = SchemaType.Entity,
        Fields = new() { new ExportFieldDefinition { Name = "Title", Type = "String" } }
    };

    private static string RenderFilter(FilterDefinition<SchemaDefinition> filter) =>
        filter.Render(new RenderArgs<SchemaDefinition>(
            MongoDB.Bson.Serialization.BsonSerializer.SerializerRegistry.GetSerializer<SchemaDefinition>(),
            MongoDB.Bson.Serialization.BsonSerializer.SerializerRegistry)).ToString();

    /// <summary>
    /// Stored tenant schemas, answered per read the way MongoDB would: the system-entity read gets none, the
    /// conflict read (the only one with $or) gets every stored schema, the upsert's exact-case $in read gets
    /// the ordinal name matches. Records each read's databaseName.
    /// </summary>
    private List<string> GivenStoredSchemas(params SchemaDefinition[] stored)
    {
        var databases = new List<string>();
        _repo.Setup(r => r.GetItemsAsync<SchemaDefinition, SchemaDefinition>(It.IsAny<FilterDefinition<SchemaDefinition>>(), null, It.IsAny<string>()))
            .ReturnsAsync((FilterDefinition<SchemaDefinition> filter, SortDefinition<SchemaDefinition>? _, string database) =>
            {
                databases.Add(database);
                var rendered = RenderFilter(filter);
                if (rendered.Contains("\"IsSystemEntity\" : true", StringComparison.Ordinal))
                    return [];
                // Copies, as MongoDB returns: an import that changes what it read never changes what is stored.
                if (rendered.Contains("$or", StringComparison.Ordinal))
                    return stored.Select(Copy).ToList();
                return stored.Where(s => rendered.Contains($"\"{s.SchemaName}\"", StringComparison.Ordinal)).Select(Copy).ToList();
            });
        return databases;
    }

    private static SchemaDefinition Copy(SchemaDefinition schema) =>
        MongoDB.Bson.Serialization.BsonSerializer.Deserialize<SchemaDefinition>(schema.ToBsonDocument());

    private Task<int> ImportAsync(params SchemaExportDocument[] docs) =>
        _service.ProcessImportAsync(new SchemaImportEvent { FileId = "f1", ProjectKey = "p" }, Json(docs.ToList()));

    [Fact]
    public async Task ProcessImport_NewSchemaUsingAnExistingCollection_ImportsNothing()
    {
        // E5 / C6
        GivenStoredSchemas(new SchemaDefinition { ItemId = "o1", SchemaName = "Order", CollectionName = "sb_Orders", SchemaType = SchemaType.Entity });

        var exception = await Assert.ThrowsAsync<SchemaImportValidationException>(() => ImportAsync(EntityDoc("Invoice", "sb_Orders")));

        exception.Errors.Should().Equal("Document[0]: CollectionName 'sb_Orders' is already used by schema 'Order'.");
        exception.Message.Should().StartWith("Import validation failed:\n");
        _repo.Verify(r => r.UpsertManyAsync(It.IsAny<List<SchemaDefinition>>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task ProcessImport_CaseVariantOfAnExistingName_CountsAsAnInsert_AndIsChecked()
    {
        // §6.1: "order" while "Order" exists inserts a new schema (the upsert matches names ordinally).
        GivenStoredSchemas(new SchemaDefinition { ItemId = "o1", SchemaName = "Order", CollectionName = "sb_Orders", SchemaType = SchemaType.Entity });

        var exception = await Assert.ThrowsAsync<SchemaImportValidationException>(() => ImportAsync(EntityDoc("order", "SB_orders")));

        exception.Errors.Should().Equal("Document[0]: CollectionName 'SB_orders' is already used by schema 'Order'.");
    }

    [Fact]
    public async Task ProcessImport_TwoNewDocumentsWithTheSameCollection_RejectsTheSecond()
    {
        // E7: indexes 1 and 2 insert with sb_Tags and SB_tags; index 0 updates an existing schema reusing sb_Tags and does not count.
        GivenStoredSchemas(new SchemaDefinition { ItemId = "x1", SchemaName = "Existing", CollectionName = "sb_Existing", SchemaType = SchemaType.Entity });

        var exception = await Assert.ThrowsAsync<SchemaImportValidationException>(() =>
            ImportAsync(EntityDoc("Existing", "sb_Tags"), EntityDoc("Tag", "sb_Tags"), EntityDoc("Label", "SB_tags")));

        exception.Errors.Should().Equal("Document[2]: CollectionName 'SB_tags' is used by more than one document in this import file.");
        _repo.Verify(r => r.UpsertManyAsync(It.IsAny<List<SchemaDefinition>>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task ProcessImport_UpdateDocumentReusingACollection_AndOwnersOutsideTheRule_Import()
    {
        // H6 / C4: an update keeps its stored collection; a soft-deleted or system owner is not a conflict
        // (a system entity's collection stays reserved by the existing rule, covered by the validator tests).
        GivenStoredSchemas(
            new SchemaDefinition { ItemId = "o1", SchemaName = "Order", CollectionName = "sb_Orders", SchemaType = SchemaType.Entity },
            new SchemaDefinition { ItemId = "d1", SchemaName = "Gone", CollectionName = "sb_Gone", SchemaType = SchemaType.Entity, IsDeleted = true },
            new SchemaDefinition { ItemId = "s1", SchemaName = "Audit", CollectionName = "sb_Audit", SchemaType = SchemaType.Entity, IsSystemEntity = true });

        var count = await ImportAsync(EntityDoc("Order", "sb_Other"), EntityDoc("Invoice", "sb_Gone"), EntityDoc("Tag", "sb_Tags"));

        count.Should().Be(3);
        _repo.Verify(r => r.UpsertManyAsync(It.Is<List<SchemaDefinition>>(l => l.Single(s => s.SchemaName == "Order").CollectionName == "sb_Orders"), "p"), Times.Once);
    }

    [Fact]
    public async Task ProcessImport_TwoStoredSchemasWithTheSameName_RejectsBeforeWriting()
    {
        // C7: today's ToDictionary threw ArgumentException here.
        GivenStoredSchemas(
            new SchemaDefinition { ItemId = "a", SchemaName = "Person", CollectionName = "sb_Persons", SchemaType = SchemaType.Entity },
            new SchemaDefinition { ItemId = "b", SchemaName = "Person", CollectionName = "sb_People", SchemaType = SchemaType.Entity, IsDeleted = true });

        var exception = await Assert.ThrowsAsync<SchemaImportValidationException>(() => ImportAsync(EntityDoc("Person", "sb_Persons")));

        exception.Errors.Should().Equal("SchemaName 'Person' matches more than one existing schema; resolve the duplicate before importing.");
        _repo.Verify(r => r.UpsertManyAsync(It.IsAny<List<SchemaDefinition>>(), It.IsAny<string>()), Times.Never);
        _repo.Verify(r => r.DeleteManyAsync(It.IsAny<FilterDefinition<DataAccessPolicy>>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task ProcessImport_EveryValidatorRead_UsesTheEventsTenant_WithOneAdditionalRead()
    {
        // C13 / C12: system names, custom types, reference targets, the conflict read and the upsert read all read tenant "p".
        var databases = GivenStoredSchemas();
        var doc = EntityDoc("Invoice", "sb_Invoices");
        doc.Fields.Add(new ExportFieldDefinition { Name = "Customer", Type = "Address" });
        doc.Fields.Add(new ExportFieldDefinition
        {
            Name = "OrderId", Type = "String",
            ValidationRules = [new ExportValidationRule { Type = ValidationType.Reference, Value = "Order.ItemId" }]
        });

        await Assert.ThrowsAsync<SchemaImportValidationException>(() => ImportAsync(doc));

        databases.Should().HaveCount(4, "system names, custom types, reference targets and the one new conflict read")
            .And.OnlyContain(d => d == "p");
    }


    // ---- #97: file format v2, RequiredOn and the import index rules (§6.3, §6.4) ----

    private static readonly SchemaImportEvent Event = new() { FileId = "f1", ProjectKey = "p" };

    private static byte[] V2(SchemaExportOption option, params SchemaExportDocument[] docs) =>
        SchemaExchangeCodec.Write(docs.ToList(), option, DateTime.UtcNow);

    private static ExportFieldDefinition Field(string name, bool unique = false, string type = "String", RequiredOn requiredOn = RequiredOn.None, bool isArray = false) =>
        new() { Name = name, Type = type, IsUniqueData = unique, RequiredOn = requiredOn, IsArray = isArray };

    private static SchemaExportDocument Doc(string name, SchemaType type, params ExportFieldDefinition[] fields) =>
        new() { SchemaName = name, CollectionName = name + "s", SchemaType = type, Fields = fields.ToList() };

    private static SchemaDefinition Stored(string id, string name, params FieldDefinition[] fields) =>
        new() { ItemId = id, SchemaName = name, CollectionName = name + "s", SchemaType = SchemaType.Entity, Fields = fields.ToList() };

    private static SchemaIndexResponse Index(string id, bool unique, params string[] fields) =>
        new() { ItemId = id, Name = id, IsUnique = unique, Fields = fields.Select(f => new IndexFieldResponse { FieldName = f }).ToList() };

    private void GivenIndexes(string schemaId, params SchemaIndexResponse[] indexes) =>
        _indexes.Setup(i => i.GetIndexesAsync(schemaId, "p"))
            .ReturnsAsync(new ServiceResponse<SchemaIndexListResponse>().SetSuccess(new SchemaIndexListResponse { Indexes = indexes.ToList() }));

    private List<SchemaDefinition> CaptureUpserts()
    {
        var upserted = new List<SchemaDefinition>();
        _repo.Setup(r => r.UpsertManyAsync(It.IsAny<List<SchemaDefinition>>(), "p"))
            .Callback((List<SchemaDefinition> l, string _) => { _calls.Add("upsert"); upserted.AddRange(l); })
            .ReturnsAsync(new ActionResponse { Acknowledged = true });
        return upserted;
    }

    private void VerifyNoIndexCall()
    {
        _scopes.Verify(f => f.CreateScope(), Times.Never);
        _indexes.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ProcessImport_V2WithAccessPolicies_ReplacesThePolicies_EvenWhenTheFileHasNone()
    {
        // H8
        _repo.Setup(r => r.DeleteManyAsync(It.IsAny<FilterDefinition<DataAccessPolicy>>(), "p")).ReturnsAsync(new ActionResponse());

        var count = await _service.ProcessImportAsync(Event, V2(SchemaExportOption.AccessPolicies, Doc("Person", SchemaType.Dto, Field("Email"))));

        count.Should().Be(1);
        _repo.Verify(r => r.DeleteManyAsync(It.IsAny<FilterDefinition<DataAccessPolicy>>(), "p"), Times.Once);
        _repo.Verify(r => r.InsertManyAsync(It.IsAny<List<DataAccessPolicy>>(), It.IsAny<string>()), Times.Never);
        _repo.Verify(r => r.GetItemsAsync<DataValidation, DataValidation>(It.IsAny<FilterDefinition<DataValidation>>(), null, It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task ProcessImport_V2_TouchesOnlyThePartsItsOptionsName()
    {
        // D4: a version 2 file without AccessPolicies / ValidationRules leaves both alone, whatever it carries.
        var doc = Doc("Person", SchemaType.Dto, Field("Email"));
        doc.RowLevelPolicies = [new ExportAccessPolicy { PolicyName = "R1", Operation = PolicyOperation.READ }];
        doc.Fields[0].AccessPolicies = [new ExportAccessPolicy { PolicyName = "C1", PolicyType = PolicyType.CLS, Operation = PolicyOperation.READ }];
        doc.Fields[0].ValidationRules = [new ExportValidationRule { Type = ValidationType.NotEmpty, IsActive = true }];

        await _service.ProcessImportAsync(Event, V2(SchemaExportOption.Schema, doc));
        _repo.Verify(r => r.DeleteManyAsync(It.IsAny<FilterDefinition<DataAccessPolicy>>(), It.IsAny<string>()), Times.Never);
        _repo.Verify(r => r.InsertManyAsync(It.IsAny<List<DataAccessPolicy>>(), It.IsAny<string>()), Times.Never);
        _repo.Verify(r => r.InsertManyAsync(It.IsAny<List<DataValidation>>(), It.IsAny<string>()), Times.Never);

        await _service.ProcessImportAsync(Event, V2(SchemaExportOption.ValidationRules, doc));
        _repo.Verify(r => r.DeleteManyAsync(It.IsAny<FilterDefinition<DataAccessPolicy>>(), It.IsAny<string>()), Times.Never);
        _repo.Verify(r => r.InsertManyAsync(It.Is<List<DataValidation>>(l => l.Count == 1 && l[0].FieldName == "Email"), "p"), Times.Once);
    }

    [Fact]
    public async Task ProcessImport_Legacy_KeepsTheStoredRequiredOn_AndNoneForNewFields()
    {
        // H9, example 5 (legacy half)
        GivenStoredSchemas(Stored("s1", "Person", new FieldDefinition { Name = "Email", Type = "String", RequiredOn = RequiredOn.Both }));
        var upserted = CaptureUpserts();
        var legacy = Json(new List<SchemaExportDocument>
        {
            Doc("Person", SchemaType.Dto, Field("Email"), Field("Nick", requiredOn: RequiredOn.Insert)),
            Doc("Tag", SchemaType.Dto, Field("Label", requiredOn: RequiredOn.Update)),
        });

        await _service.ProcessImportAsync(Event, legacy);

        upserted.Single(s => s.SchemaName == "Person").Fields.Select(f => (f.Name, f.RequiredOn)).Should().Equal(("Email", RequiredOn.Both), ("Nick", RequiredOn.None));
        upserted.Single(s => s.SchemaName == "Tag").Fields.Should().OnlyContain(f => f.RequiredOn == RequiredOn.None);
    }

    [Fact]
    public async Task ProcessImport_V2_WritesRequiredOnFromTheFile()
    {
        // H7, example 5 (version 2 half)
        GivenStoredSchemas(Stored("s1", "Person", new FieldDefinition { Name = "Email", Type = "String", RequiredOn = RequiredOn.Both }));
        var upserted = CaptureUpserts();

        await _service.ProcessImportAsync(Event, V2(SchemaExportOption.Schema,
            Doc("Person", SchemaType.Dto, Field("Email", requiredOn: RequiredOn.None), Field("Nick", requiredOn: RequiredOn.Insert))));

        upserted.Single().Fields.Select(f => (f.Name, f.RequiredOn)).Should().Equal(("Email", RequiredOn.None), ("Nick", RequiredOn.Insert));
    }

    [Fact]
    public async Task ProcessImport_V2EditedAfterExport_WritesNothing()
    {
        // C4, example 3
        var text = System.Text.Encoding.UTF8.GetString(V2(SchemaExportOption.All, Doc("Order", SchemaType.Entity, Field("email", unique: true))));
        var edited = System.Text.Encoding.UTF8.GetBytes(text.Replace("\"Orders\"", "\"Orderz\"", StringComparison.Ordinal));

        var exception = await Assert.ThrowsAsync<SchemaImportValidationException>(() => _service.ProcessImportAsync(Event, edited));

        exception.Errors.Should().Equal("The file was changed after it was exported. Export it again.");
        _repo.VerifyNoOtherCalls();
        VerifyNoIndexCall();
    }

    [Theory]
    [InlineData("""{"Format":"other","SchemaVersion":2,"Options":["Schema"],"Schemas":[]}""", "The file is not a Blocks schema export file.")]
    [InlineData("""{"Format":"blocks.data.schema-export","SchemaVersion":7,"Options":["Schema"],"Schemas":[]}""", "This file uses export version 7, which this Blocks version cannot read.")]
    [InlineData("""{"Format":"blocks.data.schema-export","SchemaVersion":2,"Options":["Indexes"],"Schemas":[]}""", "The file's Options are not valid.")]
    public async Task ProcessImport_InvalidVersion2Object_WritesNothing(string json, string message)
    {
        // C5
        var exception = await Assert.ThrowsAsync<SchemaImportValidationException>(() =>
            _service.ProcessImportAsync(Event, System.Text.Encoding.UTF8.GetBytes(json)));

        exception.Errors.Should().Equal(message);
        _repo.VerifyNoOtherCalls();
        VerifyNoIndexCall();
    }

    [Fact]
    public async Task ProcessImport_V2WithIndexes_MakesNoIndexChange()
    {
        // C6, example 6
        GivenStoredSchemas(Stored("c1", "Customer", new FieldDefinition { Name = "email", Type = "String", IsUniqueData = true }));

        var count = await _service.ProcessImportAsync(Event, V2(SchemaExportOption.Indexes,
            Doc("Customer", SchemaType.Entity, Field("email"), Field("code", unique: true)),
            Doc("Order", SchemaType.Entity, Field("number", unique: true))));

        count.Should().Be(2);
        VerifyNoIndexCall();
    }

    [Fact]
    public async Task ProcessImport_LegacyNewSchemaWithAUniqueField_CreatesItsIndexAfterTheUpsert_WithoutNotification()
    {
        // H11, H12, C10, example 4
        var upserted = CaptureUpserts();

        await _service.ProcessImportAsync(Event, Json(new List<SchemaExportDocument> { Doc("Customer", SchemaType.Entity, Field("email", unique: true), Field("name")) }));

        var id = upserted.Single().ItemId;
        id.Should().NotBeNullOrEmpty();
        _indexes.Verify(i => i.CreateIndexAsync(It.Is<CreateSchemaIndexRequest>(r =>
            r.SchemaDefinitionItemId == id && r.IsUnique && r.Name == null &&
            r.Fields.Count == 1 && r.Fields[0].FieldName == "email" && r.Fields[0].Direction == DataGateway.DomainService.Models.SortDirection.ASC), "p", false), Times.Once);
        _indexes.VerifyNoOtherCalls();
        _calls.Should().Equal("upsert", "create email");
    }

    [Fact]
    public async Task ProcessImport_FieldTurnedOff_DropsOnlyItsAutoManagedIndex_BeforeTheUpsert()
    {
        // H14, C14, example 7: one indexes read for the changed schema, one drop, nothing else.
        GivenStoredSchemas(Stored("c1", "Customer",
            new FieldDefinition { Name = "email", Type = "String", IsUniqueData = true },
            new FieldDefinition { Name = "name", Type = "String" },
            new FieldDefinition { Name = "code", Type = "String", IsUniqueData = true }));
        GivenIndexes("c1",
            Index("email_1_name_1", false, "email", "name"),
            Index("email_1_code_1", true, "email", "code"),
            Index("email_-1_nonunique", false, "email"),
            Index("email_1", true, "email"),
            Index("code_1", true, "code"));

        var count = await _service.ProcessImportAsync(Event, V2(SchemaExportOption.Schema,
            Doc("Customer", SchemaType.Entity, Field("email"), Field("name"), Field("code", unique: true))));

        count.Should().Be(1);
        _indexes.Verify(i => i.GetIndexesAsync("c1", "p"), Times.Once);
        _indexes.Verify(i => i.DeleteIndexAsync("email_1", "p", false), Times.Once);
        _indexes.VerifyNoOtherCalls();
        _calls.Should().Equal("drop email_1", "upsert");
    }

    [Fact]
    public async Task ProcessImport_FieldTurnedOn_WithItsIndexAlreadyThere_CreatesNothing()
    {
        GivenStoredSchemas(Stored("c1", "Customer", new FieldDefinition { Name = "email", Type = "String" }));
        GivenIndexes("c1", Index("email_1", true, "email"));

        await _service.ProcessImportAsync(Event, Json(new List<SchemaExportDocument> { Doc("Customer", SchemaType.Entity, Field("email", unique: true)) }));

        _indexes.Verify(i => i.GetIndexesAsync("c1", "p"), Times.Once);
        _indexes.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ProcessImport_FieldTurnedOn_OnAnExistingSchema_CreatesItsIndex()
    {
        GivenStoredSchemas(Stored("c1", "Customer", new FieldDefinition { Name = "email", Type = "String" }, new FieldDefinition { Name = "code", Type = "String" }));
        GivenIndexes("c1", Index("email_1_code_1", true, "email", "code"));

        await _service.ProcessImportAsync(Event, V2(SchemaExportOption.AccessPolicies | SchemaExportOption.ValidationRules,
            Doc("Customer", SchemaType.Entity, Field("email", unique: true), Field("code"))));

        _indexes.Verify(i => i.CreateIndexAsync(It.Is<CreateSchemaIndexRequest>(r => r.SchemaDefinitionItemId == "c1" && r.Fields[0].FieldName == "email"), "p", false), Times.Once);
        _calls.Should().Equal("upsert", "create email");
    }

    [Fact]
    public async Task ProcessImport_UnchangedFlags_MakeNoIndexCall()
    {
        // Performance budget 3: nothing for unchanged fields, not even the indexes read.
        GivenStoredSchemas(Stored("c1", "Customer",
            new FieldDefinition { Name = "email", Type = "String", IsUniqueData = true }, new FieldDefinition { Name = "name", Type = "String" }));

        await _service.ProcessImportAsync(Event, Json(new List<SchemaExportDocument> { Doc("Customer", SchemaType.Entity, Field("email", unique: true), Field("name")) }));

        VerifyNoIndexCall();
    }

    [Fact]
    public async Task ProcessImport_IndexFailures_AreLogged_AndTheImportSucceeds()
    {
        // C7
        GivenStoredSchemas(
            Stored("c1", "Customer", new FieldDefinition { Name = "email", Type = "String", IsUniqueData = true }, new FieldDefinition { Name = "code", Type = "String" }),
            Stored("o1", "Order", new FieldDefinition { Name = "number", Type = "String" }));
        GivenIndexes("c1", Index("email_1", true, "email"));
        _indexes.Setup(i => i.GetIndexesAsync("o1", "p"))
            .ReturnsAsync(new ServiceResponse<SchemaIndexListResponse>().SetErrorMessage("SCHEMA_NOT_FOUND").SetHttpStatusCode(404));
        _indexes.Setup(i => i.DeleteIndexAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>())).ThrowsAsync(new MongoException("drop failed"));
        _indexes.Setup(i => i.CreateIndexAsync(It.IsAny<CreateSchemaIndexRequest>(), It.IsAny<string>(), It.IsAny<bool>()))
            .ReturnsAsync(new ServiceResponse<ActionResponse>().SetErrorMessage("UNIQUE_INDEX_CONFLICT").SetHttpStatusCode(409));

        var count = await _service.ProcessImportAsync(Event, Json(new List<SchemaExportDocument>
        {
            Doc("Customer", SchemaType.Entity, Field("email"), Field("code", unique: true)),
            Doc("Order", SchemaType.Entity, Field("number", unique: true)),
        }));

        count.Should().Be(2);
        _indexes.Verify(i => i.DeleteIndexAsync("email_1", "p", false), Times.Once);
        _indexes.Verify(i => i.CreateIndexAsync(It.Is<CreateSchemaIndexRequest>(r => r.Fields[0].FieldName == "code"), "p", false), Times.Once);
        _indexes.Verify(i => i.CreateIndexAsync(It.Is<CreateSchemaIndexRequest>(r => r.Fields[0].FieldName == "number"), It.IsAny<string>(), It.IsAny<bool>()), Times.Never,
            "an unreadable index list leaves that schema's indexes alone");
    }

    [Fact]
    public async Task ProcessImport_UnreadableIndexes_LeaveThatSchemasIndexesAlone_AndTheImportSucceeds()
    {
        GivenStoredSchemas(Stored("c1", "Customer", new FieldDefinition { Name = "email", Type = "String", IsUniqueData = true }));
        _indexes.Setup(i => i.GetIndexesAsync("c1", "p")).ThrowsAsync(new MongoException("read failed"));

        var count = await _service.ProcessImportAsync(Event, Json(new List<SchemaExportDocument> { Doc("Customer", SchemaType.Entity, Field("email")) }));

        count.Should().Be(1);
        _indexes.Verify(i => i.DeleteIndexAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task ProcessImport_DtoSchemas_GetNoIndexCall()
    {
        // C13
        GivenStoredSchemas(Stored("d1", "Address", new FieldDefinition { Name = "zip", Type = "String", IsUniqueData = true }));

        await _service.ProcessImportAsync(Event, Json(new List<SchemaExportDocument>
        {
            Doc("Address", SchemaType.Dto, Field("zip"), Field("point", type: GeoJsonValidator.TypeName)),
            Doc("Phone", SchemaType.Dto, Field("number", unique: true)),
        }));

        VerifyNoIndexCall();
        _repo.Verify(r => r.CreateGeoIndexAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task ProcessImport_TopLevelGeoJsonFields_GetTheir2dsphereIndex_AndNoneIsDropped()
    {
        // H10, C11: a stored GeoJson field whose type changed keeps its index; arrays and nested paths get none.
        GivenStoredSchemas(Stored("p1", "Place",
            new FieldDefinition { Name = "Location", Type = GeoJsonValidator.TypeName },
            new FieldDefinition { Name = "Old", Type = GeoJsonValidator.TypeName }));
        _repo.Setup(r => r.CreateGeoIndexAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), "p"))
            .Callback((string _, string field, string _, string _) => _calls.Add("geo " + field))
            .ReturnsAsync(new ActionResponse { Acknowledged = true });
        var place = Doc("Place", SchemaType.Entity,
            Field("Location", type: GeoJsonValidator.TypeName), Field("Areas", type: GeoJsonValidator.TypeName, isArray: true), Field("Old"));
        var shop = Doc("Shop", SchemaType.Entity, Field("Point", type: GeoJsonValidator.TypeName));
        shop.Fields.Add(new ExportFieldDefinition { Name = "Place.Location", Type = GeoJsonValidator.TypeName, IsReferenceField = true, ReferenceFieldType = "Place" });

        await _service.ProcessImportAsync(Event, Json(new List<SchemaExportDocument> { place, shop }));

        _repo.Verify(r => r.CreateGeoIndexAsync("Places", "Location", "Location_2dsphere", "p"), Times.Once);
        _repo.Verify(r => r.CreateGeoIndexAsync("Shops", "Point", "Point_2dsphere", "p"), Times.Once);
        _repo.Verify(r => r.CreateGeoIndexAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Exactly(2));
        _repo.Verify(r => r.DropIndexAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        _calls.Should().Equal("upsert", "geo Location", "geo Point");
        VerifyNoIndexCall();
    }

    [Fact]
    public async Task ProcessImport_GeoIndexFailure_IsLogged_AndTheImportSucceeds()
    {
        _repo.Setup(r => r.CreateGeoIndexAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>())).ThrowsAsync(new MongoException("geo failed"));

        var count = await _service.ProcessImportAsync(Event, V2(SchemaExportOption.Schema, Doc("Place", SchemaType.Entity, Field("Location", type: GeoJsonValidator.TypeName))));

        count.Should().Be(1);
    }

    [Fact]
    public async Task ProcessImport_Redelivered_AfterAStopBetweenTheDropAndTheUpsert_OnlyWritesTheSchema()
    {
        // C15: the first delivery drops the index, then the upsert fails; the second finds the index gone.
        GivenStoredSchemas(Stored("c1", "Customer", new FieldDefinition { Name = "email", Type = "String", IsUniqueData = true }));
        GivenIndexes("c1", Index("email_1", true, "email"));
        _repo.SetupSequence(r => r.UpsertManyAsync(It.IsAny<List<SchemaDefinition>>(), "p"))
            .ThrowsAsync(new MongoException("stopped"))
            .ReturnsAsync(new ActionResponse { Acknowledged = true });
        var file = V2(SchemaExportOption.Schema, Doc("Customer", SchemaType.Entity, Field("email")));

        await Assert.ThrowsAsync<MongoException>(() => _service.ProcessImportAsync(Event, file));
        GivenIndexes("c1");
        var count = await _service.ProcessImportAsync(Event, file);

        count.Should().Be(1);
        _indexes.Verify(i => i.GetIndexesAsync("c1", "p"), Times.Exactly(2), "the stored flag is still on at the redelivery");
        _indexes.Verify(i => i.DeleteIndexAsync("email_1", "p", false), Times.Once);
        _indexes.Verify(i => i.CreateIndexAsync(It.IsAny<CreateSchemaIndexRequest>(), It.IsAny<string>(), It.IsAny<bool>()), Times.Never);
        _repo.Verify(r => r.UpsertManyAsync(It.Is<List<SchemaDefinition>>(l => !l[0].Fields.Single(f => f.Name == "email").IsUniqueData), "p"), Times.Exactly(2));
    }

    private static PolicyRuleGroup LookupToNowhere() => new()
    {
        Rules =
        [
            new PolicyRule
            {
                LeftSource = ConditionSource.SCHEMA_FIELD, LeftOperand = "UserId", Operator = PolicyOperator.EXISTS_IN,
                Reference = new PolicyReference { SchemaName = "Nowhere", FieldName = "ItemId" },
            },
        ],
    };

    [Fact]
    public async Task ProcessImport_FailingCrossSchemaRule_RefusesTheWholeFile_InBothFormats()
    {
        // C16: the PR #89 check runs after the validator and before any write, for legacy and version 2 files.
        GivenStoredSchemas();
        var doc = Doc("Employee", SchemaType.Entity, Field("UserId"));
        doc.RowLevelPolicies = [new ExportAccessPolicy { PolicyName = "Same department", PolicyType = PolicyType.RLS, Operation = PolicyOperation.READ, RuleGroup = LookupToNowhere(), IsAllowPolicy = true }];

        var legacy = await Assert.ThrowsAsync<SchemaImportValidationException>(() => _service.ProcessImportAsync(Event, Json(new List<SchemaExportDocument> { doc })));
        var v2 = await Assert.ThrowsAsync<SchemaImportValidationException>(() => _service.ProcessImportAsync(Event, V2(SchemaExportOption.AccessPolicies, doc)));

        legacy.Errors.Should().NotBeEmpty().And.OnlyContain(e => e.StartsWith("Document[0].RowLevelPolicy[Same department]: ", StringComparison.Ordinal));
        v2.Errors.Should().Equal(legacy.Errors);
        _repo.Verify(r => r.UpsertManyAsync(It.IsAny<List<SchemaDefinition>>(), It.IsAny<string>()), Times.Never);
        _repo.Verify(r => r.DeleteManyAsync(It.IsAny<FilterDefinition<DataAccessPolicy>>(), It.IsAny<string>()), Times.Never);
        _repo.Verify(r => r.InsertManyAsync(It.IsAny<List<DataAccessPolicy>>(), It.IsAny<string>()), Times.Never);
        VerifyNoIndexCall();
    }
}
