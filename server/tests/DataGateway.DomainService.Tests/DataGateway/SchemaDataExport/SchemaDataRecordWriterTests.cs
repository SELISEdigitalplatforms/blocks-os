using System.Text;
using System.Text.Json;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Helpers;
using FluentAssertions;
using MongoDB.Bson;

namespace DataGateway.DomainService.Tests.SchemaDataExport;

/// <summary>#345 §6.5, H4–H6, C6: one record as the file holds it.</summary>
public class SchemaDataRecordWriterTests
{
    private static SchemaDefinition Entity(params string[] fields) =>
        new() { SchemaName = "Order", SchemaType = SchemaType.Entity, Fields = [.. fields.Select(f => new FieldDefinition { Name = f, Type = "String" })] };

    private static string Write(SchemaDataRecordWriter writer, BsonDocument record)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
            writer.Write(json, record);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void Writes_Published_And_System_Fields_Only_With_ItemId_From_Id_H5()
    {
        var writer = new SchemaDataRecordWriter(Entity("total", "customer", "customer.email"), []);
        var record = new BsonDocument
        {
            { "_id", "a1" }, { "total", 12.5 }, { "CreatedDate", new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc) },
            { "CreatedBy", "u1" }, { "Tags", new BsonArray { "x" } }, { "Read", new BsonArray { "u1" } },
            { "IsDeleted", false }, { "DeletedDate", BsonNull.Value }, { "draftOnly", "d" }, { "ItemId", "stored" },
        };

        var json = Write(writer, record);

