using System.Text.Json.Nodes;
using Blocks.Genesis.DataAccess;
using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.DataAccess.Lookups;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Conversion;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Tests.Infrastructure;
using DataGateway.DomainService.Tests.LockIn;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using static DataGateway.DomainService.Tests.TestSupport;
using SortDirection = DataGateway.DomainService.Models.SortDirection;

namespace DataGateway.DomainService.Tests.Gateway;

/// <summary>
/// Spec #312: an <c>order</c> on a column-protected field off the fast path sorts on a computed key, the value where
/// the caller may read the field on the row and null elsewhere, exactly as the masked response shows it (309-D2,
/// 309-D9). The story's examples S1-S10 end to end through GraphQL on the lock-in tenants (H1-H7, C1, C5, C6), and the
/// key against the masker and the visibility filter for every rule kind (H9, H10, C2).
/// </summary>
[Collection("Mongo")]
public class ColumnRuleSortParityTests
{
    private readonly MongoFixture _fixture;

    public ColumnRuleSortParityTests(MongoFixture fixture) => _fixture = fixture;

    private static readonly LockInCaller U1 = LockInCaller.User("u1");
    private static readonly LockInCaller Admin = LockInCaller.User("u1", "admin");

    // ---- S1-S10 through GraphQL ----

    private static string Query(string order, string paging = "", string select = "ItemId Secret") =>
        $$"""{ getProducts(order: {{order}}{{paging}}) { items { {{select}} } totalCount } }""";

    private async Task<(LockInResult Result, JsonNode List)> RunAsync(LockInTenant tenant, LockInCaller caller, string document)
    {
        await using var harness = await GatewayLockInHarness.CreateAsync(_fixture, tenant);
        var result = await harness.ExecuteAsync(document, caller);
        var response = JsonNode.Parse(result.ResponseJson)!;
        response["errors"].Should().BeNull(result.ResponseJson);
        return (result, response["data"]!["getProducts"]!);
    }

    private static List<string> Ids(JsonNode list) =>
        list["items"]!.AsArray().Select(item => item!["ItemId"]!.GetValue<string>()).ToList();

    private static BsonDocument MongoQuery(LockInResult result) =>
        BsonDocument.Parse(JsonNode.Parse(result.OperationTagsJson)!["MongoQuery"]!.GetValue<string>());

    public static TheoryData<string, string, bool, string, string[]> Examples => new()
    {
        // case, tenant, admin, order, expected ids
        { "S1", "live", false, """[{ field: "Secret" }]""", ["p1", "p3"] },
        { "S2", "live", false, """[{ field: "Secret", direction: DESC }]""", ["p3", "p1"] },
        { "S3", "owner", true, """[{ field: "Secret" }]""", ["p2", "p1", "p3"] },
        { "S4", "owner", true, """[{ field: "Secret", direction: DESC }]""", ["p3", "p1", "p2"] },
        { "S5", "deny", true, """[{ field: "Secret" }]""", ["p1", "p2", "p3"] },
        { "S6", "standard", false, """[{ field: "Secret" }]""", ["p1", "p3"] },
        { "S6-desc", "standard", false, """[{ field: "Secret", direction: DESC }]""", ["p1", "p3"] },
        { "S7", "owner", true, """[{ field: "Status" }, { field: "Secret", direction: DESC }]""", ["p1", "p2", "p3"] },
    };

    private static LockInTenant Tenant(string name) => name switch
    {
        "live" => LockInTenant.WithLiveScopedSecret,
        "owner" => LockInTenant.WithOwnerScopedSecret,
        "deny" => LockInTenant.WithDraftDenySecret,
        _ => LockInTenant.Standard,
    };

    /// <summary>H1-H5: hidden rows sort as null (first ascending, last descending); ties go by id; items in sequence.</summary>
    [Theory]
    [MemberData(nameof(Examples))]
    public async Task Examples_SortAsTheMaskedResponseShows(string example, string tenant, bool admin, string order, string[] expected)
    {
        var (result, list) = await RunAsync(Tenant(tenant), admin ? Admin : U1, Query(order));

        Ids(list).Should().Equal(expected, example);
        list["totalCount"]!.GetValue<int>().Should().Be(expected.Length);
        MongoQuery(result)["aggregate"].AsBoolean.Should().BeTrue();
        result.ResponseJson.Should().NotContain("__sk");
    }

