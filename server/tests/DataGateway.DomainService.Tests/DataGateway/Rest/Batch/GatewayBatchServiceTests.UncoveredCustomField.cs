using DataGateway.DomainService.Tests.LockIn;
using FluentAssertions;
using static DataGateway.DomainService.Tests.Rest.BatchTestSupport;

namespace DataGateway.DomainService.Tests.Rest;

// #271 (B1-B5): a batch operation that sets or changes Product's OwnerUserId (own Write and Edit levels Custom, no
// column policy covers it) fails like its single route: 400 VALIDATION_ERROR with the same field errors. The caller is
// u1, signed in, not admin and not impersonated.
public partial class GatewayBatchServiceTests
{
    private const string ChangeOwnerRefused = "You don't have permission to change OwnerUserId on this record.";
    private const string SetOwnerRefused = "You don't have permission to set OwnerUserId on this record.";

    private static void ShouldBeOwnerFieldError(System.Text.Json.JsonElement errors, string message)
    {
        errors.GetArrayLength().Should().Be(1, errors.GetRawText());
        errors[0].GetProperty("field").GetString().Should().Be("OwnerUserId");
        errors[0].GetProperty("validationType").GetString().Should().Be("ColumnAccess");
        errors[0].GetProperty("message").GetString().Should().Be(message);
    }

    [Fact]
    public async Task UncoveredCustom_NonAtomic_UpdateFails400_TheOthersSaved_B1()
    {
        var service = await ServiceAsync(LockInTenant.WithUncoveredCustomField);

        var result = await service.RunAsync(Request(user: "u1"), Json("""
            { "atomic": false, "operations": [
                { "op": "insert", "schema": "Product", "input": { "Title": "n1" } },
                { "id": "u", "op": "update", "schema": "Product", "where": { "ItemId": { "eq": "p1" } }, "input": { "OwnerUserId": "u2" } },
                { "op": "insert", "schema": "Product", "input": { "Title": "n2" } }
            ] }
            """));

        result.StatusCode.Should().Be(207, Body(result).GetRawText());
        var body = Body(result);
        Statuses(body).Should().Equal("OK", "FAILED", "OK");
        Result(body, 1).GetProperty("httpStatus").GetInt32().Should().Be(400);
        Result(body, 1).GetProperty("errorCode").GetString().Should().Be("VALIDATION_ERROR");
        ShouldBeOwnerFieldError(Result(body, 1).GetProperty("fieldErrors"), "Record p1: " + ChangeOwnerRefused);
        (await StoredByTitleAsync("n1")).Should().NotBeNull();
        (await StoredByTitleAsync("n2")).Should().NotBeNull();
        (await StoredAsync("p1"))!["OwnerUserId"].AsString.Should().Be("u1");
    }

    [Fact]
    public async Task UncoveredCustom_Atomic_ArrayInsertFails400_NamingTheOperation_B2()
    {
        var service = await ServiceAsync(LockInTenant.WithUncoveredCustomField);

        var result = await service.RunAsync(Request(user: "u1"), Json("""
            { "operations": [
                { "op": "insert", "schema": "Product", "input": { "Title": "n1" } },
                { "op": "insert", "schema": "Product", "input": [{ "Title": "a" }, { "Title": "b", "OwnerUserId": "u1" }] }
            ] }
            """));

        // A standalone server cannot roll n1 back (see the class summary): the answer is what this shows.
        result.StatusCode.Should().Be(400, Body(result).GetRawText());
        var body = Body(result);
        body.GetProperty("errorCode").GetString().Should().Be("VALIDATION_ERROR");
        body.GetProperty("failedOperation").GetProperty("index").GetInt32().Should().Be(1);
        ShouldBeOwnerFieldError(body.GetProperty("fieldErrors"), "Item 1: " + SetOwnerRefused);
        Statuses(body).Should().Equal("ROLLED_BACK", "FAILED");
        (await StoredByTitleAsync("a")).Should().BeNull();
        (await StoredByTitleAsync("b")).Should().BeNull();
    }

    [Fact]
    public async Task UncoveredCustom_UpsertOfANewRecord_FailsAsAnInsert_B3()
    {
        var service = await ServiceAsync(LockInTenant.WithUncoveredCustomField);

        var result = await service.RunAsync(Request(user: "u1"), Json("""
            { "atomic": false, "operations": [
                { "op": "upsert", "schema": "Product", "itemId": "e-1", "input": { "Title": "x", "OwnerUserId": "u1" } }
            ] }
            """));

        result.StatusCode.Should().Be(207, Body(result).GetRawText());
        var body = Body(result);
        Statuses(body).Should().Equal("FAILED");
        Result(body, 0).GetProperty("httpStatus").GetInt32().Should().Be(400);
        Result(body, 0).GetProperty("errorCode").GetString().Should().Be("VALIDATION_ERROR");
        ShouldBeOwnerFieldError(Result(body, 0).GetProperty("fieldErrors"), SetOwnerRefused);
        (await StoredAsync("e-1")).Should().BeNull();
    }

    [Fact]
    public async Task UncoveredCustom_UpdateSendingTheStoredValueBack_Ok_B4()
    {
        var service = await ServiceAsync(LockInTenant.WithUncoveredCustomField);

        var result = await service.RunAsync(Request(user: "u1"), Json("""
            { "atomic": false, "operations": [
                { "op": "update", "schema": "Product", "where": { "ItemId": { "eq": "p1" } }, "input": { "OwnerUserId": "u1", "Title": "Alpha 2" } }
            ] }
            """));

        result.StatusCode.Should().Be(200, Body(result).GetRawText());
        Statuses(Body(result)).Should().Equal("OK");
        var stored = (await StoredAsync("p1"))!;
        stored["Title"].AsString.Should().Be("Alpha 2");
        stored["OwnerUserId"].AsString.Should().Be("u1");
    }

    [Fact]
    public async Task UncoveredCustom_UpdateWithAClientNull_Ok_TheFieldKept_B5()
    {
        var service = await ServiceAsync(LockInTenant.WithUncoveredCustomField);

        var result = await service.RunAsync(Request(user: "u1"), Json("""
            { "atomic": false, "operations": [
                { "op": "update", "schema": "Product", "where": { "ItemId": { "eq": "p1" } }, "input": { "OwnerUserId": null, "Title": "x" } }
            ] }
            """));

        result.StatusCode.Should().Be(200, Body(result).GetRawText());
        Statuses(Body(result)).Should().Equal("OK");
        var stored = (await StoredAsync("p1"))!;
        stored["Title"].AsString.Should().Be("x");
        stored["OwnerUserId"].AsString.Should().Be("u1");
    }
}
