using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Export;
using DataGateway.DomainService.Validators;
using FluentAssertions;

namespace DataGateway.DomainService.Tests.Helpers;

/// <summary>The schema export file format version 2 (#97 §6.2, §6.3).</summary>
public class SchemaExchangeCodecTests
{
    private static readonly DateTime ExportedAt = new(2026, 11, 25, 10, 0, 0, DateTimeKind.Utc);

    private static List<SchemaExportDocument> Documents() =>
    [
        new()
        {
            SchemaName = "Customer",
            CollectionName = "Customers",
            SchemaType = SchemaType.Entity,
            Description = "Ünïcode + <tags> & \"quotes\"",
            Fields =
            [
                new ExportFieldDefinition { Name = "email", Type = "String", IsUniqueData = true, RequiredOn = RequiredOn.Both },
                new ExportFieldDefinition
                {
                    Name = "score", Type = "Float",
                    ValidationRules = [new ExportValidationRule { Type = ValidationType.NotEmpty, Value = 0.1, SecondaryValue = 1e-7, IsActive = true }]
                },
            ],
            Indexes = [new ExportIndexDefinition { Name = "email_1", IsUnique = true, Fields = [new ExportIndexField { FieldName = "email", Direction = 1 }] }],
        },
    ];

    private static JsonObject Root(byte[] file) => JsonNode.Parse(file)!.AsObject();

    private static byte[] Bytes(JsonNode node) => Encoding.UTF8.GetBytes(node.ToJsonString());

    // ---- canonical form and hash (D24) ----

    [Fact]
    public void Canonicalize_MatchesTheProxyCodecOutput_ForTheSameNode()
    {
        // Fixture produced by ProxyTransferCodec.Canonicalize (Proxy.DomainService) for this input: keys sorted
        // ordinal at every depth (upper case first), array order kept, no whitespace, default escaping.
        const string input = """{"b":1,"a":{"d":[3,{"z":0.1,"y":"é+<\"\n","x":1e-7}],"c":null,"C":true},"Schemas":[{"Name":"Ω"}]}""";
        const string proxyOutput = "{\"Schemas\":[{\"Name\":\"\\u03A9\"}],\"a\":{\"C\":true,\"c\":null,\"d\":[3,{\"x\":1e-7,\"y\":\"\\u00E9\\u002B\\u003C\\u0022\\n\",\"z\":0.1}]},\"b\":1}";

        SchemaExchangeCodec.Canonicalize(JsonNode.Parse(input)).Should().Be(proxyOutput);
    }