    /// <summary>
    /// H10 on the examples: the order is the order of the values the response itself shows (null first). Not for S5:
    /// the masker ignores <c>IsAllowPolicy</c> and still shows the values the deny rule hides from the sort (309-D4).
    /// </summary>
    [Theory]
    [MemberData(nameof(Examples))]
    public async Task Examples_OrderFollowsTheShownValues(string example, string tenant, bool admin, string order, string[] expected)
    {
        if (tenant == "deny")
            return;

        var (_, list) = await RunAsync(Tenant(tenant), admin ? Admin : U1, Query(order, select: "ItemId Secret Status"));

        var shown = list["items"]!.AsArray()
            .Select(item => (Id: item!["ItemId"]!.GetValue<string>(), Secret: item["Secret"]?.GetValue<string>(), Status: item["Status"]!.GetValue<string>()))
            .ToList();
        var descending = order.Contains("DESC", StringComparison.Ordinal);
        IEnumerable<(string Id, string? Secret, string Status)> sorted = example == "S7"
            ? shown.OrderBy(r => r.Status, StringComparer.Ordinal).ThenByDescending(r => r.Secret, StringComparer.Ordinal)
            : descending
                ? shown.OrderByDescending(r => r.Secret, StringComparer.Ordinal)
                : shown.OrderBy(r => r.Secret, StringComparer.Ordinal);
        // A string comparer puts null first; ties keep the id order the response has.
        shown.Select(r => r.Id).Should().Equal(sorted.Select(r => r.Id), example);
        shown.Select(r => r.Id).Should().Equal(expected);
    }

    /// <summary>
    /// C1: changing the stored value of every row the caller cannot read gives byte-identical responses (S1, S3, S5):
    /// no hidden value moves a row. The rows' positions are compared (ItemId only): for S5 the masker still shows a
    /// value a deny rule hides from the sort, because it ignores <c>IsAllowPolicy</c> (309-D4, a separate story).
    /// </summary>
    [Theory]
    [InlineData("live", false, "p1")]
    [InlineData("owner", true, "p2")]
    [InlineData("deny", true, "p1,p2")]
    [InlineData("standard", false, "p1,p3")]
    public async Task HiddenValues_NeverMoveARow(string tenant, bool admin, string hiddenIds)
    {
        var responses = new List<string>();
        foreach (var (low, high) in new[] { ("a-first", "z-last"), ("z-last", "a-first"), ("s-three", "s-three") })
        {
            var seeded = Tenant(tenant);
            var hidden = hiddenIds.Split(',');
            foreach (var row in seeded.Seed["Products"].Where(r => hidden.Contains(r["_id"].AsString)))
                row["Secret"] = row["_id"].AsString == hidden[0] ? low : high;

            foreach (var order in new[] { """[{ field: "Secret" }]""", """[{ field: "Secret", direction: DESC }]""" })
            {
                await using var harness = await GatewayLockInHarness.CreateAsync(_fixture, seeded);
                responses.Add(order + (await harness.ExecuteAsync(Query(order, paging: ", paging: { pageNo: 1, pageSize: 2 }", select: "ItemId"), admin ? Admin : U1)).ResponseJson);
            }
        }

        responses.Where((_, i) => i % 2 == 0).Should().AllBe(responses[0]);
        responses.Where((_, i) => i % 2 == 1).Should().AllBe(responses[1]);
        string.Join("", responses).Should().NotContain("a-first").And.NotContain("z-last").And.NotContain("__sk");
    }

