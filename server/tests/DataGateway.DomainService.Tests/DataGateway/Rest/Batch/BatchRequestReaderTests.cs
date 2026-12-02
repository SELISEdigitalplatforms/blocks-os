using System.Text;
using System.Text.Json;
using DataGateway.Rest;
using DataGateway.Rest.Batch;
using FluentAssertions;

namespace DataGateway.DomainService.Tests.Rest;

/// <summary>
/// The batch structure check (spec §6.3 step 2, C1): every refusal is a 400 <c>INVALID_BATCH</c> with the JSON path of
/// what is wrong and, when one operation is concerned, that operation; it reads no schema.
/// </summary>
public class BatchRequestReaderTests
{
    private static readonly RestLimits Limits = new();

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static BatchRequest Read(string json, RestLimits? limits = null) => BatchRequestReader.Read(Json(json), limits ?? Limits);

    private static BatchRefusalException Refused(string json, RestLimits? limits = null)
    {
        var refusal = FluentActions.Invoking(() => Read(json, limits)).Should().Throw<BatchRefusalException>().Which;
        refusal.Status.Should().Be(400);
        refusal.Code.Should().Be("INVALID_BATCH");
        refusal.FieldError!.ValidationType.Should().Be("InvalidValue");
        refusal.FieldError.Message.Should().Be(refusal.Message);
        return refusal;
    }

    private static string Insert(string schema = "E", string input = """{ "Name": "a" }""") =>
        $$"""{ "op": "insert", "schema": "{{schema}}", "input": {{input}} }""";

    private static string Batch(params string[] operations) => $$"""{ "operations": [{{string.Join(",", operations)}}] }""";

    private static string Inserts(int count) => Batch(Enumerable.Repeat(Insert(), count).ToArray());

    [Fact]
    public void ValidBatch_IsRead_WithDefaults()
    {
        var request = Read(Batch(
            """{ "id": "a", "op": "insert", "schema": "Order", "input": [{ "Total": 1 }, { "Total": 2 }] }""",
            """{ "op": "update", "schema": "Order", "where": { "Total": { "gt": 1 } }, "input": { "Total": 3 } }""",
            """{ "op": "upsert", "schema": "Order", "itemId": "o-1", "input": { "Total": 4 } }""",
            """{ "op": "delete", "schema": "Order", "where": { "Total": { "eq": 4 } }, "hardDelete": true }"""));

        request.Atomic.Should().BeTrue();
        request.StopOnError.Should().BeFalse();
        request.Operations.Select(o => o.Op).Should().Equal("insert", "update", "upsert", "delete");
        request.Operations.Select(o => o.RestOperation).Should().Equal(
            RestOperation.InsertMany, RestOperation.UpdateMany, RestOperation.Upsert, RestOperation.DeleteMany);
        request.Operations[0].Id.Should().Be("a");
        request.Operations[0].IsArrayInsert.Should().BeTrue();
        request.Operations[3].HardDelete.Should().BeTrue();
        request.Operations[1].HardDelete.Should().BeFalse();
    }

    [Fact]
    public void Modes_AreRead()
    {
        var request = Read($$"""{ "atomic": false, "stopOnError": true, "operations": [{{Insert()}}] }""");

        request.Atomic.Should().BeFalse();
        request.StopOnError.Should().BeTrue();
    }

    [Fact]
    public void StopOnError_WithAtomic_IsAccepted()
    {
        // H15: accepted, and (as the service tests show) without effect.
        var request = Read($$"""{ "atomic": true, "stopOnError": true, "operations": [{{Insert()}}] }""");

        request.Atomic.Should().BeTrue();
        request.StopOnError.Should().BeTrue();
    }

    [Fact]
    public void OneHundredOperations_AreAccepted_OneHundredAndOneRefused()
    {
        Read(Inserts(100)).Operations.Should().HaveCount(100);

        var refusal = Refused(Inserts(101));
        refusal.FieldError!.Field.Should().Be("operations");
        refusal.OperationIndex.Should().BeNull();
    }

