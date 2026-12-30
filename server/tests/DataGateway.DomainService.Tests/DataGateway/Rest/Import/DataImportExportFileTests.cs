using System.Text;
using System.Text.Json;
using Blocks.Genesis.DataAccess.Rules;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Tests.Infrastructure;
using DataGateway.Rest.Import;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using static DataGateway.DomainService.Tests.TestSupport;

namespace DataGateway.DomainService.Tests.Rest.Import;

/// <summary>
/// The import of a file the schema data export wrote, on a one-node replica set. The records are written by the
/// export's own <see cref="SchemaDataRecordWriter"/>, so a change of the export that the import cannot read fails here.
/// </summary>
[Collection("MongoReplicaSet")]
public sealed class DataImportExportFileTests(MongoReplicaSetFixture fixture) : IDisposable
{
    private readonly MongoReplicaSetFixture _fixture = fixture;
    private DataImportJobBed? _bed;

    private DataImportJobBed Bed => _bed ??= new DataImportJobBed(_fixture.CreateDatabase());

    public void Dispose() => ClearContext();

    private static string Export(string records, string schemaName = "Product", string version = "1", string pii = "") =>
        $$"""{"format":"blocks.data.schema-data-export","formatVersion":{{version}},"schemaName":"{{schemaName}}","exportedAt":"2026-12-10T08:15:00.000Z","count":0,"piiFieldsOmitted":[{{pii}}],"records":{{records}}}""";