    /// <summary>H6 (S10): pages of one row are disjoint and complete, and a page size above the cap reads the cap.</summary>
    [Fact]
    public async Task Paging_IsStable_AndClampedLikeFind()
    {
        var pages = new List<string>();
        for (var page = 1; page <= 4; page++)
        {
            var (_, list) = await RunAsync(LockInTenant.WithOwnerScopedSecret, Admin,
                Query("""[{ field: "Secret" }]""", paging: $", paging: {{ pageNo: {page}, pageSize: 1 }}"));
            pages.AddRange(Ids(list));
        }
        var (clampedResult, clamped) = await RunAsync(LockInTenant.WithOwnerScopedSecret, Admin,
            Query("""[{ field: "Secret" }]""", paging: ", paging: { pageNo: 1, pageSize: 5000 }"));

        pages.Should().Equal("p2", "p1", "p3");
        Ids(clamped).Should().Equal("p2", "p1", "p3");
        MongoQuery(clampedResult)["aggregate"].AsBoolean.Should().BeTrue();
        JsonNode.Parse(clampedResult.ResponseJson)!["data"]!["getProducts"]!["totalCount"]!.GetValue<int>().Should().Be(3);
    }

    /// <summary>
    /// H7, C5: with a where too, the filter is SPEC1's filter byte for byte (the first stage), and totalCount is the count
    /// of the same request without the order.
    /// </summary>
    [Fact]
    public async Task WhereAndOrder_SameFilterAndCountAsWithoutOrder()
    {
        const string Where = """{ Secret: { startsWith: "s-" }, Price: { gte: 10 } }""";
        var (withOrder, sorted) = await RunAsync(LockInTenant.WithOwnerScopedSecret, Admin,
            $$"""{ getProducts(where: {{Where}}, order: [{ field: "Secret", direction: DESC }]) { items { ItemId } totalCount } }""");
        var (withoutOrder, plain) = await RunAsync(LockInTenant.WithOwnerScopedSecret, Admin,
            $$"""{ getProducts(where: {{Where}}) { items { ItemId } totalCount } }""");

        MongoQuery(withOrder)["filter"].Should().Be(MongoQuery(withoutOrder)["filter"]);
        MongoQuery(withOrder)["aggregate"].AsBoolean.Should().BeTrue();
        MongoQuery(withoutOrder).Contains("aggregate").Should().BeFalse();
        Ids(sorted).Should().Equal("p3", "p1");
        sorted["totalCount"]!.GetValue<int>().Should().Be(plain["totalCount"]!.GetValue<int>()).And.Be(2);
    }

    /// <summary>H8 (S8, S9): the admin's token-only rule and u1's owner-only reach are the fast path: still a find.</summary>
    [Theory]
    [InlineData("standard", true, new[] { "p1", "p3", "p2" })]
    [InlineData("owner", false, new[] { "p1", "p3" })]
    public async Task FastPath_StaysAFind(string tenant, bool admin, string[] expected)
    {
        var (result, list) = await RunAsync(Tenant(tenant), admin ? Admin : U1, Query("""[{ field: "Secret" }]"""));

        Ids(list).Should().Equal(expected);
        var query = MongoQuery(result);
        query.Contains("aggregate").Should().BeFalse();
        query["sort"].Should().Be(new BsonDocument("Secret", 1));
    }

    /// <summary>The MongoQuery log of the aggregation keeps filter, projection and sort, and adds addFields and aggregate (A8).</summary>
    [Fact]
    public async Task MongoQueryLog_ShowsTheAggregation()
    {
        var (result, _) = await RunAsync(LockInTenant.WithLiveScopedSecret, U1, Query("""[{ field: "Title" }, { field: "Secret", direction: DESC }]"""));

        var query = MongoQuery(result);
        query.Names.Should().Equal("filter", "projection", "sort", "addFields", "aggregate");
        query["sort"].Should().Be(BsonDocument.Parse("""{ Title: 1, __sk1: -1, _id: 1 }"""));
        query["addFields"].AsBsonDocument.Names.Should().Equal("__sk1");
    }

    // ---- C6: the computed keys never reach the response, whatever the projection ----

