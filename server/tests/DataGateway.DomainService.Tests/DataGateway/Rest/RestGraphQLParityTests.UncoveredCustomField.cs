using System.Text.Json.Nodes;
using DataGateway.DomainService.Tests.LockIn;
using DataGateway.Rest.Errors;
using FluentAssertions;

namespace DataGateway.DomainService.Tests.Rest;

// #271 (P1-P8): a field whose own Create/Edit level is Custom and that no column policy covers (Product's OwnerUserId
// in the WithUncoveredCustomField tenants) is refused alike over GraphQL and REST, with the same field errors and the
// same data left behind; a client's null is ignored alike.
public partial class RestGraphQLParityTests
{
    private const string SetOwnerRefused = "You don't have permission to set OwnerUserId on this record.";
    private const string ChangeOwnerRefused = "You don't have permission to change OwnerUserId on this record.";

    /// <summary>Refused alike as a column-access field error on OwnerUserId, REST with exactly <paramref name="messages"/>, and nothing written on either.</summary>
    private static void ShouldRefuseOwnerAlike(LockInResult graphQl, RestOutcome rest, params string[] messages)
    {
        ShouldRefuseAlike(graphQl, rest, 400, "VALIDATION_ERROR");
        ShouldHaveSameFieldErrors(graphQl, rest, [.. messages.Select(_ => ("OwnerUserId", "ColumnAccess"))]);
        ((GatewayProblem)rest.Result.Body!).Errors!.Select(e => e.Message).Should().BeEquivalentTo(messages);
        JsonNode.Parse(graphQl.ResponseJson)!["errors"]![0]!["extensions"]!["validationErrors"]!.AsArray()
            .Select(e => e!.GetValue<string>()).Should().AllSatisfy(e => messages.Should().Contain(m => e.Contains(m)));
        ShouldLeaveSameData(graphQl, rest);
    }

    [Fact]
    public async Task UncoveredCustom_Insert_RefusedAlike_P1()
    {
        var (graphQl, rest) = await BothAsync(() => LockInTenant.WithUncoveredCustomField, $$"""
            mutation { insertProduct(input: { ItemId: "p9", Title: "Lamp", OwnerUserId: "u1" }) { {{Single}} } }
            """, Owner,
            service => service.InsertAsync(Request("POST", "/api/gateway/Product", Owner), "Product",
                Json("""{ "ItemId": "p9", "Title": "Lamp", "OwnerUserId": "u1" }""")));

        ShouldRefuseOwnerAlike(graphQl, rest, SetOwnerRefused);
    }

    [Fact]
    public async Task UncoveredCustom_InsertMany_OneItem_RefusedAlike_NothingStored_P2()
    {
        var (graphQl, rest) = await BothAsync(() => LockInTenant.WithUncoveredCustomField, $$"""
            mutation { insertManyProduct(input: [{ ItemId: "p7", Title: "Lamp" }, { ItemId: "p8", Title: "Desk", OwnerUserId: "u1" }]) { {{Bulk}} } }
            """, Owner,
            service => service.InsertManyAsync(Request("POST", "/api/gateway/Product:insertMany", Owner), "Product",
                Json("""[{ "ItemId": "p7", "Title": "Lamp" }, { "ItemId": "p8", "Title": "Desk", "OwnerUserId": "u1" }]""")));

        ShouldRefuseOwnerAlike(graphQl, rest, "Item 1: " + SetOwnerRefused);
        ProductIds(rest.MongoAfter).Should().Equal("p1", "p2", "p3");
    }

    [Fact]
    public async Task UncoveredCustom_Update_RefusedAlike_P3()
    {
        var (graphQl, rest) = await BothAsync(() => LockInTenant.WithUncoveredCustomField, $$"""
            mutation { updateProduct(where: { ItemId: { eq: "p1" } }, input: { OwnerUserId: "u2" }) { {{Single}} } }
            """, Owner,
            service => service.UpdateAsync(Request("PATCH", "/api/gateway/Product/p1", Owner), "Product", "p1", Json("""{ "OwnerUserId": "u2" }""")));

        ShouldRefuseOwnerAlike(graphQl, rest, ChangeOwnerRefused);
    }