    /// <summary>What the export writes for everything the collection holds.</summary>
    private string ExportStored()
    {
        var entity = new SchemaDefinition
        {
            SchemaName = "Product",
            CollectionName = DataImportJobBed.Collection,
            SchemaType = SchemaType.Entity,
            Fields =
            [
                new FieldDefinition { Name = "Name", Type = "String" },
                new FieldDefinition { Name = "Price", Type = "Int" },
                new FieldDefinition { Name = "ParentId", Type = "String" },
            ],
        };
        var records = new SchemaDataRecordWriter(entity, []);
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartArray();
            foreach (var record in Bed.Stored())
                records.Write(json, record);
            json.WriteEndArray();
        }
        return Export(Encoding.UTF8.GetString(stream.ToArray()));
    }

    private async Task StoreTwoAsync()
    {
        Bed.Serve("""[{"ItemId":"p-1","Name":"A","Price":1},{"ItemId":"p-2","Name":"B","Price":2,"ParentId":"p-1"}]""");
        (await Bed.RunAsync()).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task An_exported_file_imported_again_skips_every_record_and_changes_none()
    {
        await StoreTwoAsync();
        var before = Bed.Stored().Select(d => d.ToJson()).ToList();
        Bed.Serve(ExportStored());

        var outcome = await Bed.RunAsync();

        outcome.Should().BeEquivalentTo(DataImportOutcome.Success(0, skippedCount: 2));
        Bed.Stored().Select(d => d.ToJson()).Should().BeEquivalentTo(before);
    }

    [Fact]
    public async Task An_exported_file_restores_the_records_that_are_gone_with_their_ItemIds()
    {
        await StoreTwoAsync();
        var file = ExportStored();
        var original = Bed.Stored().Single(d => d["_id"] == "p-2");
        await Bed.Coll().DeleteOneAsync(new BsonDocument("_id", "p-2"));
        Bed.Serve(file);

        var outcome = await Bed.RunAsync();

        outcome.Should().BeEquivalentTo(DataImportOutcome.Success(1, skippedCount: 1));
        var restored = Bed.Stored().Single(d => d["_id"] == "p-2");
        restored["Name"].AsString.Should().Be("B");
        restored["Price"].ToInt32().Should().Be(2);
        restored["ParentId"].AsString.Should().Be("p-1");
        restored["CreatedDate"].Should().Be(original["CreatedDate"]);
        restored["LastUpdatedDate"].Should().Be(original["LastUpdatedDate"]);
    }

    private const string SystemFields = """
        "CreatedBy":"alice","CreatedDate":"2020-01-01T00:00:00.000Z","LastUpdatedBy":"bob","LastUpdatedDate":"2021-02-03T04:05:06.007Z","Read":{"Roles":["r1"],"UserIds":["alice"],"Permissions":[]}
        """;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task System_fields_given_in_the_file_are_stored_as_sent(bool export)
    {
        var records = $$"""[{"ItemId":"p-1","Name":"A",{{SystemFields}}}]""";
        Bed.Serve(export ? Export(records) : records);

        (await Bed.RunAsync()).Should().BeEquivalentTo(DataImportOutcome.Success(1));

        var stored = Bed.Stored().Single();
        stored["Name"].AsString.Should().Be("A");
        stored["CreatedBy"].AsString.Should().Be("alice");
        stored["LastUpdatedBy"].AsString.Should().Be("bob");
        stored["CreatedDate"].ToUniversalTime().Should().Be(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        stored["LastUpdatedDate"].ToUniversalTime().Should().Be(new DateTime(2021, 2, 3, 4, 5, 6, 7, DateTimeKind.Utc));
        stored["Read"]["Roles"].AsBsonArray.Select(r => r.AsString).Should().Equal("r1");
        stored["Read"]["UserIds"].AsBsonArray.Select(u => u.AsString).Should().Equal("alice");
    }

    [Fact]
    public async Task System_fields_left_out_or_null_are_stamped_per_record()
    {
        Bed.Serve("""[{"Name":"A","CreatedBy":"alice"},{"Name":"B","CreatedBy":null}]""");

        (await Bed.RunAsync()).IsSuccess.Should().BeTrue();

        var stored = Bed.Stored().ToDictionary(d => d["Name"].AsString);
        stored["A"]["CreatedBy"].AsString.Should().Be("alice");
        stored["A"]["LastUpdatedBy"].AsString.Should().Be("u1");
        stored["B"]["CreatedBy"].AsString.Should().Be("u1");
        stored["A"]["CreatedDate"].ToUniversalTime().Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(5));
    }

    [Theory]
    [InlineData("\"CreatedDate\":\"yesterday\"", "CreatedDate", "InvalidValue")]
    [InlineData("\"CreatedDate\":5", "CreatedDate", "InvalidValue")]
    [InlineData("\"CreatedBy\":5", "CreatedBy", "InvalidValue")]
    [InlineData("\"Read\":[]", "Read", "InvalidValue")]
    [InlineData("\"Read\":{\"Users\":[]}", "Read.Users", "UnknownField")]
    [InlineData("\"Read\":{\"UserIds\":[1]}", "Read.UserIds[0]", "InvalidValue")]
    [InlineData("\"CreatedBy\":\"a\",\"CreatedBy\":\"b\"", "CreatedBy", "InvalidKey")]
    [InlineData("\"IsDeleted\":true", "IsDeleted", "UnknownField")]
    public async Task A_bad_system_field_is_an_error_of_its_record_and_nothing_is_written(string property, string field, string type)
    {
        Bed.Serve($$"""[{"Name":"A"},{"Name":"B",{{property}}}]""");

        var outcome = await Bed.RunAsync();

        var error = outcome.Errors.Should().ContainSingle().Subject;
        (error.Record, error.Field, error.ValidationType).Should().Be((2, field, type));
        Bed.Count().Should().Be(0);
    }

    [Fact]
    public async Task Soft_deleted_records_and_ObjectIds_count_as_stored()
    {
        var objectId = ObjectId.GenerateNewId();
        await Bed.Coll().InsertManyAsync(
        [
            new BsonDocument { { "_id", "p-1" }, { "Name", "A" }, { "IsDeleted", true } },
            new BsonDocument { { "_id", objectId }, { "Name", "B" } },
        ]);
        Bed.Serve(Export($$"""[{"ItemId":"p-1","Name":"A"},{"ItemId":"{{objectId}}","Name":"B"}]"""));

        (await Bed.RunAsync()).Should().BeEquivalentTo(DataImportOutcome.Success(0, skippedCount: 2));
        Bed.Count().Should().Be(2);
    }

    [Fact]
    public async Task An_error_keeps_the_records_number_in_the_file_and_nothing_is_written()
    {
        await Bed.Coll().InsertOneAsync(new BsonDocument { { "_id", "p-1" }, { "Name", "A" } });
        Bed.Serve(Export("""[{"ItemId":"p-1","Name":"A"},{"ItemId":"p-2","Name":"B"},{"ItemId":"p-3","Name":"C","Price":"x"}]"""));

        var outcome = await Bed.RunAsync();

        outcome.ErrorCode.Should().Be("VALIDATION_FAILED");
        outcome.SkippedCount.Should().Be(0);
        var error = outcome.Errors.Should().ContainSingle().Subject;
        (error.Record, error.Field).Should().Be((3, "Price"));
        Bed.Count().Should().Be(1);
    }

    [Fact]
    public async Task A_required_field_the_export_left_out_as_personal_data_does_not_block_the_import()
    {
        Bed.Serve(Export("""[{"ItemId":"p-1","Price":1}]""", pii: "\"Name\""));

        (await Bed.RunAsync()).Should().BeEquivalentTo(DataImportOutcome.Success(1));

        Bed.Stored().Single().Contains("Name").Should().BeFalse();
    }

    [Theory]
    [InlineData("""{"Price":1}""")]
    [InlineData("""{"Name":null,"Price":1}""")]
    [InlineData("""{"Name":"","Price":1}""")]
    [InlineData("{}")]
    public async Task A_missing_required_value_does_not_block_the_import(string record)
    {
        Bed.Serve($"[{record}]");

        (await Bed.RunAsync()).Should().BeEquivalentTo(DataImportOutcome.Success(1));

        Bed.Count().Should().Be(1);
    }

    [Theory]
    [InlineData("""{"Name":"A"}""", true)]
    [InlineData("""{"Name":"A","Code":null}""", true)]
    [InlineData("""{"Name":"A","Code":""}""", true)]
    [InlineData("""{"Name":"A","Code":"ab"}""", false)]
    [InlineData("""{"Name":"A","Code":"abc"}""", true)]
    public async Task Rules_check_only_the_values_that_are_given(string record, bool valid)
    {
        var code = Field("Code");
        code.ValidationRule = new DataValidation
        {
            FieldName = "Code",
            Validations =
            [
                new ValidationRule { Type = ValidationType.NotEmpty, IsActive = true },
                new ValidationRule { Type = ValidationType.MinLength, Value = 3, IsActive = true },
            ],
        };
        var bed = new DataImportJobBed(_fixture.CreateDatabase(), extraFields: [code]);
        bed.Serve($"[{record}]");

        var outcome = await bed.RunAsync();

        outcome.IsSuccess.Should().Be(valid);
        outcome.Errors.Count(e => e.Field == "Code").Should().Be(valid ? 0 : 1);
        outcome.Errors.Should().HaveCount(valid ? 0 : 1);
        bed.Count().Should().Be(valid ? 1 : 0);
    }

    [Theory]
    [InlineData("Order", "1", """[{"Name":"A"}]""", "EXPORT_SCHEMA_MISMATCH")]
    [InlineData("Product", "2", """[{"Name":"A"}]""", "EXPORT_VERSION_NOT_SUPPORTED")]
    [InlineData("Product", "\"1\"", """[{"Name":"A"}]""", "EXPORT_VERSION_NOT_SUPPORTED")]
    [InlineData("Product", "1", "[]", "INVALID_FILE")]
    [InlineData("Product", "1", """{"Name":"A"}""", "INVALID_FILE")]
    public async Task An_export_that_cannot_be_imported_ends_with_its_code(string schemaName, string version, string records, string code)
    {
        Bed.Serve(Export(records, schemaName, version));

        (await Bed.RunAsync()).Should().BeEquivalentTo(DataImportOutcome.Failed(code));
        Bed.Count().Should().Be(0);
    }

    [Fact]
    public async Task An_export_of_more_than_1000_records_is_INVALID_FILE()
    {
        Bed.Serve(Export("[" + string.Join(",", Enumerable.Range(0, 1001).Select(i => $$"""{"Name":"n{{i}}"}""")) + "]"));

        (await Bed.RunAsync()).ErrorCode.Should().Be("INVALID_FILE");
    }
}