    /// <summary>C6 and C4's cap through the real repository: inclusion, exclusion and empty projections.</summary>
    [Theory]
    [InlineData("""{ "_id": 1, "Title": 1 }""")]
    [InlineData("""{ "_id": 1 }""")]
    [InlineData("""{ "Secret": 0 }""")]
    [InlineData("""{ "_id": 0 }""")]
    [InlineData("{}")]
    [InlineData(null)]
    public async Task SortKeys_NeverReachTheRows(string? projectionJson)
    {
        var collection = _fixture.CreateDatabase().GetCollection<BsonDocument>("Rows");
        await collection.InsertManyAsync(Enumerable.Range(1, 5).Select(i => new BsonDocument { { "_id", $"r{i}" }, { "Title", $"t{i}" }, { "Secret", $"s{6 - i}" }, { "Live", i % 2 == 0 } }));
        var plan = new ColumnRulePlan();
        plan.Set("Secret", ColumnRuleStatus.Conditional, new BsonDocument("Live", true));
        plan.SetSortKey("Secret", ColumnRuleGuard.SortKey("Secret", ColumnRuleStatus.Conditional, new BsonDocument("Live", true))!);
        plan.Set("Title", ColumnRuleStatus.Hidden);
        plan.SetSortKey("Title", ColumnRuleGuard.SortKey("Title", ColumnRuleStatus.Hidden, null)!);
        var projection = projectionJson is null ? null : BsonDocument.Parse(projectionJson);

        var pipeline = plan.SortPipeline(new BsonDocument(), BsonDocument.Parse("""{ Secret: 1, Title: -1 }"""), projection, 0, 1000)!;
        var rows = await collection.Aggregate<BsonDocument>(pipeline.ToArray()).ToListAsync();

        rows.Should().HaveCount(5);
        rows.Should().OnlyContain(row => !row.Names.Any(n => n.StartsWith(ColumnRulePlan.SortKeyPrefix, StringComparison.Ordinal)));
        // Hidden on r1, r3, r5 (null first, by id), then the readable values ascending: s2 (r4), s4 (r2).
        if (projection is null || !projection.Contains("_id") || projection["_id"] != 0)
            rows.Select(r => r["_id"].AsString).Should().Equal("r1", "r3", "r5", "r4", "r2");
    }

    // ---- H9, H10, C2: every rule kind, against the masker and the visibility filter ----

    private static readonly AccessPrincipal[] Callers =
    [
        new(null, null, "tenant-1", null, [], [], IsAuthenticated: false, IsRootTenant: false) { HasContext = true },
        new("u1", "u1@test", "tenant-1", "org-1", ["dept-a"], [], IsAuthenticated: true, IsRootTenant: false) { HasContext = true },
        new("u2", "u2@test", "tenant-1", "org-1", ["admin"], [], IsAuthenticated: true, IsRootTenant: false) { HasContext = true },
        new("u3", "u3@test", "tenant-1", "org-1", ["hr", "dept-b"], [], IsAuthenticated: true, IsRootTenant: false) { HasContext = true },
    ];

    /// <summary>Rows with missing, null, array, mixed-type and nested values in the fields the rules read and in Secret.</summary>
    private static List<BsonDocument> Rows() =>
    [
        BsonDocument.Parse("""{ _id: "r1", Status: "Live", Owner: "u1", Manager: "u1", DepartmentKey: "dept-a", Secret: "s-m" }"""),
        BsonDocument.Parse("""{ _id: "r2", Status: "Draft", Owner: "u2", Manager: "u1", DepartmentKey: "dept-b", Secret: "s-a" }"""),
        BsonDocument.Parse("""{ _id: "r3", Status: "Live", Owner: "u3", Manager: "u3", DepartmentKey: ["dept-b", "dept-c"], Secret: 7 }"""),
        BsonDocument.Parse("""{ _id: "r4", Status: "Draft", Owner: "u1", Manager: "u2", DepartmentKey: null }"""),
        BsonDocument.Parse("""{ _id: "r5", Status: ["Live", "Old"], Owner: ["u2", "u3"], DepartmentKey: "dept-c", Secret: null }"""),
        BsonDocument.Parse("""{ _id: "r6", Status: null, Manager: "u1", DepartmentKey: "dept-a", Secret: ["s-z", "s-b"] }"""),
        BsonDocument.Parse("""{ _id: "r7", Status: "Archived", Owner: { Nested: "u1" }, Manager: "u4", DepartmentKey: "dept-a", Secret: "s-n" }"""),
        BsonDocument.Parse("""{ _id: "r8", Status: "Live", Owner: "u2", Manager: "u2", DepartmentKey: "dept-b", Secret: "s-0" }"""),
    ];

