using System.Text.Json;
using DataGateway.Rest;
using DataGateway.Rest.Batch;
using FluentAssertions;

namespace DataGateway.DomainService.Tests.Rest;

/// <summary>
/// The <c>$ref</c> rules (spec §6.2, C2, Example 4): every invalid reference is a 400 <c>INVALID_REF</c> at its path,
/// naming the operation; valid ones are found in <c>where</c>, <c>input</c> (nested, in arrays) and as an upsert
/// <c>itemId</c>, and replaced by the referenced string (H2).
/// </summary>
public class BatchReferencesTests
{
    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static BatchRequest Request(params string[] operations) =>
        BatchRequestReader.Read(Json($$"""{ "operations": [{{string.Join(",", operations)}}] }"""), new RestLimits());

    private static BatchRefusalException Refused(params string[] operations)
    {
        var refusal = FluentActions.Invoking(() => BatchReferences.Validate(Request(operations))).Should().Throw<BatchRefusalException>().Which;
        refusal.Status.Should().Be(400);
        refusal.Code.Should().Be("INVALID_REF");
        refusal.FieldError!.ValidationType.Should().Be("InvalidValue");
        return refusal;
    }

    private const string InsertA = """{ "id": "a", "op": "insert", "schema": "A", "input": { "N": 1 } }""";
    private const string InsertLines = """{ "id": "lines", "op": "insert", "schema": "L", "input": [{ "N": 1 }, { "N": 2 }] }""";
    private const string UpsertU = """{ "id": "u", "op": "upsert", "schema": "A", "itemId": "u-1", "input": {} }""";
    private const string UpdateC = """{ "id": "c", "op": "update", "schema": "A", "where": { "N": { "eq": 1 } }, "input": { "N": 2 } }""";
    private const string DeleteD = """{ "id": "d", "op": "delete", "schema": "A", "where": { "N": { "eq": 1 } } }""";

    private static string InsertRef(string reference, string schema = "B") =>
        $$"""{ "op": "insert", "schema": "{{schema}}", "input": { "Ref": {{reference}} } }""";

    [Fact]
    public void Example4_RefToALaterOperation_IsRefusedAtItsPath()
    {
        var refusal = Refused(
            """{ "op": "insert", "schema": "A", "input": { "B": { "$ref": "x.itemId" } } }""",
            """{ "id": "x", "op": "insert", "schema": "B", "input": {} }""");

        refusal.FieldError!.Field.Should().Be("operations[0].input.B");
        refusal.OperationIndex.Should().Be(0);
        refusal.OperationId.Should().BeNull();
    }

    public static TheoryData<string[], string> InvalidReferences => new()
    {
        // unknown id
        { [InsertA, InsertRef("""{ "$ref": "nope.itemId" }""")], "operations[1].input.Ref" },
        // self
        { ["""{ "id": "s", "op": "insert", "schema": "A", "input": { "Ref": { "$ref": "s.itemId" } } }"""], "operations[0].input.Ref" },
        // a target without an id cannot be named: the name is unknown
        { ["""{ "op": "insert", "schema": "A", "input": {} }""", InsertRef("""{ "$ref": "0.itemId" }""")], "operations[1].input.Ref" },
        // itemId on an array insert
        { [InsertLines, InsertRef("""{ "$ref": "lines.itemId" }""")], "operations[1].input.Ref" },
        // itemIds[n] on a single insert and on an upsert
        { [InsertA, InsertRef("""{ "$ref": "a.itemIds[0]" }""")], "operations[1].input.Ref" },
        { [UpsertU, InsertRef("""{ "$ref": "u.itemIds[0]" }""")], "operations[1].input.Ref" },
        // n past the end
        { [InsertLines, InsertRef("""{ "$ref": "lines.itemIds[2]" }""")], "operations[1].input.Ref" },
        // a ref to an update or a delete
        { [UpdateC, InsertRef("""{ "$ref": "c.itemId" }""")], "operations[1].input.Ref" },
        { [DeleteD, InsertRef("""{ "$ref": "d.itemId" }""")], "operations[1].input.Ref" },
        // another field name, malformed strings
        { [InsertA, InsertRef("""{ "$ref": "a.ItemId" }""")], "operations[1].input.Ref" },
        { [InsertA, InsertRef("""{ "$ref": "a.name" }""")], "operations[1].input.Ref" },
        { [InsertLines, InsertRef("""{ "$ref": "lines.itemIds[01]" }""")], "operations[1].input.Ref" },
        { [InsertLines, InsertRef("""{ "$ref": "lines.itemIds[-1]" }""")], "operations[1].input.Ref" },
        { [InsertLines, InsertRef("""{ "$ref": "lines.itemIds[+1]" }""")], "operations[1].input.Ref" },
        { [InsertLines, InsertRef("""{ "$ref": "lines.itemIds[ 1]" }""")], "operations[1].input.Ref" },
        { [InsertA, InsertRef("""{ "$ref": "a.itemId " }""")], "operations[1].input.Ref" },
        // a trailing line feed ($ in a .NET pattern would accept it)
        { [InsertA, InsertRef("""{ "$ref": "a.itemId\n" }""")], "operations[1].input.Ref" },
        { [InsertLines, InsertRef("""{ "$ref": "lines.itemIds[1]\n" }""")], "operations[1].input.Ref" },
        { [InsertA, InsertRef("""{ "$ref": "a" }""")], "operations[1].input.Ref" },
        { [InsertA, InsertRef("""{ "$ref": 1 }""")], "operations[1].input.Ref" },
        { [InsertA, InsertRef("""{ "$ref": { "id": "a" } }""")], "operations[1].input.Ref" },
        // $ref plus another property
        { [InsertA, InsertRef("""{ "$ref": "a.itemId", "x": 1 }""")], "operations[1].input.Ref" },
        // in a where and as an upsert itemId
        { [InsertA, """{ "op": "update", "schema": "A", "where": { "ItemId": { "eq": { "$ref": "b.itemId" } } }, "input": {} }"""],
            "operations[1].where.ItemId.eq" },
        { [InsertLines, """{ "op": "upsert", "schema": "L", "itemId": { "$ref": "lines.itemId" }, "input": {} }"""], "operations[1].itemId" },
        { [InsertA, """{ "op": "upsert", "schema": "L", "itemId": { "$ref": "a.itemId", "y": 2 }, "input": {} }"""], "operations[1].itemId" },
        // nested in arrays
        { [InsertA, """{ "op": "insert", "schema": "L", "input": [{ "OrderId": { "$ref": "a.itemId" } }, { "OrderId": { "$ref": "zz.itemId" } }] }"""],
            "operations[1].input[1].OrderId" },
    };