        json.Should().Be("{\"ItemId\":\"a1\",\"total\":12.5,\"CreatedDate\":\"2026-12-01T10:00:00.000Z\",\"CreatedBy\":\"u1\",\"Tags\":[\"x\"],\"Read\":[\"u1\"]}");
    }

    [Fact]
    public void Projection_Includes_The_Allowed_Fields_And_Leaves_TopLevel_Pii_In_The_Database_H4()
    {
        var writer = new SchemaDataRecordWriter(Entity("total", "phone", "customer", "customer.email"), ["customer.email", "phone"]);

        writer.Projection.Names.Should().BeEquivalentTo(
            ["total", "customer", "CreatedDate", "LastUpdatedDate", "CreatedBy", "LastUpdatedBy", "Language", "OrganizationId", "Tags", "Create", "Read", "Update", "Delete"]);
        writer.Projection.Values.Should().AllSatisfy(v => v.Should().Be(new BsonInt32(1)));
        writer.Properties.Should().Contain("ItemId").And.NotContain("phone");
    }

    [Fact]
    public void A_Pii_ItemId_Is_Excluded_From_The_Read_And_The_Record()
    {
        var writer = new SchemaDataRecordWriter(Entity("total"), ["ItemId"]);

        writer.Projection["_id"].Should().Be(new BsonInt32(0));
        Write(writer, new BsonDocument { { "_id", "a1" }, { "total", 1 } }).Should().Be("{\"total\":1}");
    }

    [Fact]
    public void Nested_And_Array_Pii_Are_Absent_Not_Null_Or_Masked_H4_C6()
    {
        var writer = new SchemaDataRecordWriter(Entity("customer", "phone"), ["customer.addresses.zip", "customer.email", "phone"]);
        var record = new BsonDocument
        {
            { "_id", "a1" },
            { "phone", "555-0100" },
            {
                "customer", new BsonDocument
                {
                    { "name", "N" }, { "email", "secret@example.com" },
                    { "addresses", new BsonArray { new BsonDocument { { "street", "S" }, { "zip", "Z1" } }, new BsonDocument("zip", "Z2"), "plain" } },
                }
            },
        };

        var json = Write(writer, record);

        json.Should().Be("{\"ItemId\":\"a1\",\"customer\":{\"name\":\"N\",\"addresses\":[{\"street\":\"S\"},{},\"plain\"]}}");
        json.Should().NotContain("secret").And.NotContain("Z1").And.NotContain("555");
    }

    [Fact]
    public void Values_Follow_The_Type_Rules_H6()
    {
        var oid = ObjectId.GenerateNewId();
        var writer = new SchemaDataRecordWriter(Entity("v"), []);
        string One(BsonValue value) => Parse(Write(writer, new BsonDocument("v", value))).GetProperty("v").GetRawText();

        One(oid).Should().Be($"\"{oid}\"");
        One(new BsonDateTime(new DateTime(2026, 12, 10, 8, 15, 0, 123, DateTimeKind.Utc))).Should().Be("\"2026-12-10T08:15:00.123Z\"");
        One(7).Should().Be("7");
        One(7_000_000_000L).Should().Be("7000000000");
        One(2.5).Should().Be("2.5");
        One(double.NaN).Should().Be("\"NaN\"");
        One(double.PositiveInfinity).Should().Be("\"Infinity\"");
        One(double.NegativeInfinity).Should().Be("\"-Infinity\"");
        One(new BsonDecimal128(12.34m)).Should().Be("12.34");
        One(new BsonDecimal128(Decimal128.NegativeInfinity)).Should().Be("\"-Infinity\"");
        One(new BsonDecimal128(Decimal128.QNaN)).Should().Be("\"NaN\"");
        One(true).Should().Be("true");
        One(BsonNull.Value).Should().Be("null");
        One("text").Should().Be("\"text\"");
        One(new BsonDocument { { "type", "Point" }, { "coordinates", new BsonArray { 1.5, 2 } } }).Should().Be("{\"type\":\"Point\",\"coordinates\":[1.5,2]}");
        // Any other BSON type: its Relaxed Extended JSON form.
        One(new BsonBinaryData(new byte[] { 1, 2 })).Should().Be("{\"$binary\":{\"base64\":\"AQI=\",\"subType\":\"00\"}}");
        One(new BsonDateTime(long.MaxValue)).Should().Be("{\"$date\":{\"$numberLong\":\"9223372036854775807\"}}");
    }

    [Fact]
    public void Array_Values_Keep_The_Rules_Inside()
    {
        var writer = new SchemaDataRecordWriter(Entity("v"), []);
        var json = Write(writer, new BsonDocument("v", new BsonArray { new BsonDateTime(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)), BsonNull.Value }));

        json.Should().Be("{\"v\":[\"2026-01-02T03:04:05.000Z\",null]}");
    }

    private static SchemaDefinition NodeEntity() => new()
    {
        SchemaName = "Tree", SchemaType = SchemaType.Entity,
        Fields = [new FieldDefinition { Name = "root", Type = "nodedto" }, new FieldDefinition { Name = "items", Type = "NodeDto" }],
    };

    private static Dictionary<string, SchemaDefinition> NodeDtos() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["NodeDto"] = new()
        {
            SchemaName = "NodeDto", SchemaType = SchemaType.Dto,
            Fields =
            [
                new FieldDefinition { Name = "label", Type = "String" },
                new FieldDefinition { Name = "secret", Type = "String", IsPIIData = true },
                new FieldDefinition { Name = "ItemId", Type = "String", IsPIIData = true },
                new FieldDefinition { Name = "child", Type = "NodeDto" },
            ],
        },
    };

    [Fact]
    public void Pii_Of_A_Dto_That_Contains_Itself_Is_Left_Out_At_Any_Depth_And_Type_Case_H4_C6()
    {
        // The paths stop at the nesting limit; the DTO's own flags still apply below it (field Type "nodedto" vs DTO "NodeDto").
        var writer = new SchemaDataRecordWriter(NodeEntity(), SchemaDataPiiPaths.Collect(NodeEntity(), NodeDtos()), NodeDtos());
        BsonDocument Node(int level) => level == 0
            ? new BsonDocument { { "label", "leaf" }, { "secret", "deep-secret" } }
            : new BsonDocument { { "label", "l" + level }, { "secret", "s" + level }, { "child", Node(level - 1) } };

        var json = Write(writer, new BsonDocument { { "_id", "r1" }, { "root", Node(8) }, { "items", new BsonArray { Node(6), Node(0) } } });

        json.Should().NotContain("secret\"").And.NotContain("deep-secret");
        Parse(json).GetProperty("root").GetProperty("child").GetProperty("child").GetProperty("label").GetString().Should().Be("l6");
    }

    [Fact]
    public void A_Nested_Id_Is_Written_As_ItemId_And_Left_Out_When_The_Dto_Marks_ItemId_Pii()
    {
        var plain = new SchemaDataRecordWriter(Entity("line"), []);
        var marked = new SchemaDataRecordWriter(NodeEntity(), [], NodeDtos());

        var line = Parse(Write(plain, new BsonDocument { { "_id", "r1" }, { "line", new BsonDocument { { "_id", "n1" }, { "ItemId", "dup" }, { "q", 2 } } } }));
        var node = Parse(Write(marked, new BsonDocument { { "_id", "r1" }, { "root", new BsonDocument { { "_id", "n1" }, { "label", "a" } } } }));

        line.GetProperty("line").EnumerateObject().Select(p => (p.Name, p.Value.ToString())).Should().Equal(("ItemId", "n1"), ("q", "2"));
        node.GetProperty("root").EnumerateObject().Select(p => p.Name).Should().Equal("label");
    }

    [Fact]
    public void An_Inner_Copy_Flag_On_A_Dto_Field_Leaves_Out_Only_That_Field()
    {
        var entity = NodeEntity();
        var writer = new SchemaDataRecordWriter(entity, ["root.child"], NodeDtos());

        var json = Parse(Write(writer, new BsonDocument
        {
            { "_id", "r1" },
            { "root", new BsonDocument { { "label", "a" }, { "child", new BsonDocument { { "label", "b" } } } } },
            { "items", new BsonDocument { { "label", "c" }, { "child", new BsonDocument { { "label", "d" } } } } },
        }));

        json.GetProperty("root").EnumerateObject().Select(p => p.Name).Should().Equal("label");
        json.GetProperty("items").GetProperty("child").GetProperty("label").GetString().Should().Be("d");
    }
}