    private static PolicyRule TokenRule(string role) => Rule(ConditionSource.AUTH, "roles", PolicyOperator.CONTAIN, staticValue: role);

    private static PolicyRule StatusIs(string status) => Rule(ConditionSource.SCHEMA_FIELD, "Status", PolicyOperator.EQUAL, staticValue: status);

    private static PolicyRule CallerOwns() =>
        Rule(ConditionSource.AUTH, "userid", PolicyOperator.EQUAL, ConditionSource.SCHEMA_FIELD, rightOperand: "Owner");

    private static DataAccessPolicy ClsRead(PolicyRuleGroup group, string name, bool allow = true) =>
        Policy(PolicyType.CLS, PolicyOperation.READ, ["Secret"], group, isAllow: allow, priority: 1, name: name);

    /// <summary>
    /// The rule kinds of H9 / H10, plus a static IN list and a NOT_EQUAL rule. The masker treats a comparison with a
    /// missing or null value as false while V (Genesis's query filter) can match it (story #325), so where V's allow
    /// part has such a test the order is refused instead of sorting on a value the response hides.
    /// </summary>
    public static TheoryData<string> RuleKinds => new()
    {
        "auth", "static", "schema-field", "field-to-field", "nested", "exists-in", "deny", "hod", "static-in", "not-equal",
    };

    /// <summary>The translator reproduces V exactly for every kind, whether or not a sort may use it.</summary>
    public static TheoryData<string> TranslatedRuleKinds => RuleKinds;