    [Theory]
    [InlineData("""{ "operations": [] }""", "operations")]
    [InlineData("""{ }""", "operations")]
    [InlineData("""{ "operations": {} }""", "operations")]
    [InlineData("""[]""", "(root)")]
    [InlineData("""{ "atomic": "yes", "operations": [] }""", "atomic")]
    [InlineData("""{ "stopOnError": 1, "operations": [] }""", "stopOnError")]
    [InlineData("""{ "Atomic": true, "operations": [] }""", "Atomic")]
    [InlineData("""{ "atomic": true, "atomic": false, "operations": [] }""", "atomic")]
    public void BatchLevelProblems_AreRefusedWithoutAnOperation(string json, string field)
    {
        var refusal = Refused(json);

        refusal.FieldError!.Field.Should().Be(field);
        refusal.OperationIndex.Should().BeNull();
    }

    public static TheoryData<string, string> OperationProblems => new()
    {
        // op
        { """{ "op": "Insert", "schema": "E", "input": {} }""", "operations[1].op" },
        { """{ "op": "merge", "schema": "E", "input": {} }""", "operations[1].op" },
        { """{ "schema": "E", "input": {} }""", "operations[1].op" },
        { """{ "op": 1, "schema": "E", "input": {} }""", "operations[1].op" },
        // shape
        { "\"insert\"", "operations[1]" },
        { """{ "op": "insert", "schema": "E", "input": {}, "extra": 1 }""", "operations[1].extra" },
        { """{ "op": "insert", "op": "insert", "schema": "E", "input": {} }""", "operations[1].op" },
        { """{ "op": "insert", "input": {} }""", "operations[1].schema" },
        { """{ "op": "insert", "schema": 5, "input": {} }""", "operations[1].schema" },
        // id
        { """{ "id": "bad id!", "op": "insert", "schema": "E", "input": {} }""", "operations[1].id" },
        { """{ "id": "", "op": "insert", "schema": "E", "input": {} }""", "operations[1].id" },
        { """{ "id": 7, "op": "insert", "schema": "E", "input": {} }""", "operations[1].id" },
        // fields per op
        { """{ "op": "upsert", "schema": "E", "itemId": "x", "where": { "A": { "eq": "a" } }, "input": {} }""", "operations[1].where" },
        { """{ "op": "insert", "schema": "E", "where": { "A": { "eq": "a" } }, "input": {} }""", "operations[1].where" },
        { """{ "op": "update", "schema": "E", "where": { "A": { "eq": "a" } }, "input": {}, "hardDelete": true }""", "operations[1].hardDelete" },
        { """{ "op": "insert", "schema": "E", "input": {}, "hardDelete": false }""", "operations[1].hardDelete" },
        { """{ "op": "delete", "schema": "E", "where": { "A": { "eq": "a" } }, "input": {} }""", "operations[1].input" },
        { """{ "op": "insert", "schema": "E", "itemId": "x", "input": {} }""", "operations[1].itemId" },
        { """{ "op": "update", "schema": "E", "itemId": "x", "where": { "A": { "eq": "a" } }, "input": {} }""", "operations[1].itemId" },
        { """{ "op": "delete", "schema": "E", "itemId": "x", "where": { "A": { "eq": "a" } } }""", "operations[1].itemId" },
        { """{ "op": "insert", "schema": "E" }""", "operations[1].input" },
        { """{ "op": "update", "schema": "E", "input": {} }""", "operations[1].where" },
        { """{ "op": "update", "schema": "E", "where": { "A": { "eq": "a" } } }""", "operations[1].input" },
        { """{ "op": "upsert", "schema": "E", "input": {} }""", "operations[1].itemId" },
        { """{ "op": "upsert", "schema": "E", "itemId": "x" }""", "operations[1].input" },
        { """{ "op": "delete", "schema": "E" }""", "operations[1].where" },
        // types
        { """{ "op": "delete", "schema": "E", "where": { "A": { "eq": "a" } }, "hardDelete": "true" }""", "operations[1].hardDelete" },
        { """{ "op": "delete", "schema": "E", "where": [] }""", "operations[1].where" },
        { """{ "op": "insert", "schema": "E", "input": "x" }""", "operations[1].input" },
        // array only on insert
        { """{ "op": "update", "schema": "E", "where": { "A": { "eq": "a" } }, "input": [{}] }""", "operations[1].input" },
        { """{ "op": "upsert", "schema": "E", "itemId": "x", "input": [{}] }""", "operations[1].input" },
        // records
        { """{ "op": "insert", "schema": "E", "input": [] }""", "operations[1].input" },
        { """{ "op": "insert", "schema": "E", "input": [{}, 3] }""", "operations[1].input[1]" },
        // empty where
        { """{ "op": "update", "schema": "E", "where": {}, "input": {} }""", "operations[1].where" },
        { """{ "op": "delete", "schema": "E", "where": {} }""", "operations[1].where" },
        // literal upsert item id
        { """{ "op": "upsert", "schema": "E", "itemId": "has space", "input": {} }""", "operations[1].itemId" },
        { """{ "op": "upsert", "schema": "E", "itemId": "", "input": {} }""", "operations[1].itemId" },
        { """{ "op": "upsert", "schema": "E", "itemId": 12, "input": {} }""", "operations[1].itemId" },
        { """{ "op": "upsert", "schema": "E", "itemId": { "id": "x" }, "input": {} }""", "operations[1].itemId" },
    };

