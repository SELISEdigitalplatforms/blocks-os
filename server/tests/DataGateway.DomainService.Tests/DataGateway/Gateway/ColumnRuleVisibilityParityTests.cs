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
/// Spec #311 rule 2 (H11): a filter on a column-protected field keeps exactly the rows whose value, as the caller sees
/// it after masking, matches the condition. For each fixture row, caller and condition, <see cref="BsonFilterMatcher"/>
/// on the masked row is compared with what MongoDB returns for the rewritten filter. Also the story's key cases end to
/// end through GraphQL on the lock-in tenant (H1, H3, H5, H6, H8, C2, C3, C11).
/// </summary>
[Collection("Mongo")]
public class ColumnRuleVisibilityParityTests
{
    private readonly MongoFixture _fixture;

    public ColumnRuleVisibilityParityTests(MongoFixture fixture) => _fixture = fixture;

    // ---- H11: masked-row parity over every rule kind and operator ----

    private static readonly string[] Protected = ["Secret", "Salary", "Grade"];

    private static readonly AccessPrincipal[] Callers =
    [
        new(null, null, "tenant-1", null, [], [], IsAuthenticated: false, IsRootTenant: false) { HasContext = true },
        new("u1", "u1@test", "tenant-1", "org-1", ["dept-a"], [], IsAuthenticated: true, IsRootTenant: false) { HasContext = true },
        new("u2", "u2@test", "tenant-1", "org-1", ["admin"], [], IsAuthenticated: true, IsRootTenant: false) { HasContext = true },
        new("u3", "u3@test", "tenant-1", "org-1", ["hr", "dept-b"], [], IsAuthenticated: true, IsRootTenant: false) { HasContext = true },
    ];

    private static List<BsonDocument> Rows() =>
    [
        Row("r1", "n1", "Live", "u1", "u1", "dept-a", "s1", 100.0, "A"),
        Row("r2", "n2", "Draft", "u2", "u1", "dept-b", "s2", 50.0, "B"),
        Row("r3", "n3", "Live", "u3", "u3", "dept-b", "s3", 150.0, "A"),
        Row("r4", "n4", "Draft", "u1", "u2", "dept-a", null, null, "C", omitSecret: true),
        Row("r5", "n5", "Live", "u2", "u2", "dept-c", "s1", 100.0, "B"),
        Row("r6", "n6", "Archived", "u4", "u1", "dept-a", null, 200.0, null),
    ];

    private static BsonDocument Row(string id, string name, string status, string owner, string manager, string department,
        string? secret, double? salary, string? grade, bool omitSecret = false)
    {
        var row = new BsonDocument
        {
            { "_id", id }, { "ItemId", id }, { "Name", name }, { "Status", status }, { "Owner", owner }, { "Manager", manager },
            { "DepartmentKey", department },
            { "Salary", salary is null ? BsonNull.Value : new BsonDouble(salary.Value) },
            { "Grade", grade is null ? BsonNull.Value : new BsonString(grade) },
        };
        if (!omitSecret)
            row["Secret"] = secret is null ? BsonNull.Value : new BsonString(secret);
        return row;
    }

    private static PolicyRule TokenRule(string role) => Rule(ConditionSource.AUTH, "roles", PolicyOperator.CONTAIN, staticValue: role);

    private static PolicyRule StatusIs(string status) => Rule(ConditionSource.SCHEMA_FIELD, "Status", PolicyOperator.EQUAL, staticValue: status);

    private static PolicyRule CallerOwns() =>
        Rule(ConditionSource.AUTH, "userid", PolicyOperator.EQUAL, ConditionSource.SCHEMA_FIELD, rightOperand: "Owner");

    private static DataAccessPolicy ClsRead(PolicyRuleGroup group, string name, bool allow = true) =>
        Policy(PolicyType.CLS, PolicyOperation.READ, Protected, group, isAllow: allow, priority: 1, name: name);

    /// <summary>The read column rules of each scenario; every one covers Secret, Salary and Grade.</summary>
    public static TheoryData<string> Scenarios => new()
    {
        "token", "static", "schema-field", "field-to-field", "nested", "roles-contain-department", "exists-in", "two-allows", "deny",
    };

