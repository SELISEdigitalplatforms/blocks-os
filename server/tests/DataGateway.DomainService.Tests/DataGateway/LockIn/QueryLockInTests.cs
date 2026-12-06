using System.Text.Json.Nodes;
using DataGateway.DomainService.Tests.Infrastructure;
using FluentAssertions;

namespace DataGateway.DomainService.Tests.LockIn;

/// <summary>
/// Characterisation of the gateway's GraphQL queries: each case runs one document as one caller through the real code
/// path and compares the response, the data afterwards, the published events and the request-log summary with a golden
/// file. The files record today's behaviour, right or wrong, so a refactor can prove it changed nothing.
/// </summary>
[Collection("Mongo")]
public class QueryLockInTests
{
    private readonly MongoFixture _fixture;

    public QueryLockInTests(MongoFixture fixture) => _fixture = fixture;

    private async Task RunAsync(string caseName, string document, LockInCaller caller, LockInTenant? tenant = null)
    {
        await using var harness = await GatewayLockInHarness.CreateAsync(_fixture, tenant ?? LockInTenant.Standard);

        var result = await harness.ExecuteAsync(document, caller);

        GoldenFile.Match(caseName, result.ToGoldenJson());
    }

    [Fact]
    public Task GetAllowed() => RunAsync("get-allowed", """
        { getProducts(where: { Status: { eq: Live } }, order: [{ field: "Title", direction: DESC }], paging: { pageNo: 1, pageSize: 2 }) {
            items { ItemId Title Address { City } } pageNo pageSize } }
        """, LockInCaller.User("u1", "admin"));

    [Fact]
    public Task GetPublicAnonymous() => RunAsync("get-public-anonymous", "{ getNotes { items { Text } } }", LockInCaller.Anonymous);

    [Fact]
    public Task GetDeniedAnonymous() => RunAsync("get-denied-anonymous", "{ getProducts { items { Title } } }", LockInCaller.Anonymous);

    [Fact]
    public Task GetRlsHidesRows() => RunAsync("get-rls-hides-rows", "{ getProducts { items { ItemId } } }", LockInCaller.User("u1"));

    [Fact]
    public Task GetClsMasksField() => RunAsync("get-cls-masks-field", "{ getProducts { items { ItemId Secret } } }", LockInCaller.User("u1"));

    [Fact]
    public Task GetTotalOnly() => RunAsync("get-total-only", "{ getProducts { totalCount } }", LockInCaller.User("u1", "admin"));

    [Fact]
    public Task GetAndWhere() => RunAsync("get-and-where", """
        { getProducts(where: { and: [{ Status: { eq: Live } }, { Owner: { eq: "u1" } }] }) { items { ItemId } } }
        """, LockInCaller.User("u1", "admin"));

    // Address is not filterable in the generated SDL (ProductFilterInput has no Address field), so the second branch of the or
    // filters on Title instead of a nested city.
    [Fact]
    public Task GetNestedAndOr() => RunAsync("get-nested-and-or", """
        { getProducts(where: { or: [{ and: [{ Status: { eq: Live } }, { Stock: { gte: 0 } }] }, { Title: { eq: "Bravo" } }] }) { items { ItemId } } }
        """, LockInCaller.User("u1", "admin"));

    [Fact]
    public Task GetUnknownSortField() => RunAsync("get-unknown-sort-field", """
        { getProducts(order: [{ field: "Nope" }]) { items { ItemId } } }
        """, LockInCaller.User("u1", "admin"));

    [Fact]
    public Task GetGeoNear() => RunAsync("get-geo-near", """
        { getProducts(where: { Location: { near: { geometry: { type: "Point", coordinates: [8.5417, 47.3769] }, maxDistanceMeters: 5000 } } }) {
            items { ItemId } } }
        """, LockInCaller.User("u1", "admin"));

    [Fact]
    public Task GetClsAdminSeesField() => RunAsync("get-cls-admin-sees-field", "{ getProducts { items { ItemId Secret } } }", LockInCaller.User("u1", "admin"));

    // Today a DTO field that inherits its read level from a Custom-read entity returns null nested fields for everyone,
    // admin included. Locked in as it is; the Address field of the standard tenant is Public so the other cases avoid it.
    [Fact]
    public Task GetDtoInheritsCustomRead() => RunAsync("get-dto-inherits-custom-read", """
        { getProducts(where: { ItemId: { eq: "p1" } }) { items { ItemId Billing { City Zip } } } }
        """, LockInCaller.User("u1", "admin"), LockInTenant.WithInheritedDtoField);

    // ---- column rules on where / order and the legacy arguments (spec #270) ----

    private const string SecretRefusal = "Field 'Secret' cannot be used in 'where' or 'order': a column access rule protects it.";

    private static string ArgumentRefusal(string argument) =>
        $"Argument '{argument}' cannot be used on this entity: a column access rule protects some of its fields. Use 'where' and 'order' instead.";