    [Theory]
    [MemberData(nameof(OperationProblems))]
    public void OperationProblems_AreRefusedAtTheirPath_NamingTheOperation(string operation, string field)
    {
        var refusal = Refused(Batch(Insert(), operation));

        refusal.FieldError!.Field.Should().Be(field);
        refusal.OperationIndex.Should().Be(1);
    }

    [Fact]
    public void TheFailedOperation_CarriesItsId_WhenItHasOne()
    {
        var refusal = Refused(Batch("""{ "id": "x1", "op": "Insert", "schema": "E", "input": {} }"""));

        refusal.OperationIndex.Should().Be(0);
        refusal.OperationId.Should().Be("x1");
    }

    [Fact]
    public void RepeatedId_IsRefusedAtTheLaterOperation()
    {
        var refusal = Refused(Batch(
            """{ "id": "a", "op": "insert", "schema": "E", "input": {} }""",
            """{ "id": "b", "op": "insert", "schema": "E", "input": {} }""",
            """{ "id": "a", "op": "insert", "schema": "E", "input": {} }"""));

        refusal.FieldError!.Field.Should().Be("operations[2].id");
        refusal.OperationIndex.Should().Be(2);
    }

    [Fact]
    public void TheFirstFailure_InOperationOrder_Wins()
    {
        var refusal = Refused(Batch(Insert(), """{ "op": "nope", "schema": "E" }""", """{ "op": "Insert" }"""));

        refusal.OperationIndex.Should().Be(1);
        refusal.FieldError!.Field.Should().Be("operations[1].op");
    }

    [Fact]
    public void InsertArray_OfOneThousandRecords_IsAccepted_OneThousandAndOneRefused()
    {
        string Records(int count) => "[" + string.Join(",", Enumerable.Repeat("""{ "N": 1 }""", count)) + "]";

        Read(Batch(Insert(input: Records(1000)))).Operations[0].IsArrayInsert.Should().BeTrue();
        Refused(Batch(Insert(input: Records(1001)))).FieldError!.Field.Should().Be("operations[0].input");
    }