    private static List<DataAccessPolicy> ColumnRules(string scenario) => scenario switch
    {
        "token" => [ClsRead(Group(PolicyLogicalOperator.AND, TokenRule("admin")), "token")],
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
        "roles-contain-department" => [ClsRead(Group(PolicyLogicalOperator.AND,
            Rule(ConditionSource.AUTH, "roles", PolicyOperator.CONTAIN, ConditionSource.SCHEMA_FIELD, rightOperand: "DepartmentKey")), "hod")],
        "exists-in" => [ClsRead(Group(PolicyLogicalOperator.AND, new PolicyRule
        {
            LeftSource = ConditionSource.SCHEMA_FIELD, LeftOperand = "Owner", Operator = PolicyOperator.EXISTS_IN,
            Reference = new PolicyReference { SchemaName = "Team", FieldName = "ItemId" },
        }.WithResolution(LookupResolution.Of([new BsonString("u1"), new BsonString("u3")]))), "exists-in")],
        "two-allows" =>
        [
            ClsRead(Group(PolicyLogicalOperator.AND, StatusIs("Live")), "live"),
            ClsRead(Group(PolicyLogicalOperator.AND, CallerOwns()), "own"),
        ],
        "deny" =>
        [
            ClsRead(Group(PolicyLogicalOperator.AND, TokenRule("admin")), "admin"),
            ClsRead(Group(PolicyLogicalOperator.AND, StatusIs("Live")), "live"),
            ClsRead(Group(PolicyLogicalOperator.AND, StatusIs("Draft")), "deny-draft", allow: false),
        ],
        _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
    };

    private static EntityModel Staff(List<DataAccessPolicy> columnRules) =>
        new(Schema(
            schemaName: "Staff",
            collectionName: "Staff",
            fields:
            [
                Field("ItemId"), Field("Name"), Field("Status"), Field("Owner"), Field("Manager"), Field("DepartmentKey"),
                Field("Secret", read: SchemaAccessLevel.Custom),
                Field("Salary", "Float", read: SchemaAccessLevel.Custom),
                Field("Grade", "Enum", read: SchemaAccessLevel.Custom),
            ],
            policies: columnRules), null);

    private static Dictionary<string, object?> Op(string op, object? value) => new() { [op] = value };

    private static Dictionary<string, object?> On(string field, string op, object? value) => new() { [field] = Op(op, value) };

    /// <summary>Every operator on each protected field, and conditions mixed with unprotected ones in and / or (H8).</summary>
    private static IEnumerable<Dictionary<string, object?>> Probes()
    {
        yield return On("Secret", "eq", "s1");
        yield return On("Secret", "neq", "s1");
        yield return On("Secret", "in", new List<object?> { null });
        yield return On("Secret", "in", new List<object?> { "s1", "s3" });
        yield return On("Secret", "contains", "1");
        yield return On("Secret", "startsWith", "s");
        yield return On("Secret", "endsWith", "3");
        yield return On("Salary", "eq", 100.0);
        yield return On("Salary", "neq", 100.0);
        yield return On("Salary", "gt", 100.0);
        yield return On("Salary", "gte", 100.0);
        yield return On("Salary", "lt", 100.0);
        yield return On("Salary", "lte", 100.0);
        yield return On("Salary", "in", new List<object?> { 100.0, null });
        yield return On("Grade", "eq", "A");
        yield return On("Grade", "neq", "A");
        yield return On("Grade", "in", new List<object?> { "A", "B" });
        yield return On("Grade", "nin", new List<object?> { "A" });
        yield return new() { ["or"] = new List<object?> { On("Secret", "eq", "s1"), On("Name", "eq", "n2") } };
        yield return new()
        {
            ["and"] = new List<object?>
            {
                On("Status", "eq", "Live"),
                new Dictionary<string, object?> { ["or"] = new List<object?> { On("Salary", "gt", 120.0), On("Grade", "eq", "B") } },
            },
        };
        yield return new() { ["Name"] = Op("startsWith", "n"), ["Secret"] = Op("neq", "s3") };
    }