    [Fact]
    public async Task UncoveredCustom_UpdateMany_RefusedPerRecordAlike_P4()
    {
        var (graphQl, rest) = await BothAsync(() => LockInTenant.WithUncoveredCustomField, $$"""
            mutation { updateManyProduct(where: { Owner: { eq: "u1" } }, input: { OwnerUserId: "u2" }) { {{Single}} } }
            """, Owner,
            service => service.UpdateManyAsync(Request("POST", "/api/gateway/Product:updateMany", Owner), "Product",
                Json("""{ "where": { "Owner": { "eq": "u1" } }, "input": { "OwnerUserId": "u2" } }""")));

        ShouldRefuseOwnerAlike(graphQl, rest, "Record p1: " + ChangeOwnerRefused, "Record p3: " + ChangeOwnerRefused);
    }

    [Fact]
    public async Task UncoveredCustom_UpsertOfANewRecord_RefusedAsAnInsert_P5()
    {
        var (graphQl, rest) = await BothAsync(() => LockInTenant.WithUncoveredCustomField, $$"""
            mutation { insertProduct(input: { ItemId: "p9", Title: "Lamp", OwnerUserId: "u1" }) { {{Single}} } }
            """, Owner,
            service => service.UpsertAsync(Request("PUT", "/api/gateway/Product/p9", Owner), "Product", "p9",
                Json("""{ "Title": "Lamp", "OwnerUserId": "u1" }""")));

        ShouldRefuseOwnerAlike(graphQl, rest, SetOwnerRefused);
    }

    [Fact]
    public async Task UncoveredCustom_UpsertOfAnExistingRecord_RefusedAsAnUpdate_P6()
    {
        var (graphQl, rest) = await BothAsync(() => LockInTenant.WithUncoveredCustomField, $$"""
            mutation { updateProduct(where: { ItemId: { eq: "p1" } }, input: { OwnerUserId: "u2" }) { {{Single}} } }
            """, Owner,
            service => service.UpsertAsync(Request("PUT", "/api/gateway/Product/p1", Owner), "Product", "p1", Json("""{ "OwnerUserId": "u2" }""")));

        ShouldRefuseOwnerAlike(graphQl, rest, ChangeOwnerRefused);
    }

    [Fact]
    public async Task UncoveredCustom_Anonymous_Update_RefusedAlike_P7()
    {
        var (graphQl, rest) = await BothAsync(() => LockInTenant.WithUncoveredCustomFieldPublic, $$"""
            mutation { updateProduct(where: { ItemId: { eq: "p1" } }, input: { OwnerUserId: "u2" }) { {{Single}} } }
            """, LockInCaller.Anonymous,
            service => service.UpdateAsync(Request("PATCH", "/api/gateway/Product/p1", LockInCaller.Anonymous), "Product", "p1",
                Json("""{ "OwnerUserId": "u2" }""")));

        ShouldRefuseOwnerAlike(graphQl, rest, ChangeOwnerRefused);
    }

    [Fact]
    public async Task UncoveredCustom_ClientNull_IgnoredAlike_OtherFieldsApplied_P8()
    {
        var (graphQl, rest) = await BothAsync(() => LockInTenant.WithUncoveredCustomField, $$"""
            mutation { updateProduct(where: { ItemId: { eq: "p1" } }, input: { OwnerUserId: null, Title: "x" }) { {{Single}} } }
            """, Owner,
            service => service.UpdateAsync(Request("PATCH", "/api/gateway/Product/p1", Owner), "Product", "p1",
                Json("""{ "OwnerUserId": null, "Title": "x" }""")));

        rest.Result.StatusCode.Should().Be(200);
        ShouldMatchItemResult(graphQl, "updateProduct", rest);
        ShouldLeaveSameData(graphQl, rest);
        var p1 = JsonNode.Parse(rest.MongoAfter)!["Products"]!.AsArray().Single(r => r!["_id"]!.GetValue<string>() == "p1")!;
        p1["Title"]!.GetValue<string>().Should().Be("x");
        p1["OwnerUserId"]!.GetValue<string>().Should().Be("u1");
    }
}
