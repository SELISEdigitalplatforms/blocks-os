using Blocks.TestSupport;
using DataGateway.DomainService.Gateway;
using FluentAssertions;
using static DataGateway.DomainService.Tests.Rest.BatchTestSupport;

namespace DataGateway.DomainService.Tests.Rest;

/// <summary>SPEC36 §6.7 in a batch: each operation passes the Data Gateway action check; a refusal is that operation's result.</summary>
public partial class GatewayBatchServiceTests
{
    [Fact]
    public async Task Batch_AMemberWithoutChangeRecords_GetsTheWriteRefused_AndNothingIsStored_C9()
    {
        var service = await ServiceAsync();
        var http = Request(roles: ["admin"]);
        http.WithMemberAccess(MemberAccessTestSupport.Member(SchemaAccessGate.ReadRecordsOperation));

        var result = await service.RunAsync(http, Json("""
            { "atomic": false, "operations": [
                { "id": "a", "op": "insert", "schema": "Product", "input": { "Title": "member-insert" } }
            ] }
            """));

        var body = Body(result);
        Result(body, 0).GetProperty("httpStatus").GetInt32().Should().Be(403, body.GetRawText());
        Result(body, 0).GetProperty("errorCode").GetString().Should().Be("FORBIDDEN");
        (await StoredByTitleAsync("member-insert")).Should().BeNull();
    }

    [Fact]
    public async Task Batch_AMemberWithChangeRecords_WritesAsToday_H11()
    {
        var service = await ServiceAsync();
        var http = Request(roles: ["admin"]);
        http.WithMemberAccess(MemberAccessTestSupport.Member(SchemaAccessGate.ChangeRecordsOperation));

        var result = await service.RunAsync(http, Json("""
            { "operations": [ { "op": "insert", "schema": "Product", "input": { "Title": "member-write" } } ] }
            """));

        result.StatusCode.Should().Be(200, Body(result).GetRawText());
        (await StoredByTitleAsync("member-write")).Should().NotBeNull();
    }
}
