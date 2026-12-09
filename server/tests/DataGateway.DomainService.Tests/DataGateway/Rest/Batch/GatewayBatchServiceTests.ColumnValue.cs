using DataGateway.DomainService.Tests.LockIn;
using FluentAssertions;
using static DataGateway.DomainService.Tests.Rest.BatchTestSupport;

namespace DataGateway.DomainService.Tests.Rest;

// Spec #311 (H10): batch update and delete filter on the value the caller sees, as GraphQL and the single REST routes
// do. The caller is u1, signed in and not impersonated.
public partial class GatewayBatchServiceTests
{
    [Fact]
    public async Task ColumnValue_UpdateWhereOnHiddenSecret_404_NothingWritten()
    {
        // E9: Secret is hidden from u1 on every row, so it counts as null and selects nothing.
        var service = await ServiceAsync();

        var result = await service.RunAsync(Request(user: "u1"), Json("""
            { "operations": [
                { "op": "update", "schema": "Product", "where": { "Secret": { "eq": "s-one" } }, "input": { "Stock": 1 } }
            ] }
            """));

        result.StatusCode.Should().Be(404, Body(result).GetRawText());
        Body(result).GetProperty("errorCode").GetString().Should().Be("NOT_FOUND");
        (await StoredAsync("p1"))!["Stock"].AsInt32.Should().Be(5);
    }

    [Fact]
    public async Task ColumnValue_DeleteWhereOnHiddenSecret_404_NothingDeleted()
    {
        var service = await ServiceAsync();

        var result = await service.RunAsync(Request(user: "u1"), Json("""
            { "operations": [ { "op": "delete", "schema": "Product", "where": { "Secret": { "startsWith": "s-" } } } ] }
            """));

        result.StatusCode.Should().Be(404, Body(result).GetRawText());
        (await StoredAsync("p1")).Should().NotBeNull();
        (await StoredAsync("p3")).Should().NotBeNull();
    }

    [Fact]
    public async Task ColumnValue_UpdateWhereSecretIsNull_OnLiveScoped_ChangesOnlyTheRowWhereItIsHidden()
    {
        // E3: u1 reads Secret on its Live row (p3) only; on its Draft row (p1) it counts as null.
        var service = await ServiceAsync(LockInTenant.WithLiveScopedSecret);

        var result = await service.RunAsync(Request(user: "u1"), Json("""
            { "operations": [
                { "op": "update", "schema": "Product", "where": { "Secret": { "in": [null] } }, "input": { "Stock": 99 } }
            ] }
            """));

        result.StatusCode.Should().Be(200, Body(result).GetRawText());
        Result(Body(result), 0).GetProperty("totalImpactedData").GetInt64().Should().Be(1);
        (await StoredAsync("p1"))!["Stock"].AsInt32.Should().Be(99);
        (await StoredAsync("p3"))!["Stock"].AsInt32.Should().Be(12);
    }

    [Fact]
    public async Task ColumnValue_DeleteWhereOnOwnerScopedSecret_Admin_DeletesOnlyTheRowsWhereItIsReadable()
    {
        // E6: the admin reaches every row but reads Secret only on the rows they own (p1, p3).
        var service = await ServiceAsync(LockInTenant.WithOwnerScopedSecret);

        var result = await service.RunAsync(Request(user: "u1", roles: ["admin"]), Json("""
            { "operations": [ { "op": "delete", "schema": "Product", "where": { "Secret": { "startsWith": "s-" } } } ] }
            """));

        result.StatusCode.Should().Be(200, Body(result).GetRawText());
        Result(Body(result), 0).GetProperty("totalImpactedData").GetInt64().Should().Be(2);
        (await StoredAsync("p2")).Should().NotBeNull();
    }
}