    [Fact]
    public void BulkLimit_FollowsTheConfiguredLimit()
    {
        var limits = new RestLimits { MaxBulkItems = 2 };

        Read(Batch(Insert(input: "[{},{}]")), limits).Operations.Should().ContainSingle();
        Refused(Batch(Insert(input: "[{},{},{}]")), limits).FieldError!.Field.Should().Be("operations[0].input");
    }

    [Fact]
    public void Input_NestedDeeperThanTheRecordReaderAllows_IsRefused()
    {
        string Nested(int levels)
        {
            var json = "1";
            for (var i = 0; i < levels; i++)
                json = $$"""{ "A": {{json}} }""";
            return json;
        }

        // The body is level 1, so 32 objects are allowed, as JsonRecordReader allows them.
        Read(Batch(Insert(input: Nested(32)))).Operations.Should().ContainSingle();
        Refused(Batch(Insert(input: Nested(33)))).FieldError!.Field.Should().Be("operations[0].input");
    }

    [Fact]
    public void RefObjects_AreValues_ForTheDepthRule()
    {
        var json = """{ "$ref": "a.itemId" }""";
        for (var i = 0; i < 31; i++)
            json = $$"""{ "A": {{json}} }""";

        Read(Batch("""{ "id": "a", "op": "insert", "schema": "E", "input": {} }""", Insert(input: json)))
            .Operations.Should().HaveCount(2);
    }

    [Fact]
    public void Where_OverTheDepthLimit_IsRefused_WithTheReadersMessage()
    {
        var where = """{ "Name": { "eq": "a" } }""";
        for (var i = 1; i < 9; i++)
            where = $$"""{ "and": [{{where}}] }""";

        var refusal = Refused(Batch($$"""{ "op": "delete", "schema": "E", "where": {{where}} }"""));

        refusal.FieldError!.Field.Should().Be("operations[0].where");
        refusal.Message.Should().Contain("nested more than 8 levels deep");
    }

    [Fact]
    public void Where_OverTheConditionLimit_IsRefused()
    {
        var items = new StringBuilder();
        for (var i = 0; i < 101; i++)
            items.Append(i == 0 ? "" : ",").Append($$"""{ "Age": { "eq": {{i}} } }""");

        var refusal = Refused(Batch($$"""{ "op": "delete", "schema": "E", "where": { "or": [{{items}}] } }"""));

        refusal.FieldError!.Field.Should().Be("operations[0].where");
        refusal.Message.Should().Contain("more than 100 conditions");
    }

    [Fact]
    public void UpsertItemId_AsARef_IsLeftForTheReferenceCheck()
    {
        var request = Read(Batch(
            """{ "id": "a", "op": "upsert", "schema": "E", "itemId": "e-1", "input": {} }""",
            """{ "op": "upsert", "schema": "E", "itemId": { "$ref": "a.itemId" }, "input": {} }"""));

        request.Operations[1].ItemId!.Value.ValueKind.Should().Be(JsonValueKind.Object);
    }

    [Fact]
    public void RequestedAtomic_ReadsAPlainFalseOnly()
    {
        BatchRequestReader.RequestedAtomic(Json("""{ "atomic": false }""")).Should().BeFalse();
        BatchRequestReader.RequestedAtomic(Json("""{ "atomic": "false" }""")).Should().BeTrue();
        BatchRequestReader.RequestedAtomic(Json("""[]""")).Should().BeTrue();
        BatchRequestReader.RequestedAtomic(default).Should().BeTrue();
    }

    [Theory]
    [InlineData("""{ "operations": [{ "id": "a\n", "op": "insert", "schema": "E", "input": {} }] }""", "operations[0].id")]
    [InlineData("""{ "operations": [{ "op": "upsert", "schema": "E", "itemId": "e-1\n", "input": {} }] }""", "operations[0].itemId")]
    public void ATrailingLineFeed_OnAnIdOrALiteralUpsertItemId_IsInvalidBatch(string json, string field) =>
        Refused(json).FieldError!.Field.Should().Be(field);
}