    /// <summary>
    /// The row as the caller sees it: the masker's view. With a deny rule, also null where a deny holds: the masker
    /// ignores <c>IsAllowPolicy</c> (a separate Genesis story), while the filter uses the intended meaning (309-D4, A8),
    /// which never shows more than the masker.
    /// </summary>
    private static BsonDocument Shown(IDataAccessPolicyResolutionService resolver, AccessPrincipal caller, EntityModel entity, BsonDocument stored)
    {
        var request = new SchemaAccessRequest(caller, entity.Schema, PolicyOperation.READ);
        var projection = resolver.BuildReadProjection(request, entity.Schema.Fields.Select(f => f.Name).ToList());
        var shown = new BsonDocument(resolver.MaskRow(request, stored.ToDictionary(), projection));
        foreach (var deny in entity.Schema.Policies.Where(p => p.PolicyType == PolicyType.CLS && !p.IsAllowPolicy))
        {
            var result = deny.EvaluatePolicy(caller);
            var holds = result.IsAccessGranted
                        && (!result.RequiresDataFilter || BsonFilterMatcher.Matches(stored, result.DataFilter));
            if (holds)
            {
                foreach (var field in deny.FieldNames.Where(shown.Contains))
                    shown[field] = BsonNull.Value;
            }
        }
        return shown;
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task FilterMatchesTheMaskedRows(string scenario)
    {
        var db = _fixture.CreateDatabase();
        var collection = db.GetCollection<BsonDocument>("Staff");
        var rows = Rows();
        await collection.InsertManyAsync(rows.Select(r => r.DeepClone().AsBsonDocument));
        var entity = Staff(ColumnRules(scenario));
        var resolver = Resolver();
        var mismatches = new List<string>();

        foreach (var caller in Callers)
        {
            var shownRows = rows.Select(row => Shown(resolver, caller, entity, row)).ToList();
            foreach (var probe in Probes())
            {
                var where = new WhereNode(probe);
                var plain = WhereToMongoFilterConverter.Convert(where, entity.Schema)!;
                var expected = shownRows.Where(row => BsonFilterMatcher.Matches(row, plain)).Select(row => row["_id"].AsString).Order().ToList();

                var plan = ColumnRuleGuard.Plan(resolver, caller, entity, where, null, PolicyOperation.READ);
                var rewritten = WhereToMongoFilterConverter.Convert(where, entity.Schema, plan.LeafRewrite)!;
                var actual = (await collection.Find(rewritten).ToListAsync()).Select(row => row["_id"].AsString).Order().ToList();
                var count = await collection.CountDocumentsAsync(rewritten);

                if (plan.RefusedPath is not null || !actual.SequenceEqual(expected) || count != expected.Count)
                    mismatches.Add($"{caller.UserId ?? "anonymous"} {plain}: refused={plan.RefusedPath} expected=[{string.Join(",", expected)}] actual=[{string.Join(",", actual)}] count={count}");
            }
        }

        mismatches.Should().BeEmpty();
    }

    // ---- H1: HRM's UserProfileDetail (309-D1) ----

    private const string HrmSchemaId = "hrm-user-profile-detail";

    private static PolicyRuleGroup HrmGroup(string rule) => rule switch
    {
        "User Own" => Group(PolicyLogicalOperator.AND,
            Rule(ConditionSource.AUTH, "userid", PolicyOperator.EQUAL, ConditionSource.SCHEMA_FIELD, rightOperand: "UserId")),
        "View All Departments" => Group(PolicyLogicalOperator.AND, TokenRule("view-all-departments")),
        "Workflow Accessor" => Group(PolicyLogicalOperator.AND, TokenRule("workflow-operator")),
        "Reporting Manager" => Group(PolicyLogicalOperator.AND,
            Rule(ConditionSource.AUTH, "userid", PolicyOperator.EQUAL, ConditionSource.SCHEMA_FIELD, rightOperand: "ReportingManagerId")),
        "HOD Rule" => Group(PolicyLogicalOperator.AND,
            Rule(ConditionSource.AUTH, "roles", PolicyOperator.CONTAIN, ConditionSource.SCHEMA_FIELD, rightOperand: "DepartmentKey")),
        _ => throw new ArgumentOutOfRangeException(nameof(rule)),
    };

    private static readonly string[] HrmRules = ["User Own", "View All Departments", "Workflow Accessor", "Reporting Manager", "HOD Rule"];

    private static DataAccessPolicy HrmPolicy(PolicyType type, string rule, string[] fields)
    {
        var policy = Policy(type, PolicyOperation.READ, fields, HrmGroup(rule), priority: 1,
            name: type == PolicyType.CLS ? "Read Sensitive Fields - " + rule : rule);
        policy.ItemId = $"hrm-{type}-{rule.Replace(' ', '-')}";
        policy.SchemaId = HrmSchemaId;
        policy.SchemaName = "UserProfileDetail";
        return policy;
    }

    private static BsonDocument Employee(string id, string userId, string employeeId, string department, string manager) => new()
    {
        { "_id", id }, { "ItemId", id }, { "UserId", userId }, { "EmployeeID", employeeId }, { "DisplayName", "Name " + id },
        { "DepartmentKey", department }, { "ReportingManagerId", manager }, { "IsDeleted", false },
    };

    /// <summary>
    /// UserProfileDetail: read Custom; EmployeeID has its own Custom read level and the five "Read Sensitive Fields"
    /// column rules, each with the rule group of the row rule of the same name (309-D1).
    /// </summary>
    private static LockInTenant Hrm() => new()
    {
        Schemas =
        [
            new SchemaDefinition
            {
                ItemId = HrmSchemaId, SchemaName = "UserProfileDetail", CollectionName = "UserProfileDetails", SchemaType = SchemaType.Entity,
                ReadAccessLevel = SchemaAccessLevel.Custom,
                Fields =
                [
                    new FieldDefinition { Name = "ItemId", Type = "String" },
                    new FieldDefinition { Name = "UserId", Type = "String" },
                    new FieldDefinition { Name = "EmployeeID", Type = "String", ReadAccessLevel = SchemaAccessLevel.Custom },
                    new FieldDefinition { Name = "DisplayName", Type = "String" },
                    new FieldDefinition { Name = "DepartmentKey", Type = "String" },
                    new FieldDefinition { Name = "ReportingManagerId", Type = "String" },
                ],
            },
        ],
        Policies =
        [
            .. HrmRules.Select(rule => HrmPolicy(PolicyType.RLS, rule, [])),
            .. HrmRules.Select(rule => HrmPolicy(PolicyType.CLS, rule, ["EmployeeID"])),
        ],
        Seed = new()
        {
            ["UserProfileDetails"] =
            [
                Employee("e1", "u-e1", "EMP-x01", "dept-sales", "u-m1"),
                Employee("e2", "u-e2", "EMP-002", "dept-sales", "u-m1"),
                Employee("e3", "u-e3", "EMP-x03", "dept-it", "u-m2"),
                Employee("e4", "u-e4", "EMP-x04", "dept-sales", "u-m2"),
            ],
        },
    };

    private static readonly SchemaDefinitionExtended HrmSchemaForPlan = Schema(
        schemaName: "UserProfileDetail",
        collectionName: "UserProfileDetails",
        read: SchemaAccessLevel.Custom,
        fields: [Field("ItemId"), Field("UserId"), Field("EmployeeID", read: SchemaAccessLevel.Custom), Field("DepartmentKey"), Field("ReportingManagerId")],
        policies:
        [
            .. HrmRules.Select(rule => HrmPolicy(PolicyType.RLS, rule, [])),
            .. HrmRules.Select(rule => HrmPolicy(PolicyType.CLS, rule, ["EmployeeID"])),
        ]);

    private const string HrmQuery = """
        { getUserProfileDetails(where: { or: [{ EmployeeID: { contains: "x" } }] }, order: [{ field: "EmployeeID", direction: DESC }], paging: { pageNo: 1, pageSize: 0 }) {
            items { ItemId EmployeeID } totalCount } }
        """;

    [Theory]
    [InlineData("u-viewer", new[] { "view-all-departments" }, new[] { "e4", "e3", "e1" })]
    [InlineData("u-hod", new[] { "dept-sales" }, new[] { "e4", "e1" })]
    [InlineData("u-e3", new string[0], new[] { "e3" })]
    [InlineData("u-m1", new string[0], new[] { "e1" })]
    public async Task Hrm_SearchAndSortOnEmployeeId_FastPath(string userId, string[] roles, string[] expectedIds)
    {
        // H1: every HRM caller who can read rows filters and sorts on EmployeeID again, with a correct totalCount.
        await using var harness = await GatewayLockInHarness.CreateAsync(_fixture, Hrm());

        var result = await harness.ExecuteAsync(HrmQuery, LockInCaller.User(userId, roles));

        var response = JsonNode.Parse(result.ResponseJson)!;
        response["errors"].Should().BeNull(result.ResponseJson);
        var list = response["data"]!["getUserProfileDetails"]!;
        list["items"]!.AsArray().Select(i => i!["ItemId"]!.GetValue<string>()).Should().Equal(expectedIds);
        list["items"]!.AsArray().Should().OnlyContain(i => i!["EmployeeID"] != null);
        list["totalCount"]!.GetValue<int>().Should().Be(expectedIds.Length);

        // P2: the fast path, so the filter is the plain one, with no visibility filter in it.
        var caller = new AccessPrincipal(userId, userId + "@test", GatewayLockInHarness.TenantId, "org-1", roles, [], IsAuthenticated: true, IsRootTenant: false) { HasContext = true };
        var where = new WhereNode(new Dictionary<string, object?>
        {
            ["or"] = new List<object?> { On("EmployeeID", "contains", "x") },
        });
        var plan = ColumnRuleGuard.Plan(Resolver(), caller, new EntityModel(HrmSchemaForPlan, null), where,
            [new OrderItem("EmployeeID", SortDirection.DESC)], PolicyOperation.READ);
        plan.StatusOf("EmployeeID").Should().Be(ColumnRuleStatus.Fast);
        plan.LeafRewrite.Should().BeNull();
    }

    // ---- the lock-in tenant's key cases through GraphQL ----

    private async Task<(List<string> Ids, int? TotalCount, JsonNode List)> ListAsync(LockInTenant tenant, LockInCaller caller, string where, string select = "ItemId")
    {
        await using var harness = await GatewayLockInHarness.CreateAsync(_fixture, tenant);

        var result = await harness.ExecuteAsync(
            $$"""{ getProducts(where: {{where}}, order: [{ field: "Title" }], paging: { pageNo: 1, pageSize: 0 }) { items { {{select}} } totalCount } }""",
            caller);

        var response = JsonNode.Parse(result.ResponseJson)!;
        response["errors"].Should().BeNull(result.ResponseJson);
        var list = response["data"]!["getProducts"]!;
        return (list["items"]!.AsArray().Select(i => i!["ItemId"]!.GetValue<string>()).ToList(), list["totalCount"]?.GetValue<int>(), list);
    }

    [Theory]
    [InlineData("""{ Secret: { eq: "s-three" } }""", new[] { "p3" })]
    [InlineData("""{ Secret: { eq: "s-one" } }""", new string[0])]
    [InlineData("""{ Secret: { in: [null] } }""", new[] { "p1" })]
    [InlineData("""{ Secret: { neq: "s-three" } }""", new[] { "p1" })]
    [InlineData("""{ Secret: { startsWith: "s-" } }""", new[] { "p3" })]
    public async Task LiveScoped_HiddenRowsCountAsNull_TotalCountFollows(string where, string[] expectedIds)
    {
        // E3, H3, C2: u1 reads Secret on its Live row (p3) only; totalCount equals the items for every probe.
        var (ids, total, _) = await ListAsync(LockInTenant.WithLiveScopedSecret, LockInCaller.User("u1"), where);

        ids.Should().Equal(expectedIds);
        total.Should().Be(expectedIds.Length);
    }

    [Fact]
    public async Task OwnerScoped_Admin_Conditional_MatchesWhatTheMaskerShows()
    {
        // E6, H5: the admin reaches every row but reads Secret only on their own; the result is what MaskRow shows.
        var (ids, total, _) = await ListAsync(LockInTenant.WithOwnerScopedSecret, LockInCaller.User("u1", "admin"), """{ Secret: { startsWith: "s-" } }""");
        var (_, _, all) = await ListAsync(LockInTenant.WithOwnerScopedSecret, LockInCaller.User("u1", "admin"), "{ }", "ItemId Secret");

        ids.Should().Equal("p1", "p3");
        total.Should().Be(2);
        all["items"]!.AsArray()
            .Where(i => i!["Secret"]?.GetValue<string>().StartsWith("s-", StringComparison.Ordinal) == true)
            .Select(i => i!["ItemId"]!.GetValue<string>())
            .Should().Equal(ids);
    }

    [Fact]
    public async Task OwnerScoped_Owner_FastPathA_PrimeSortsOnTheField()
    {
        // E4, H4: u1 reaches only its own rows, and the column rule repeats that row rule.
        await using var harness = await GatewayLockInHarness.CreateAsync(_fixture, LockInTenant.WithOwnerScopedSecret);

        var result = await harness.ExecuteAsync(
            """{ getProducts(where: { Secret: { startsWith: "s-" } }, order: [{ field: "Secret", direction: DESC }]) { items { ItemId } totalCount } }""",
            LockInCaller.User("u1"));

        var list = JsonNode.Parse(result.ResponseJson)!["data"]!["getProducts"]!;
        list["items"]!.AsArray().Select(i => i!["ItemId"]!.GetValue<string>()).Should().Equal("p3", "p1");
        list["totalCount"]!.GetValue<int>().Should().Be(2);
    }

    [Fact]
    public async Task DenyHides()
    {
        // E7, H6 (309-D4): the Draft deny hides Secret on p1 and p2 even from the admin.
        var (ids, total, _) = await ListAsync(LockInTenant.WithDraftDenySecret, LockInCaller.User("u1", "admin"), """{ Secret: { startsWith: "s-" } }""");

        ids.Should().Equal("p3");
        total.Should().Be(1);
    }

    [Fact]
    public async Task MixedAndOr_EachConditionOnItsOwn()
    {
        // E11, H8: Secret is judged on the value u1 sees, Title as stored.
        var (ids, total, _) = await ListAsync(LockInTenant.WithLiveScopedSecret, LockInCaller.User("u1"),
            """{ or: [{ Secret: { eq: "s-three" } }, { Title: { eq: "Alpha" } }] }""");

        ids.Should().Equal("p1", "p3");
        total.Should().Be(2);
    }

    [Fact]
    public async Task DtoLevelPolicy_FiltersOnWhatTheMaskerShows()
    {
        // C11: a read column rule naming the whole DTO Billing (admins only). Whatever the masker shows of
        // Billing.City is what the filter judges: the admin finds exactly the rows where they see Bern, u1 none.
        var tenant = LockInTenant.WithProtectedDtoField;
        tenant.Policies.Single(p => p.PolicyName == "billing-zip-read").FieldNames = ["Billing"];

        var (ids, total, _) = await ListAsync(tenant, LockInCaller.User("u1", "admin"), """{ Billing: { City: { eq: "Bern" } } }""");
        var (_, _, all) = await ListAsync(tenant, LockInCaller.User("u1", "admin"), "{ }", "ItemId Billing { City }");
        var (userIds, userTotal, _) = await ListAsync(tenant, LockInCaller.User("u1"), """{ Billing: { City: { eq: "Bern" } } }""");

        var shownBern = all["items"]!.AsArray()
            .Where(i => i!["Billing"]?["City"]?.GetValue<string>() == "Bern")
            .Select(i => i!["ItemId"]!.GetValue<string>());
        var (_, _, userAll) = await ListAsync(tenant, LockInCaller.User("u1"), "{ }", "ItemId Billing { City }");
        var userShownBern = userAll["items"]!.AsArray()
            .Where(i => i!["Billing"]?["City"]?.GetValue<string>() == "Bern")
            .Select(i => i!["ItemId"]!.GetValue<string>());
        ids.Should().Equal(shownBern);
        total.Should().Be(ids.Count);
        userIds.Should().Equal(userShownBern, userAll.ToJsonString());
        userTotal.Should().Be(userIds.Count);
    }

    [Theory]
    [InlineData("""{ Secret: { eq: "s-two" } }""", new string[0])]
    [InlineData("""{ Secret: { in: [null] } }""", new[] { "p1", "p2", "p3" })]
    public async Task EditOnlyCaller_UpdateMany_NeverSelectsARowByItsHiddenValue(string where, string[] changed)
    {
        // C3 (309-D6): the editor may change every row but read Secret on none, so Secret counts as null everywhere.
        await using var harness = await GatewayLockInHarness.CreateAsync(_fixture, LockInTenant.WithEditOnlyCaller);

        var result = await harness.ExecuteAsync(
            $$"""mutation { updateManyProduct(where: {{where}}, input: { Stock: 77 }) { acknowledged totalImpactedData } }""",
            LockInCaller.User("u9", "editor"));

        JsonNode.Parse(result.ResponseJson)!["errors"].Should().BeNull(result.ResponseJson);
        var stocks = await harness.Collection("Products").Find(new BsonDocument("Stock", 77)).ToListAsync();
        stocks.Select(p => p["_id"].AsString).Order().Should().Equal(changed);
    }
}