    /// <summary>
    /// Runs a document that must be refused: one FORBIDDEN error with <paramref name="message"/>, the root field null,
    /// no data change and no event; then compares the golden file. Returns the response for further checks.
    /// </summary>
    private async Task<JsonNode> RefusedAsync(string caseName, string document, LockInCaller caller, string message, LockInTenant? tenant = null)
    {
        await using var harness = await GatewayLockInHarness.CreateAsync(_fixture, tenant ?? LockInTenant.Standard);
        var seeded = (await harness.ExecuteAsync("{ __typename }", LockInCaller.Anonymous)).MongoAfterJson;

        var result = await harness.ExecuteAsync(document, caller);

        var response = JsonNode.Parse(result.ResponseJson)!;
        response["errors"].Should().NotBeNull("the gateway answered {0}", result.ResponseJson);
        response["errors"]!.AsArray().Should().ContainSingle();
        response["errors"]![0]!["extensions"]!["code"]!.GetValue<string>().Should().Be("FORBIDDEN");
        response["errors"]![0]!["message"]!.GetValue<string>().Should().Be(message);
        var data = response["data"]!.AsObject();
        data.Count.Should().Be(1);
        data.Single().Value.Should().BeNull();
        result.MongoAfterJson.Should().Be(seeded);
        JsonNode.Parse(result.EventsJson)!.AsArray().Should().BeEmpty();
        GoldenFile.Match(caseName, result.ToGoldenJson());
        return response;
    }

    /// <summary>G1 (H1).</summary>
    [Fact]
    public Task GetWhereOnMaskedField() => RefusedAsync("get-where-on-masked-field", """
        { getProducts(where: { Secret: { eq: "s-one" } }) { items { ItemId Secret } } }
        """, LockInCaller.User("u1"), SecretRefusal);

    /// <summary>G2 (H2, C4): refused for the admin too, whom the column rule lets read Secret.</summary>
    [Fact]
    public Task GetOrderOnMaskedFieldAdmin() => RefusedAsync("get-order-on-masked-field-admin", """
        { getProducts(where: { Price: { gte: 10 } }, order: [{ field: "Secret" }]) { items { ItemId } } }
        """, LockInCaller.User("u1", "admin"), SecretRefusal);

    /// <summary>G3 (C1, C3): no totalCount for a refused list.</summary>
    [Fact]
    public async Task GetStartsWithOnMaskedFieldWithTotal()
    {
        var response = await RefusedAsync("get-startswith-masked-total", """
            { getProducts(where: { Secret: { startsWith: "s-" } }) { items { ItemId } totalCount totalPages hasNextPage } }
            """, LockInCaller.User("u1"), SecretRefusal);

        response.ToJsonString().Should().NotContain("totalCount");
    }

    /// <summary>G4 (C2): a matching and a non-matching probe give the same response.</summary>
    [Fact]
    public async Task GetProbeOnMaskedField_SameResponseWhateverTheValue()
    {
        await using var harness = await GatewayLockInHarness.CreateAsync(_fixture, LockInTenant.Standard);

        var matching = await harness.ExecuteAsync("""
            { getProducts(where: { ItemId: { eq: "p1" }, Secret: { startsWith: "s-o" } }) { items { ItemId } totalCount } }
            """, LockInCaller.User("u1"));
        var notMatching = await harness.ExecuteAsync("""
            { getProducts(where: { ItemId: { eq: "p1" }, Secret: { startsWith: "zz" } }) { items { ItemId } totalCount } }
            """, LockInCaller.User("u1"));

        matching.ResponseJson.Should().Contain("FORBIDDEN");
        notMatching.ResponseJson.Should().Be(matching.ResponseJson);
    }

    /// <summary>Changed by spec #270 (rule 13, D8 (a)): Product protects Secret, so the legacy filter is refused for the admin.</summary>
    [Fact]
    public Task GetLegacyFilter() => RefusedAsync("get-legacy-filter", """
        { getProducts(input: { filter: "{\"Status\":\"Live\"}", sort: "{\"Title\":1}", pageNo: 1, pageSize: 10 }) { items { ItemId } } }
        """, LockInCaller.User("u1", "admin"), ArgumentRefusal("input.filter"));

    /// <summary>Changed by spec #270 (rule 13, D8): refused although the typed where would win.</summary>
    [Fact]
    public Task GetLegacyAndTyped() => RefusedAsync("get-legacy-and-typed", """
        { getProducts(input: { filter: "{\"Status\":\"Draft\"}" }, where: { Status: { eq: Live } }) { items { ItemId } } }
        """, LockInCaller.User("u1", "admin"), ArgumentRefusal("input.filter"));

    /// <summary>H7: the by-id legacy filter reads as before.</summary>
    [Fact]
    public Task GetLegacyByIdFilter() => RunAsync("get-legacy-by-id", """
        { getProducts(input: { filter: "{\"ItemId\":\"p1\"}" }) { items { ItemId Title } } }
        """, LockInCaller.User("u1"));

    /// <summary>G7 (H3): a protected field inside a filterable DTO, named Dto.Field.</summary>
    [Fact]
    public Task GetWhereInsideDtoOnProtectedField() => RefusedAsync("get-where-dto-protected-field", """
        { getProducts(where: { Billing: { Zip: { eq: "3000" } } }) { items { ItemId } } }
        """, LockInCaller.User("u1", "admin"),
        "Field 'Billing.Zip' cannot be used in 'where' or 'order': a column access rule protects it.",
        LockInTenant.WithProtectedDtoField);

    /// <summary>H5: the unprotected sibling inside that DTO filters as before.</summary>
    [Fact]
    public Task GetWhereInsideDtoOnUnprotectedField() => RunAsync("get-where-dto-unprotected-field", """
        { getProducts(where: { Billing: { City: { eq: "Bern" } } }) { items { ItemId } totalCount } }
        """, LockInCaller.User("u1", "admin"), LockInTenant.WithProtectedDtoField);
}