    private static List<DataAccessPolicy> ColumnRules(string kind) => kind switch
    {
        "auth" => [ClsRead(Group(PolicyLogicalOperator.AND, TokenRule("admin")), "auth")],
        "static" => [ClsRead(Group(PolicyLogicalOperator.AND, StatusIs("Live")), "static")],
        "schema-field" => [ClsRead(Group(PolicyLogicalOperator.AND, CallerOwns()), "schema-field")],
        "field-to-field" => [ClsRead(Group(PolicyLogicalOperator.AND,
            Rule(ConditionSource.SCHEMA_FIELD, "Owner", PolicyOperator.EQUAL, ConditionSource.SCHEMA_FIELD, rightOperand: "Manager")), "field-to-field")],
        "nested" => [ClsRead(new PolicyRuleGroup
        {
            LogicalOperator = PolicyLogicalOperator.OR,
            Rules = [StatusIs("Live")],
            NestedGroups = [Group(PolicyLogicalOperator.AND, CallerOwns(), TokenRule("hr"))],
        }, "nested")],
        "exists-in" => [ClsRead(Group(PolicyLogicalOperator.AND, new PolicyRule
        {
            LeftSource = ConditionSource.SCHEMA_FIELD, LeftOperand = "Owner", Operator = PolicyOperator.EXISTS_IN,
            Reference = new PolicyReference { SchemaName = "Team", FieldName = "ItemId" },
        }.WithResolution(LookupResolution.Of([new BsonString("u1"), new BsonString("u3")]))), "exists-in")],
        "deny" =>
        [
            ClsRead(Group(PolicyLogicalOperator.AND, TokenRule("admin")), "admin"),
            ClsRead(Group(PolicyLogicalOperator.AND, StatusIs("Live")), "live"),
            ClsRead(Group(PolicyLogicalOperator.AND, StatusIs("Draft")), "deny-draft", allow: false),
        ],
        "hod" => [ClsRead(Group(PolicyLogicalOperator.AND,
            Rule(ConditionSource.AUTH, "roles", PolicyOperator.CONTAIN, ConditionSource.SCHEMA_FIELD, rightOperand: "DepartmentKey")), "hod")],
        "static-in" => [ClsRead(Group(PolicyLogicalOperator.AND,
            Rule(ConditionSource.SCHEMA_FIELD, "Status", PolicyOperator.IN, staticValue: new List<object> { "Live", "Archived" })), "static-in")],
        "not-equal" => [ClsRead(Group(PolicyLogicalOperator.AND,
            Rule(ConditionSource.SCHEMA_FIELD, "Owner", PolicyOperator.NOT_EQUAL, ConditionSource.AUTH, rightOperand: "userid")), "not-equal")],
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static EntityModel Staff(List<DataAccessPolicy> columnRules) =>
        new(Schema(
            schemaName: "Staff",
            collectionName: "Staff",
            fields: [Field("ItemId"), Field("Status"), Field("Owner"), Field("Manager"), Field("DepartmentKey"), Field("Secret", read: SchemaAccessLevel.Custom)],
            policies: columnRules), null);

    /// <summary>
    /// The row as the caller sees it: the masker's view, and null where a deny holds (the masker ignores
    /// <c>IsAllowPolicy</c>, a separate Genesis story; the sort uses the intended meaning, 309-D4, which never shows more).
    /// </summary>
    private static BsonDocument Shown(IDataAccessPolicyResolutionService resolver, AccessPrincipal caller, EntityModel entity, BsonDocument stored)
    {
        var request = new SchemaAccessRequest(caller, entity.Schema, PolicyOperation.READ);
        var projection = resolver.BuildReadProjection(request, entity.Schema.Fields.Select(f => f.Name).ToList());
        var shown = new BsonDocument(resolver.MaskRow(request, stored.ToDictionary(), projection));
        foreach (var deny in entity.Schema.Policies.Where(p => p.PolicyType == PolicyType.CLS && !p.IsAllowPolicy))
        {
            var result = deny.EvaluatePolicy(caller);
            if (result.IsAccessGranted && (!result.RequiresDataFilter || BsonFilterMatcher.Matches(stored, result.DataFilter)))
                shown["Secret"] = BsonNull.Value;
        }
        return shown;
    }

    [Theory]
    [MemberData(nameof(RuleKinds))]
    public async Task SortKey_IsTheShownValue_AndTheOrderIsTheShownOrder(string kind)
    {
        var db = _fixture.CreateDatabase();
        var stored = db.GetCollection<BsonDocument>("Staff");
        var rows = Rows();
        await stored.InsertManyAsync(rows.Select(r => r.DeepClone().AsBsonDocument));
        var entity = Staff(ColumnRules(kind));
        var resolver = Resolver();
        var mismatches = new List<string>();
        var aggregated = 0;
        var refused = 0;

        foreach (var caller in Callers)
        {
            var shownRows = rows.Select(row => Shown(resolver, caller, entity, row)).ToList();
            var shown = db.GetCollection<BsonDocument>("Shown_" + (caller.UserId ?? "anonymous"));
            await shown.InsertManyAsync(shownRows.Select(r => r.DeepClone().AsBsonDocument));

            foreach (var direction in new[] { SortDirection.ASC, SortDirection.DESC })
            {
                var plan = ColumnRuleGuard.Plan(resolver, caller, entity, null, [new OrderItem("Secret", direction)], PolicyOperation.READ);
                var status = plan.StatusOf("Secret");
                var sign = direction == SortDirection.DESC ? -1 : 1;
                var pipeline = plan.SortPipeline(new BsonDocument(), new BsonDocument("Secret", sign), new BsonDocument("_id", 1), 0, 1000);
                if (status is ColumnRuleStatus.Fast)
                {
                    pipeline.Should().BeNull();
                    continue;
                }
                if (status is ColumnRuleStatus.Refused)
                {
                    // C1 (story #325): refused only when V can say "readable" on a row the masker hides.
                    var where = new WhereNode(new Dictionary<string, object?> { ["Secret"] = new Dictionary<string, object?> { ["eq"] = "x" } });
                    var visibility = ColumnRuleGuard.Plan(resolver, caller, entity, where, null, PolicyOperation.READ).VisibilityOf("Secret");
                    visibility.Should().NotBeNull($"{kind} {caller.UserId}");
                    VisibilityExpressionTranslator.CanMatchAMissingOrNullOperand(visibility!)
                        .Should().BeTrue($"{kind} {caller.UserId}: V={visibility}");
                    refused++;
                    continue;
                }
                pipeline.Should().NotBeNull($"{kind} {caller.UserId}: {status}");
                aggregated++;

                // H10: the key on each row is the value the caller is shown there.
                var keys = await stored.Aggregate<BsonDocument>(new[]
                {
                    new BsonDocument("$addFields", new BsonDocument("__k", plan.SortKeyOf("Secret"))),
                    new BsonDocument("$project", new BsonDocument("__k", 1)),
                }).ToListAsync();
                foreach (var key in keys)
                {
                    var expected = shownRows.Single(r => r["_id"] == key["_id"]).GetValue("Secret", BsonNull.Value);
                    if (key.GetValue("__k", BsonNull.Value) != expected)
                        mismatches.Add($"{kind} {caller.UserId}: {key["_id"]} key={key.GetValue("__k", BsonNull.Value)} shown={expected}");
                }

                // H1-H4: the order is MongoDB's own sort over the shown values.
                var actual = (await stored.Aggregate<BsonDocument>(pipeline!.ToArray()).ToListAsync()).Select(r => r["_id"].AsString).ToList();
                var byShown = (await shown.Find(new BsonDocument()).Sort(new BsonDocument { { "Secret", sign }, { "_id", 1 } }).ToListAsync())
                    .Select(r => r["_id"].AsString).ToList();
                if (!actual.SequenceEqual(byShown))
                    mismatches.Add($"{kind} {caller.UserId} {direction}: actual=[{string.Join(",", actual)}] shown=[{string.Join(",", byShown)}]");
            }
        }

        mismatches.Should().BeEmpty();
        (aggregated + refused).Should().BeGreaterThan(0, "every rule kind hides Secret from some caller");
        if (kind == "not-equal")
            refused.Should().BeGreaterThan(0, "NOT_EQUAL's V matches rows with no Owner, where the masker hides Secret");
    }

    /// <summary>H9, C2 (three-way): for every rule kind and caller, T(V), find(V) and the in-memory evaluator agree on every row.</summary>
    [Theory]
    [MemberData(nameof(TranslatedRuleKinds))]
    public async Task Translator_AgreesWithFindAndTheEvaluator(string kind)
    {
        var collection = _fixture.CreateDatabase().GetCollection<BsonDocument>("Staff");
        var rows = Rows();
        await collection.InsertManyAsync(rows.Select(r => r.DeepClone().AsBsonDocument));
        var entity = Staff(ColumnRules(kind));
        var mismatches = new List<string>();

        foreach (var caller in Callers)
        {
            var plan = ColumnRuleGuard.Plan(Resolver(), caller, entity, null, [new OrderItem("Secret", SortDirection.ASC)], PolicyOperation.READ);
            if (plan.VisibilityOf("Secret") is not { } visibility)
                continue;

            var expression = VisibilityExpressionTranslator.Translate(visibility);
            expression.Should().NotBeNull(visibility.ToString());
            var found = (await collection.Find(visibility).ToListAsync()).Select(r => r["_id"].AsString).Order().ToList();
            var translated = (await collection.Aggregate<BsonDocument>(new[]
            {
                new BsonDocument("$addFields", new BsonDocument("__v", new BsonDocument("$cond", new BsonArray { expression, true, false }))),
                new BsonDocument("$match", new BsonDocument("__v", true)),
            }).ToListAsync()).Select(r => r["_id"].AsString).Order().ToList();
            var evaluated = rows.Where(r => BsonFilterMatcher.Matches(r, visibility)).Select(r => r["_id"].AsString).Order().ToList();

            if (!translated.SequenceEqual(found) || !evaluated.SequenceEqual(found))
                mismatches.Add($"{caller.UserId} V={visibility}: find=[{string.Join(",", found)}] T=[{string.Join(",", translated)}] matcher=[{string.Join(",", evaluated)}]");
        }

        mismatches.Should().BeEmpty();
    }
}
