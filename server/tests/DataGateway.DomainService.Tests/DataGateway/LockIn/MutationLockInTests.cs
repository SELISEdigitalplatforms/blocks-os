using System.Text.Json.Nodes;
using DataGateway.DomainService.Tests.Infrastructure;
using FluentAssertions;

namespace DataGateway.DomainService.Tests.LockIn;

/// <summary>
/// Characterisation of the gateway's GraphQL mutations: each case runs one mutation as one caller through the real code
/// path and compares the response, the data afterwards, the published events and the request-log summary with a golden
/// file. The files record today's behaviour, right or wrong, so a refactor can prove it changed nothing.
/// </summary>
[Collection("Mongo")]
public partial class MutationLockInTests
{
    private const string Single = "acknowledged itemId totalImpactedData message";
    private const string Bulk = "acknowledged itemIds totalImpactedData message";

    private const string InsertInput = """{ ItemId: "p9", Title: "Lamp", Price: 5, Status: Live, Address: { City: "Oslo" }, Tags: ["a"] }""";

    private readonly MongoFixture _fixture;

    public MutationLockInTests(MongoFixture fixture) => _fixture = fixture;

    private async Task RunAsync(string caseName, string document, LockInCaller caller, LockInTenant? tenant = null)
    {
        await using var harness = await GatewayLockInHarness.CreateAsync(_fixture, tenant ?? LockInTenant.Standard);

        var result = await harness.ExecuteAsync(document, caller);

        GoldenFile.Match(caseName, result.ToGoldenJson());
    }

    private static string Insert(string input) => $"mutation {{ insertProduct(input: {input}) {{ {Single} }} }}";

    [Fact]
    public Task InsertAllowed() => RunAsync("insert-allowed", Insert(InsertInput), LockInCaller.User("u1"));

    [Fact]
    public Task InsertAnonymous() => RunAsync("insert-anonymous", Insert(InsertInput), LockInCaller.Anonymous);

    [Fact]
    public Task InsertValidation() => RunAsync("insert-validation", Insert("""{ ItemId: "p9", Title: "" }"""), LockInCaller.User("u1"));

    [Fact]
    public Task InsertUnique() => RunAsync("insert-unique", Insert("""{ ItemId: "p9", Title: "Alpha" }"""), LockInCaller.User("u1"));

    [Fact]
    public Task InsertInvalidGeoJson() => RunAsync("insert-invalid-geojson",
        Insert("""{ ItemId: "p9", Title: "Lamp", Location: { type: "Point" } }"""), LockInCaller.User("u1"));

    [Fact]
    public Task InsertClsRefused() => RunAsync("insert-cls-refused",
        Insert("""{ ItemId: "p9", Title: "Lamp", Price: 5, Status: Live, Address: { City: "Oslo" }, Tags: ["a"], Secret: "x" }"""), LockInCaller.User("u1"));

    [Fact]
    public Task UpdateClsRefused() => RunAsync("update-cls-refused", $$"""
        mutation { updateProduct(where: { ItemId: { eq: "p1" } }, input: { Secret: "x" }) { {{Single}} } }
        """, LockInCaller.User("u1"));

    [Fact]
    public Task InsertManyAllowed() => RunAsync("insertMany-allowed", $$"""
        mutation { insertManyProduct(input: [{ ItemId: "p7", Title: "Lamp" }, { ItemId: "p8", Title: "Desk" }]) { {{Bulk}} } }
        """, LockInCaller.User("u1"));

    [Fact]
    public Task InsertManyOneInvalid() => RunAsync("insertMany-one-invalid", $$"""
        mutation { insertManyProduct(input: [{ ItemId: "p7", Title: "Lamp" }, { ItemId: "p8", Title: "" }]) { {{Bulk}} } }
        """, LockInCaller.User("u1"));

    [Fact]
    public Task UpdateAllowed() => RunAsync("update-allowed", $$"""
        mutation { updateProduct(where: { ItemId: { eq: "p1" } }, input: { Price: 9 }) { {{Single}} } }
        """, LockInCaller.User("u1"));

    [Fact]
    public Task UpdateLegacyFilter() => RunAsync("update-legacy-filter", $$"""
        mutation { updateProduct(filter: "{\"_id\":\"p1\"}", input: { Price: 9 }) { {{Single}} } }
        """, LockInCaller.User("u1"));