    [Fact]
    public void ContentHash_IsTheSha256OfTheCanonicalOptionsAndSchemasObject()
    {
        var options = JsonNode.Parse("""["Schema","Indexes"]""");
        var schemas = JsonNode.Parse("""[{"SchemaName":"Customer","Fields":[]}]""");
        var canonical = SchemaExchangeCodec.Canonicalize(new JsonObject { ["Schemas"] = schemas!.DeepClone(), ["Options"] = options!.DeepClone() });

        var hash = SchemaExchangeCodec.ContentHash(options, schemas);

        canonical.Should().Be("""{"Options":["Schema","Indexes"],"Schemas":[{"Fields":[],"SchemaName":"Customer"}]}""");
        hash.Should().Be(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))));
        // The same value ProxyTransferCodec.Hash gives for this object.
        hash.Should().Be("fe127f9ef5dce105bf82017ab60aaa985d979b340c7d5ea4d36c887470a72f8b");
    }

    [Fact]
    public void ContentHash_IsStable_AndIgnoresKeyOrderAndWhitespace()
    {
        var a = SchemaExchangeCodec.ContentHash(JsonNode.Parse("""["Schema"]"""), JsonNode.Parse("""[{"A":1,"B":[2,3]}]"""));
        var b = SchemaExchangeCodec.ContentHash(JsonNode.Parse(""" [ "Schema" ] """), JsonNode.Parse("""[ { "B" : [2,3], "A" : 1 } ]"""));
        var reordered = SchemaExchangeCodec.ContentHash(JsonNode.Parse("""["Schema"]"""), JsonNode.Parse("""[{"A":1,"B":[3,2]}]"""));

        a.Should().Be(b).And.MatchRegex("^[0-9a-f]{64}$");
        reordered.Should().NotBe(a, "array order is part of the content");
    }

    // ---- writing ----

    [Fact]
    public void Write_ProducesTheVersion2Object_WithAHashThatRecomputesFromTheFile()
    {
        var file = SchemaExchangeCodec.Write(Documents(), SchemaExportOption.All, ExportedAt);

        var root = Root(file);
        root.Select(p => p.Key).Should().Equal("Format", "SchemaVersion", "ExportedAt", "Options", "ContentHash", "Schemas");
        root["Format"]!.GetValue<string>().Should().Be("blocks.data.schema-export");
        root["SchemaVersion"]!.GetValue<int>().Should().Be(2);
        root["ExportedAt"]!.GetValue<string>().Should().Be("2026-11-25T10:00:00Z");
        root["Options"]!.AsArray().Select(o => o!.GetValue<string>()).Should().Equal("Schema", "AccessPolicies", "ValidationRules", "Indexes");
        root["ContentHash"]!.GetValue<string>().Should().Be(SchemaExchangeCodec.ContentHash(root["Options"], root["Schemas"]));
        Encoding.UTF8.GetString(file).Should().Contain("\n  \"Format\"", "the file stays indented").And.Contain("Ünïcode + <tags>");
    }

    [Theory]
    [InlineData(SchemaExportOption.Schema, new[] { "Schema" })]
    [InlineData(SchemaExportOption.AccessPolicies, new[] { "Schema", "AccessPolicies" })]
    [InlineData(SchemaExportOption.Indexes | SchemaExportOption.ValidationRules, new[] { "Schema", "ValidationRules", "Indexes" })]
    [InlineData((SchemaExportOption)15, new[] { "Schema", "AccessPolicies", "ValidationRules", "Indexes" })]
    public void OptionNames_StartWithSchema_InTheFixedOrder_IgnoringUnknownBits(SchemaExportOption option, string[] expected) =>
        SchemaExchangeCodec.OptionNames(option).Should().Equal(expected);

    // ---- reading ----

    [Fact]
    public void Read_OfAWrittenFile_GivesBackItsContent()
    {
        var read = SchemaExchangeCodec.Read(SchemaExchangeCodec.Write(Documents(), SchemaExportOption.Schema | SchemaExportOption.Indexes, ExportedAt));

        read.IsLegacy.Should().BeFalse();
        read.SchemaVersion.Should().Be(2);
        read.Options.Should().Be(SchemaExportOption.Indexes);
        read.ExportedAt.Should().Be(ExportedAt);
        read.Schemas.Should().ContainSingle().Which.Fields[0].RequiredOn.Should().Be(RequiredOn.Both);
        read.Schemas[0].Indexes.Should().ContainSingle().Which.Name.Should().Be("email_1");
    }

    [Fact]
    public void Read_MatchesRootPropertyNamesCaseInsensitively()
    {
        var root = Root(SchemaExchangeCodec.Write(Documents(), SchemaExportOption.AccessPolicies, ExportedAt));
        var renamed = new JsonObject(root.Select(p => KeyValuePair.Create(p.Key.ToLowerInvariant(), p.Value?.DeepClone())));

        var read = SchemaExchangeCodec.Read(Bytes(renamed));

        read.Options.Should().Be(SchemaExportOption.AccessPolicies);
        read.Schemas.Should().ContainSingle().Which.SchemaName.Should().Be("Customer");
    }

    [Fact]
    public void Read_OfALegacyArray_IsVersion1()
    {
        var read = SchemaExchangeCodec.Read(JsonSerializer.SerializeToUtf8Bytes(Documents()));

        read.IsLegacy.Should().BeTrue();
        read.SchemaVersion.Should().Be(1);
        read.Options.Should().Be(SchemaExportOption.Schema);
        read.Schemas.Should().ContainSingle().Which.SchemaName.Should().Be("Customer");
    }

    [Fact]
    public void Read_OfJsonNull_IsAnEmptyLegacyFile_AsBefore()
    {
        var read = SchemaExchangeCodec.Read(Encoding.UTF8.GetBytes("null"));

        read.IsLegacy.Should().BeTrue();
        read.Schemas.Should().BeEmpty();
    }

    [Theory]
    [InlineData(new byte[] { 0x01, 0x02 })]
    [InlineData(new byte[] { (byte)'"', (byte)'x', (byte)'"' })]
    public void Read_OfBytesThatAreNotAnExportFile_ThrowsInvalidOperation_WithoutUserErrors(byte[] bytes)
    {
        var act = () => SchemaExchangeCodec.Read(bytes);

        act.Should().Throw<InvalidOperationException>().Which.Should().NotBeOfType<SchemaImportValidationException>();
    }

    [Fact]
    public void Read_OfAVersion2FileWhoseSchemasAreNotAList_ThrowsInvalidOperation()
    {
        var root = new JsonObject
        {
            ["Format"] = SchemaExportFile.FormatName, ["SchemaVersion"] = 2, ["Options"] = new JsonArray("Schema"),
            ["Schemas"] = new JsonObject(),
        };
        root["ContentHash"] = SchemaExchangeCodec.ContentHash(root["Options"], root["Schemas"]);

        var act = () => SchemaExchangeCodec.Read(Bytes(root));

        act.Should().Throw<InvalidOperationException>().Which.Should().NotBeOfType<SchemaImportValidationException>();
    }

    public static TheoryData<string, string> InvalidFiles => new()
    {
        { """{"Format":"blocks.proxy.export","SchemaVersion":2,"Options":["Schema"],"Schemas":[]}""", "The file is not a Blocks schema export file." },
        { """{"SchemaVersion":2,"Options":["Schema"],"Schemas":[]}""", "The file is not a Blocks schema export file." },
        { """{"Format":"blocks.data.schema-export","Options":["Schema"],"Schemas":[]}""", "The file is not a Blocks schema export file." },
        { """{"Format":"blocks.data.schema-export","SchemaVersion":3,"Options":["Schema"],"Schemas":[]}""", "This file uses export version 3, which this Blocks version cannot read." },
        { """{"Format":"blocks.data.schema-export","SchemaVersion":1,"Options":["Schema"],"Schemas":[]}""", "This file uses export version 1, which this Blocks version cannot read." },
        { """{"Format":"blocks.data.schema-export","SchemaVersion":2,"Options":["AccessPolicies"],"Schemas":[]}""", "The file's Options are not valid." },
        { """{"Format":"blocks.data.schema-export","SchemaVersion":2,"Options":["Schema","Everything"],"Schemas":[]}""", "The file's Options are not valid." },
        { """{"Format":"blocks.data.schema-export","SchemaVersion":2,"Options":["Schema","indexes"],"Schemas":[]}""", "The file's Options are not valid." },
        { """{"Format":"blocks.data.schema-export","SchemaVersion":2,"Options":"Schema","Schemas":[]}""", "The file's Options are not valid." },
        { """{"Format":"blocks.data.schema-export","SchemaVersion":2,"Options":["Schema",1],"Schemas":[]}""", "The file's Options are not valid." },
    };

    [Theory]
    [MemberData(nameof(InvalidFiles))]
    public void Read_OfAnInvalidVersion2Object_ThrowsTheUserMessage(string json, string message)
    {
        var act = () => SchemaExchangeCodec.Read(Encoding.UTF8.GetBytes(json));

        act.Should().Throw<SchemaImportValidationException>().Which.Errors.Should().Equal(message);
    }

    [Fact]
    public void Read_OfAHugeVersionNumber_QuotesItCutShort()
    {
        var json = $$"""{"Format":"blocks.data.schema-export","SchemaVersion":{{new string('9', 500)}},"Options":["Schema"],"Schemas":[]}""";

        var act = () => SchemaExchangeCodec.Read(Encoding.UTF8.GetBytes(json));

        act.Should().Throw<SchemaImportValidationException>().Which.Errors.Should()
            .Equal($"This file uses export version {new string('9', 20)}…, which this Blocks version cannot read.");
    }

    [Fact]
    public void Read_OfAFileEditedAfterExport_ReadsTheEditedContent_WithItsRecomputedHash()
    {
        var text = Encoding.UTF8.GetString(SchemaExchangeCodec.Write(Documents(), SchemaExportOption.All, ExportedAt));
        var edited = Encoding.UTF8.GetBytes(text.Replace("\"Customers\"", "\"Customerz\"", StringComparison.Ordinal));

        var read = SchemaExchangeCodec.Read(edited);

        var root = Root(edited);
        read.Schemas.Should().ContainSingle().Which.CollectionName.Should().Be("Customerz");
        read.ContentHash.Should().Be(SchemaExchangeCodec.ContentHash(root["Options"], root["Schemas"]))
            .And.NotBe(root["ContentHash"]!.GetValue<string>());
    }

    [Fact]
    public void Read_OfAnUneditedFile_GivesTheHashTheExportWrote()
    {
        var bytes = SchemaExchangeCodec.Write(Documents(), SchemaExportOption.All, ExportedAt);

        SchemaExchangeCodec.Read(bytes).ContentHash.Should().Be(Root(bytes)["ContentHash"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("""{"Format":"blocks.data.schema-export","SchemaVersion":2,"Options":["Schema"],"Schemas":[]}""")]
    [InlineData("""{"Format":"blocks.data.schema-export","SchemaVersion":2,"Options":["Schema"],"ContentHash":"00","Schemas":[]}""")]
    [InlineData("""{"Format":"blocks.data.schema-export","SchemaVersion":2,"Options":["Schema"],"ContentHash":7,"Schemas":[]}""")]
    public void Read_IgnoresAMissingOrWrongContentHash_AndRecomputesIt(string json)
    {
        var read = SchemaExchangeCodec.Read(Encoding.UTF8.GetBytes(json));

        read.Schemas.Should().BeEmpty();
        read.ContentHash.Should().Be(SchemaExchangeCodec.ContentHash(JsonNode.Parse("""["Schema"]"""), JsonNode.Parse("[]")));
    }

    [Fact]
    public void Read_AcceptsAReformattedFile_AndAnUpperCaseHash()
    {
        var root = Root(SchemaExchangeCodec.Write(Documents(), SchemaExportOption.All, ExportedAt));
        root["ContentHash"] = root["ContentHash"]!.GetValue<string>().ToUpperInvariant();

        var read = SchemaExchangeCodec.Read(Bytes(root));

        read.Schemas.Should().ContainSingle();
    }
}