    [Theory]
    [MemberData(nameof(InvalidReferences))]
    public void InvalidReferences_AreRefused(string[] operations, string field)
    {
        var refusal = Refused(operations);

        refusal.FieldError!.Field.Should().Be(field);
        refusal.OperationIndex.Should().Be(operations.Length - 1);
    }

    [Fact]
    public void Example4_TheOtherRefusedForms()
    {
        Refused(InsertLines, InsertRef("""{ "$ref": "lines.itemId" }""")).Message.Should().Contain("itemIds[n]");
        Refused(InsertLines, InsertRef("""{ "$ref": "lines.itemIds[2]" }""")).Message.Should().Contain("past the end");
        Refused(UpdateC, InsertRef("""{ "$ref": "c.itemId" }""")).Message.Should().Contain("is an update");
    }

    [Fact]
    public void ValidReferences_AreFound_Everywhere()
    {
        var references = BatchReferences.Validate(Request(
            InsertA,
            InsertLines,
            UpsertU,
            """{ "op": "insert", "schema": "L", "input": [{ "OrderId": { "$ref": "a.itemId" } }, { "Pair": { "Left": { "$ref": "lines.itemIds[1]" } } }] }""",
            """{ "op": "update", "schema": "A", "where": { "ItemId": { "in": [{ "$ref": "a.itemId" }, { "$ref": "u.itemId" }] } }, "input": { "Last": { "$ref": "lines.itemIds[0]" } } }""",
            """{ "op": "upsert", "schema": "A", "itemId": { "$ref": "u.itemId" }, "input": { "Name": "y" } }""",
            """{ "op": "insert", "schema": "L", "input": [{ "Only": { "$ref": "lines.itemIds[0]" } }] }"""));

        references[0].Should().BeEmpty();
        references[3].Select(r => (r.Path, r.TargetId, r.TargetIndex, r.Position)).Should().Equal(
            ("operations[3].input[0].OrderId", "a", 0, (int?)null),
            ("operations[3].input[1].Pair.Left", "lines", 1, 1));
        references[4].Select(r => r.Path).Should().Equal(
            "operations[4].where.ItemId.in[0]", "operations[4].where.ItemId.in[1]", "operations[4].input.Last");
        references[5].Should().ContainSingle().Which.Path.Should().Be("operations[5].itemId");
        references[6].Should().ContainSingle().Which.Position.Should().Be(0);
    }

    [Fact]
    public void OneRowArray_CanBeReferenced_AtZero()
    {
        var references = BatchReferences.Validate(Request(
            """{ "id": "one", "op": "insert", "schema": "L", "input": [{ "N": 1 }] }""",
            InsertRef("""{ "$ref": "one.itemIds[0]" }""")));

        references[1].Should().ContainSingle().Which.Position.Should().Be(0);
    }

    [Fact]
    public void Substitute_ReplacesEachRef_ByItsString_BeforeParsing()
    {
        var where = Json("""{ "ItemId": { "eq": { "$ref": "a.itemId" } }, "or": [{ "Code": { "in": [{ "$ref": "lines.itemIds[1]" }, "x"] } }] }""");

        var substituted = BatchReferences.Substitute(where, (id, position) => position is null ? $"{id}-id" : $"{id}-{position}");

        substituted.GetRawText().Should().Be("""{"ItemId":{"eq":"a-id"},"or":[{"Code":{"in":["lines-1","x"]}}]}""");
    }

    [Fact]
    public void Substitute_ReplacesARootRef_AndKeepsRepeatedProperties()
    {
        BatchReferences.Substitute(Json("""{ "$ref": "u.itemId" }"""), (_, _) => "u-1").GetString().Should().Be("u-1");

        // A repeated property stays, so the record reader refuses it as on the single routes.
        BatchReferences.Substitute(Json("""{ "A": 1, "A": { "$ref": "u.itemId" } }"""), (_, _) => "u-1")
            .GetRawText().Should().Be("""{"A":1,"A":"u-1"}""");
    }

    [Fact]
    public void IsReference_NeedsAnObjectWithARefProperty()
    {
        BatchReferences.IsReference(Json("""{ "$ref": "a.itemId" }""")).Should().BeTrue();
        BatchReferences.IsReference(Json("""{ "$ref": 1, "x": 2 }""")).Should().BeTrue();
        BatchReferences.IsReference(Json("""{ "ref": "a.itemId" }""")).Should().BeFalse();
        BatchReferences.IsReference(Json("\"$ref\"")).Should().BeFalse();
    }
}