    [Fact]
    public Task UpdateNotFound() => RunAsync("update-not-found", $$"""
        mutation { updateProduct(where: { ItemId: { eq: "nope" } }, input: { Price: 9 }) { {{Single}} } }
        """, LockInCaller.User("u1"));

    [Fact]
    public Task UpdateRlsHidden() => RunAsync("update-rls-hidden", $$"""
        mutation { updateProduct(where: { ItemId: { eq: "p2" } }, input: { Price: 9 }) { {{Single}} } }
        """, LockInCaller.User("u1"));

    [Fact]
    public Task UpdateUnique() => RunAsync("update-unique", $$"""
        mutation { updateProduct(where: { ItemId: { eq: "p1" } }, input: { Title: "Charlie" }) { {{Single}} } }
        """, LockInCaller.User("u1"));

    [Fact]
    public Task UpdateManyAllowed() => RunAsync("updateMany-allowed", $$"""
        mutation { updateManyProduct(where: { Status: { eq: Draft } }, input: { Stock: 1 }) { {{Single}} } }
        """, LockInCaller.User("u1", "admin"));

    [Fact]
    public Task UpdateManyNone() => RunAsync("updateMany-none", $$"""
        mutation { updateManyProduct(where: { ItemId: { eq: "nope" } }, input: { Stock: 1 }) { {{Single}} } }
        """, LockInCaller.User("u1", "admin"));

    [Fact]
    public Task DeleteSoft() => RunAsync("delete-soft", $$"""
        mutation { deleteProduct(where: { ItemId: { eq: "p1" } }, input: { isHardDelete: false }) { {{Single}} } }
        """, LockInCaller.User("u1"), LockInTenant.WithAuditLog);

    [Fact]
    public Task DeleteHard() => RunAsync("delete-hard", $$"""
        mutation { deleteProduct(where: { ItemId: { eq: "p1" } }, input: { isHardDelete: true }) { {{Single}} } }
        """, LockInCaller.User("u1"), LockInTenant.WithAuditLog);

    [Fact]
    public Task DeleteNotFound() => RunAsync("delete-not-found", $$"""
        mutation { deleteProduct(where: { ItemId: { eq: "nope" } }, input: { isHardDelete: true }) { {{Single}} } }
        """, LockInCaller.User("u1"), LockInTenant.WithAuditLog);

    [Fact]
    public Task DeleteManyRlsScoped() => RunAsync("deleteMany-rls-scoped", $$"""
        mutation { deleteManyProduct(where: { Status: { eq: Draft } }, input: { isHardDelete: true }) { {{Single}} } }
        """, LockInCaller.User("u1"), LockInTenant.WithAuditLog);

    [Fact]
    public Task DeleteManyAndWhere() => RunAsync("deleteMany-and-where", $$"""
        mutation { deleteManyProduct(where: { and: [{ Status: { eq: Draft } }, { Owner: { eq: "u1" } }] }, input: { isHardDelete: true }) { {{Single}} } }
        """, LockInCaller.User("u1", "admin"), LockInTenant.WithAuditLog);

    [Fact]
    public Task DeleteManySoft() => RunAsync("deleteMany-soft", $$"""
        mutation { deleteManyProduct(where: { Status: { eq: Draft } }, input: { isHardDelete: false }) { {{Single}} } }
        """, LockInCaller.User("u1"), LockInTenant.WithAuditLog);

    // ---- column rules on a mutation's where (spec #311: value per row) and legacy filter (spec #270) ----

    /// <summary>
    /// Runs a mutation that must be refused: one FORBIDDEN error with <paramref name="message"/>, the root field null,
    /// the data (archive included) as seeded and no event; then compares the golden file.
    /// </summary>
    private async Task RefusedAsync(string caseName, string document, LockInCaller caller, string message)
    {
        await using var harness = await GatewayLockInHarness.CreateAsync(_fixture, LockInTenant.WithAuditLog);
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
    }

    /// <summary>
    /// Runs a mutation whose where matches no row the caller may change on the values they see: the not-found answer,
    /// no error, the data (archive included) as seeded and no event; then compares the golden file.
    /// </summary>
    private async Task NotFoundAsync(string caseName, string document, LockInCaller caller)
    {
        await using var harness = await GatewayLockInHarness.CreateAsync(_fixture, LockInTenant.WithAuditLog);
        var seeded = (await harness.ExecuteAsync("{ __typename }", LockInCaller.Anonymous)).MongoAfterJson;

        var result = await harness.ExecuteAsync(document, caller);

        var response = JsonNode.Parse(result.ResponseJson)!;
        response["errors"].Should().BeNull("the gateway answered {0}", result.ResponseJson);
        var answer = response["data"]!.AsObject().Single().Value!;
        answer["acknowledged"]!.GetValue<bool>().Should().BeFalse();
        answer["totalImpactedData"]!.GetValue<int>().Should().Be(0);
        result.MongoAfterJson.Should().Be(seeded);
        JsonNode.Parse(result.EventsJson)!.AsArray().Should().BeEmpty();
        GoldenFile.Match(caseName, result.ToGoldenJson());
    }

    /// <summary>G5 (spec #311 E9, H9): Secret is hidden from u1, so it counts as null and selects nothing to update.</summary>
    [Fact]
    public Task UpdateManyWhereOnMaskedField() => NotFoundAsync("updateMany-where-on-masked-field", $$"""
        mutation { updateManyProduct(where: { Secret: { eq: "s-one" } }, input: { Stock: 1 }) { {{Single}} } }
        """, LockInCaller.User("u1"));

    /// <summary>G5 (spec #311 H9): soft delete, so a row selected by its hidden value would write archive rows.</summary>
    [Fact]
    public Task DeleteManyWhereOnMaskedField() => NotFoundAsync("deleteMany-where-on-masked-field", $$"""
        mutation { deleteManyProduct(where: { Secret: { startsWith: "s-" } }, input: { isHardDelete: false }) { {{Single}} } }
        """, LockInCaller.User("u1"));

    /// <summary>G5 (spec #311 H9): u1 owns p1, but its Secret is hidden from them.</summary>
    [Fact]
    public Task UpdateWhereOnMaskedField() => NotFoundAsync("update-where-on-masked-field", $$"""
        mutation { updateProduct(where: { ItemId: { eq: "p1" }, Secret: { eq: "s-one" } }, input: { Price: 9 }) { {{Single}} } }
        """, LockInCaller.User("u1"));

    /// <summary>G5 (spec #311 E10, H9): the admin reads Secret on every row (fast path), so p1 is soft-deleted.</summary>
    [Fact]
    public async Task DeleteWhereOnMaskedField()
    {
        await using var harness = await GatewayLockInHarness.CreateAsync(_fixture, LockInTenant.WithAuditLog);

        var result = await harness.ExecuteAsync($$"""
            mutation { deleteProduct(where: { Secret: { eq: "s-one" } }, input: { isHardDelete: false }) { {{Single}} } }
            """, LockInCaller.User("u1", "admin"));

        var response = JsonNode.Parse(result.ResponseJson)!;
        response["errors"].Should().BeNull("the gateway answered {0}", result.ResponseJson);
        var answer = response["data"]!["deleteProduct"]!;
        answer["acknowledged"]!.GetValue<bool>().Should().BeTrue();
        answer["itemId"]!.GetValue<string>().Should().Be("p1");
        GoldenFile.Match("delete-where-on-masked-field", result.ToGoldenJson());
    }

    /// <summary>C6: a legacy filter that is not by id is refused on Product, which protects Secret.</summary>
    [Fact]
    public Task UpdateLegacyOperatorFilter() => RefusedAsync("update-legacy-operator-filter", $$$"""
        mutation { updateProduct(filter: "{\"ItemId\":{\"$eq\":\"p1\"}}", input: { Price: 9 }) { {{{Single}}} } }
        """, LockInCaller.User("u1"),
        "Argument 'filter' cannot be used on this entity: a column access rule protects some of its fields. Use 'where' and 'order' instead.");

    /// <summary>G6 (H7): the client SDK's by-id filter updates as before.</summary>
    [Fact]
    public Task UpdateLegacyItemIdFilter() => RunAsync("update-legacy-itemid-filter", $$"""
        mutation { updateProduct(filter: "{\"ItemId\":\"p1\"}", input: { Price: 9 }) { {{Single}} } }
        """, LockInCaller.User("u1"));
}
