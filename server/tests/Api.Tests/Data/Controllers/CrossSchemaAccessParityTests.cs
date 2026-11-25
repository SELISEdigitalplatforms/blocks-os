using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using StackExchange.Redis;

namespace Api.Tests.Data;

/// <summary>
/// Cross-schema access rules (EXISTS_IN / NOT_EXISTS_IN) end to end, through the real Api over GraphQL and REST: the
/// driving case of the design (section 1), "an employee sees the employees of their own departments", on a published
/// version of the shared test tenant. Both transports must give the same rows and masks for the same caller.
/// <para>
/// Employees: u1 in X; u2 in X and Y (two rows); u3 none; ux / uy / uz other employees of X, Y and Z. Policies, seeded
/// directly in the database as a save path would store them: READ "same department" (DepartmentId EXISTS_IN
/// Employee.DepartmentId WHERE UserId = Auth.UserId), READ "HR reads all" (Auth.Permissions contains hr), and a column
/// rule that shows Salary to HR only; EDIT has the same department rule. Desk looks into another schema (a desk is
/// readable when its owner is an employee), so it needs the lookup targets each transport builds with its schemas.
/// AccessBadge has a deny policy with a lookup rule: deny policies are never resolved, so it reaches evaluation
/// unresolved and the request is refused (the backstop).
/// </para>
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class CrossSchemaAccessParityTests(ApiFactory api) : IAsyncLifetime
{
    private const string EmployeeId = "xs-employee";
    private const string BadgeId = "xs-badge";
    private const string DeskId = "xs-desk";
    private const string Employees = "XsEmployees";
    private const string Badges = "XsAccessBadges";
    private const string Desks = "XsDesks";
    private const string HrPermission = "hr";

    private static readonly SemaphoreSlim PublishGate = new(1, 1);
    private static bool _published;

    private static readonly string[] DepartmentX = ["e-u1", "e-u2x", "e-x3"];
    private static readonly string[] DepartmentY = ["e-u2y", "e-y1"];
    private static readonly string[] Everyone = ["e-u1", "e-u2x", "e-u2y", "e-x3", "e-y1", "e-z1"];

    public async Task InitializeAsync()
    {
        await UseDefaultDataSourceAsync();
        await PublishOnceAsync();
        await SeedEmployeesAsync();
    }

    /// <summary>The data-source route goes again, so the other Api tests see the tenant as before.</summary>
    public Task DisposeAsync() => api.Services.GetRequiredService<ICacheClient>().RemoveKeyAsync(api.TenantId);

    // ---- the driving case, both transports ----

    [Theory]
    [InlineData("graphql")]
    [InlineData("rest")]
    public async Task Member_SeesOnlyOwnDepartment(string via)
    {
        var ids = await ReadIdsAsync(via, Token("u1"));

        ids.Should().BeEquivalentTo(DepartmentX);
    }

    [Theory]
    [InlineData("graphql")]
    [InlineData("rest")]
    public async Task TwoDepartments_SeesBoth(string via)
    {
        var ids = await ReadIdsAsync(via, Token("u2"));

        ids.Should().BeEquivalentTo(DepartmentX.Concat(DepartmentY));
    }

    /// <summary>
    /// u3 has no Employee row, so the lookup finds nothing and EXISTS_IN never matches: the rule gives no access, like
    /// an Auth-only condition that is false. No other policy covers u3, so the read is refused as any rule set refuses
    /// a caller it doesn't cover, with the same answer on both transports, and no row is returned.
    /// </summary>
    [Fact]
    public async Task NoEmployeeRow_SeesNothingThroughRule()
    {
        const string noPolicy = "No policy grants access to this resource.";
        var token = Token("u3");

        var graphQl = await GraphQlAsync(token, "{ getEmployees(paging: { pageNo: 1, pageSize: 100 }) { items { ItemId } } }");
        var rest = await RestAsync(HttpMethod.Get, "/api/data/gateway/Employee?select=ItemId&pageSize=100", token);

        graphQl["data"]!["getEmployees"].Should().BeNull(graphQl.ToJsonString());
        var error = graphQl["errors"]!.AsArray().Should().ContainSingle().Subject!;
        error["extensions"]!["code"]!.GetValue<string>().Should().Be("FORBIDDEN");
        error["message"]!.GetValue<string>().Should().Be(noPolicy);
        rest.Status.Should().Be(HttpStatusCode.Forbidden, rest.Body.ToJsonString());
        rest.Body["code"]!.GetValue<string>().Should().Be("FORBIDDEN");
        rest.Body["detail"]!.GetValue<string>().Should().Be(noPolicy);
    }

    [Theory]
    [InlineData("graphql")]
    [InlineData("rest")]
    public async Task Hr_StillSeesAll(string via)
    {
        var ids = await ReadIdsAsync(via, Token("hr1", HrPermission));

        ids.Should().BeEquivalentTo(Everyone);
    }

    [Theory]
    [InlineData("graphql")]
    [InlineData("rest")]
    public async Task DepartmentChange_AppliesNextRequest(string via)
    {
        var token = Token("u1");
        (await ReadIdsAsync(via, token)).Should().BeEquivalentTo(DepartmentX);

        await api.RootDatabase.GetCollection<BsonDocument>(Employees).UpdateOneAsync(
            new BsonDocument("_id", "e-u1"), new BsonDocument("$set", new BsonDocument("DepartmentId", "Y")));

        // u1's own row moved to Y with them, so they now see Y (their own row included) and no longer X.
        (await ReadIdsAsync(via, token)).Should().BeEquivalentTo(["e-u1", .. DepartmentY]);
    }

    /// <summary>
    /// A rule looking into another schema: only the transports' own lookup targets (built with the schemas of the
    /// published version) know Employee, so a desk owned by an employee is readable and the other is not.
    /// </summary>
    [Theory]
    [InlineData("graphql")]
    [InlineData("rest")]
    public async Task OtherSchemaTarget_Resolves(string via)
    {
        var token = Token("u3");
        List<string> ids;
        if (via == "graphql")
        {
            var response = await GraphQlAsync(token, "{ getDesks { items { ItemId } } }");
            response["errors"].Should().BeNull(response.ToJsonString());
            ids = GraphQlItems(response, "getDesks").Select(Id).ToList();
        }
        else
        {
            var rest = await RestAsync(HttpMethod.Get, "/api/data/gateway/Desk?select=ItemId", token);
            rest.Status.Should().Be(HttpStatusCode.OK, rest.Body.ToJsonString());
            ids = rest.Body["items"]!.AsArray().Select(Id).ToList();
        }

        ids.Should().Equal("d-1");
    }

    // ---- parity ----

    [Fact]
    public async Task Graphql_And_Rest_SameRowsAndMasks()
    {
        foreach (var token in new[] { Token("u2"), Token("hr1", HrPermission) })
        {
            var graphQl = await GraphQlAsync(token, """
                { getEmployees(where: { Name: { contains: "o" } }, order: [{ field: "Name", direction: DESC }], paging: { pageNo: 1, pageSize: 2 }) {
                    items { ItemId Name DepartmentId Salary } pageNo pageSize } }
                """);
            var rest = await RestAsync(HttpMethod.Post, "/api/data/gateway/Employee:query", token, """
                { "where": { "Name": { "contains": "o" } }, "order": [{ "field": "Name", "direction": "DESC" }],
                  "paging": { "pageNo": 1, "pageSize": 2 }, "select": ["ItemId", "Name", "DepartmentId", "Salary"] }
                """);

            rest.Status.Should().Be(HttpStatusCode.OK, rest.Body.ToJsonString());
            var graphQlItems = GraphQlItems(graphQl, "getEmployees");
            var restItems = rest.Body["items"]!.AsArray();
            Canonical(restItems).Should().Be(Canonical(graphQlItems));
            restItems.Should().HaveCount(2);
        }

        // The masks: Salary is HR's only, on both transports.
        var memberRest = await RestAsync(HttpMethod.Post, "/api/data/gateway/Employee:query", Token("u2"), """{ "select": ["ItemId", "Salary"] }""");
        memberRest.Body["items"]!.AsArray().Should().NotBeEmpty().And.OnlyContain(item => item!["Salary"] == null);
        var hrRest = await RestAsync(HttpMethod.Post, "/api/data/gateway/Employee:query", Token("hr1", HrPermission), """{ "select": ["ItemId", "Salary"] }""");
        hrRest.Body["items"]!.AsArray().Should().OnlyContain(item => item!["Salary"] != null);
    }

    [Fact]
    public async Task Rest_FilterOnHiddenColumn_RefusedSameAsBefore()
    {
        var rest = await RestAsync(HttpMethod.Post, "/api/data/gateway/Employee:query", Token("u2"), """
            { "where": { "Salary": { "gte": 100 } }, "select": ["ItemId"] }
            """);

        rest.Status.Should().Be(HttpStatusCode.Forbidden, rest.Body.ToJsonString());
        rest.Body["code"]!.GetValue<string>().Should().Be("FORBIDDEN");
        rest.Body["detail"]!.GetValue<string>().Should().Be("Field 'Salary' cannot be used in 'where' or 'order': a column access rule protects it.");
    }

    [Fact]
    public async Task Rest_UpdateMany_WithReadLookupPolicy_Succeeds()
    {
        // A REST bulk update also evaluates the READ rules (it reaches only rows the caller may read), so its lookup rule
        // must be resolved for READ as well as EDIT; left out, the backstop would refuse the request.
        var rest = await RestAsync(HttpMethod.Post, "/api/data/gateway/Employee:updateMany", Token("u1"), """
            { "where": { "Title": { "eq": "Staff" } }, "input": { "Title": "Updated" } }
            """);

        rest.Status.Should().Be(HttpStatusCode.OK, rest.Body.ToJsonString());
        rest.Body["totalImpactedData"]!.GetValue<long>().Should().Be(DepartmentX.Length);
        var updated = await api.RootDatabase.GetCollection<BsonDocument>(Employees)
            .Find(new BsonDocument("Title", "Updated")).Project(new BsonDocument("_id", 1)).ToListAsync();
        updated.Select(d => d["_id"].AsString).Should().BeEquivalentTo(DepartmentX);
    }

    /// <summary>
    /// A bulk update under an EDIT lookup rule, on both transports: each reaches department X only (REST also bounds it
    /// by the READ rules, which give the same rows here).
    /// </summary>
    [Theory]
    [InlineData("graphql")]
    [InlineData("rest")]
    public async Task UpdateMany_WithEditLookupPolicy_ReachesOwnDepartmentOnly(string via)
    {
        long impacted;
        if (via == "graphql")
        {
            var response = await GraphQlAsync(Token("u1"), """
                mutation { updateManyEmployee(where: { Title: { eq: "Staff" } }, input: { Title: "Updated" }) { acknowledged totalImpactedData } }
                """);
            response["errors"].Should().BeNull(response.ToJsonString());
            impacted = response["data"]!["updateManyEmployee"]!["totalImpactedData"]!.GetValue<long>();
        }
        else
        {
            var rest = await RestAsync(HttpMethod.Post, "/api/data/gateway/Employee:updateMany", Token("u1"), """
                { "where": { "Title": { "eq": "Staff" } }, "input": { "Title": "Updated" } }
                """);
            rest.Status.Should().Be(HttpStatusCode.OK, rest.Body.ToJsonString());
            impacted = rest.Body["totalImpactedData"]!.GetValue<long>();
        }

        impacted.Should().Be(DepartmentX.Length);
        var updated = await api.RootDatabase.GetCollection<BsonDocument>(Employees)
            .Find(new BsonDocument("Title", "Updated")).Project(new BsonDocument("_id", 1)).ToListAsync();
        updated.Select(d => d["_id"].AsString).Should().BeEquivalentTo(DepartmentX);
    }

    [Fact]
    public async Task GraphQl_TwoRootFields_SameSchema_OneLookup()
    {
        var profile = await ProfileAsync(() => GraphQlAsync(Token("u2"), """
            { a: getEmployees(where: { DepartmentId: { eq: "X" } }) { items { ItemId } }
              b: getEmployees(where: { DepartmentId: { eq: "Y" } }) { items { ItemId } } }
            """));

        var response = profile.Result;
        response["errors"].Should().BeNull(response.ToJsonString());
        GraphQlItems(response, "a").Select(Id).Should().BeEquivalentTo(DepartmentX);
        GraphQlItems(response, "b").Select(Id).Should().BeEquivalentTo(DepartmentY);
        profile.LookupQueries.Should().Be(1, "both root fields read Employee with the same operations in one request");
    }

    [Fact]
    public async Task Unresolved_Returns_AccessCheckFailed_GenericMessage()
    {
        const string message = "Access to AccessBadge couldn't be checked. Ask the project's admin to review its access rules.";
        var token = Token("u1");

        var graphQl = await GraphQlAsync(token, "{ getAccessBadges { items { ItemId } } }");
        var rest = await RestAsync(HttpMethod.Get, "/api/data/gateway/AccessBadge", token);

        var errors = graphQl["errors"]!.AsArray();
        errors.Should().ContainSingle(graphQl.ToJsonString());
        errors[0]!["extensions"]!["code"]!.GetValue<string>().Should().Be("DATA_GATEWAY_ACCESS_CHECK_FAILED");
        errors[0]!["message"]!.GetValue<string>().Should().Be(message);

        rest.Status.Should().Be(HttpStatusCode.Forbidden, rest.Body.ToJsonString());
        rest.Body["code"]!.GetValue<string>().Should().Be("DATA_GATEWAY_ACCESS_CHECK_FAILED");
        rest.Body["detail"]!.GetValue<string>().Should().Be(message);

        // Neither answer names a field, a rule set or the reason.
        foreach (var answer in new[] { graphQl.ToJsonString(), rest.Body.ToJsonString() })
            answer.Should().NotContainAny("OwnerId", "UserId", "badge-deny", "unresolved", "EXISTS_IN");
    }

    // ---- reading ----

    private async Task<List<string>> ReadIdsAsync(string via, string token)
    {
        if (via == "graphql")
        {
            var response = await GraphQlAsync(token, "{ getEmployees(paging: { pageNo: 1, pageSize: 100 }) { items { ItemId } } }");
            response["errors"].Should().BeNull(response.ToJsonString());
            return GraphQlItems(response, "getEmployees").Select(Id).ToList();
        }

        var rest = await RestAsync(HttpMethod.Get, "/api/data/gateway/Employee?select=ItemId&pageSize=100", token);
        rest.Status.Should().Be(HttpStatusCode.OK, rest.Body.ToJsonString());
        return rest.Body["items"]!.AsArray().Select(Id).ToList();
    }

    private static string Id(JsonNode? item) => item!["ItemId"]!.GetValue<string>();

    private static JsonArray GraphQlItems(JsonNode response, string field)
    {
        var data = response["data"]?[field];
        data.Should().NotBeNull(response.ToJsonString());
        return data!["items"]!.AsArray();
    }

    private string Token(string userId, params string[] permissions) => api.IssueJwt(userId, permissions);

    private async Task<JsonNode> GraphQlAsync(string token, string query)
    {
        using var client = api.CreateTenantClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/data/gateway")
        {
            Content = new StringContent(new JsonObject { ["query"] = query }.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("x-blocks-key", api.TenantId);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        return JsonNode.Parse(body) ?? throw new InvalidOperationException($"GraphQL answered {(int)response.StatusCode} with no body.");
    }

    private async Task<(HttpStatusCode Status, JsonNode Body)> RestAsync(HttpMethod method, string path, string token, string? body = null)
    {
        using var client = api.CreateTenantClient();
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        request.Headers.Add("x-blocks-key", api.TenantId);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, JsonNode.Parse(string.IsNullOrEmpty(text) ? "{}" : text)!);
    }

    /// <summary>Items with keys sorted, null members dropped and every number as a double, so both transports compare by value.</summary>
    private static string Canonical(JsonArray items) =>
        new JsonArray([.. items.Select(item => (JsonNode)new JsonObject(item!.AsObject()
            .Where(p => p.Value is not null)
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => KeyValuePair.Create(p.Key, p.Value is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.Number
                ? (JsonNode?)JsonValue.Create(v.GetValue<double>())
                : p.Value?.DeepClone()))))]).ToJsonString();

    /// <summary>
    /// Runs <paramref name="action"/> with the database profiler on and counts the access lookups it ran on the
    /// Employee collection: the aggregation grouping by DepartmentId (a count groups by a constant).
    /// </summary>
    private async Task<(T Result, int LookupQueries)> ProfileAsync<T>(Func<Task<T>> action)
    {
        var db = api.RootDatabase;
        var started = DateTime.UtcNow.AddSeconds(-1);
        await db.RunCommandAsync<BsonDocument>(new BsonDocument("profile", 2));
        T result;
        try
        {
            result = await action();
        }
        finally
        {
            await db.RunCommandAsync<BsonDocument>(new BsonDocument("profile", 0));
        }

        var lookups = await db.GetCollection<BsonDocument>("system.profile").CountDocumentsAsync(new BsonDocument
        {
            { "ts", new BsonDocument("$gte", started) },
            { "command.aggregate", Employees },
            { "command.pipeline.1.$group._id", "$DepartmentId" },
        });
        await db.DropCollectionAsync("system.profile");
        return (result, (int)lookups);
    }

    // ---- seeding ----

    /// <summary>
    /// The tenant's data-source route as blocks-os writes it (the tenant's Redis hash): its own Blocks database. The
    /// shared test tenant has no data-source configuration, and the gateway refuses to read data without one.
    /// </summary>
    private Task UseDefaultDataSourceAsync() =>
        api.Services.GetRequiredService<ICacheClient>().AddHashValueAsync(api.TenantId,
        [
            new HashEntry(GqlDbRepository.HashFieldSecretId, "api-tests-default"),
            new HashEntry(GqlDbRepository.HashFieldDatabaseName, api.RootDatabaseName),
            new HashEntry(GqlDbRepository.HashFieldConnectionType, GqlDbRepository.ConnectionTypeDefault),
            new HashEntry(GqlDbRepository.HashFieldVersion, "1"),
        ]);

    /// <summary>The schemas and policies, published once per test run (the tenant is shared by the Api tests).</summary>
    private async Task PublishOnceAsync()
    {
        await PublishGate.WaitAsync();
        try
        {
            if (_published)
                return;

            var db = api.RootDatabase;
            var schemas = db.GetCollection<SchemaDefinition>("SchemaDefinitions");
            foreach (var schema in new[] { EmployeeSchema(), BadgeSchema(), DeskSchema() })
                await schemas.ReplaceOneAsync(s => s.ItemId == schema.ItemId, schema, new ReplaceOptions { IsUpsert = true });
            var policies = db.GetCollection<DataAccessPolicy>("DataAccessPolicys");
            foreach (var policy in Policies())
                await policies.ReplaceOneAsync(p => p.ItemId == policy.ItemId, policy, new ReplaceOptions { IsUpsert = true });
            await api.Services.GetRequiredService<ISchemaPublishService>().PublishAsync(api.TenantId);
            await WaitForGraphQlSchemaAsync();
            _published = true;
        }
        finally
        {
            PublishGate.Release();
        }
    }

    /// <summary>A pod rebuilds its GraphQL executor in the background after a publish.</summary>
    private async Task WaitForGraphQlSchemaAsync()
    {
        var token = Token("hr1", HrPermission);
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            var response = await GraphQlAsync(token, "{ getEmployees(paging: { pageNo: 1, pageSize: 1 }) { pageNo } }");
            // Until then the field is unknown ("The field `getEmployees` does not exist on the type `Query`").
            var unknownField = response["errors"]?.AsArray().Any(e => e?["message"]?.GetValue<string>().Contains("does not exist", StringComparison.Ordinal) == true) == true;
            if (!unknownField)
                return;
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("The published schema never reached GraphQL: " + response.ToJsonString());
            await Task.Delay(250);
        }
    }

    private async Task SeedEmployeesAsync()
    {
        var employees = api.RootDatabase.GetCollection<BsonDocument>(Employees);
        await employees.DeleteManyAsync(FilterDefinition<BsonDocument>.Empty);
        await employees.InsertManyAsync(
        [
            Employee("e-u1", "u1", "X", "Ann", 100),
            Employee("e-u2x", "u2", "X", "Bob", 200),
            Employee("e-u2y", "u2", "Y", "Bob Two", 210),
            Employee("e-x3", "ux", "X", "Cora", 300),
            Employee("e-y1", "uy", "Y", "Don", 400),
            Employee("e-z1", "uz", "Z", "Eve", 500),
        ]);

        var desks = api.RootDatabase.GetCollection<BsonDocument>(Desks);
        await desks.DeleteManyAsync(FilterDefinition<BsonDocument>.Empty);
        await desks.InsertManyAsync(
        [
            new BsonDocument { { "_id", "d-1" }, { "ItemId", "d-1" }, { "Label", "Window" }, { "OwnerId", "u1" }, { "IsDeleted", false } },
            new BsonDocument { { "_id", "d-2" }, { "ItemId", "d-2" }, { "Label", "Corner" }, { "OwnerId", "visitor" }, { "IsDeleted", false } },
        ]);

        var badges = api.RootDatabase.GetCollection<BsonDocument>(Badges);
        await badges.DeleteManyAsync(FilterDefinition<BsonDocument>.Empty);
        await badges.InsertOneAsync(new BsonDocument { { "_id", "b-1" }, { "ItemId", "b-1" }, { "Label", "Front door" }, { "OwnerId", "u1" }, { "IsDeleted", false } });
    }

    private static BsonDocument Employee(string id, string userId, string department, string name, int salary) => new()
    {
        { "_id", id },
        { "ItemId", id },
        { "UserId", userId },
        { "DepartmentId", department },
        { "Name", name },
        { "Title", "Staff" },
        { "Salary", salary },
        { "IsDeleted", false },
    };

    private static SchemaDefinition EmployeeSchema() => new()
    {
        ItemId = EmployeeId,
        SchemaName = "Employee",
        CollectionName = Employees,
        SchemaType = SchemaType.Entity,
        ReadAccessLevel = SchemaAccessLevel.Custom,
        WriteAccessLevel = SchemaAccessLevel.User,
        EditAccessLevel = SchemaAccessLevel.Custom,
        DeleteAccessLevel = SchemaAccessLevel.User,
        Fields =
        [
            new FieldDefinition { Name = "ItemId", Type = "String" },
            new FieldDefinition { Name = "UserId", Type = "String" },
            new FieldDefinition { Name = "DepartmentId", Type = "String" },
            new FieldDefinition { Name = "Name", Type = "String" },
            new FieldDefinition { Name = "Title", Type = "String" },
            new FieldDefinition { Name = "Salary", Type = "Int", ReadAccessLevel = SchemaAccessLevel.Custom },
        ],
    };

    private static SchemaDefinition BadgeSchema() => new()
    {
        ItemId = BadgeId,
        SchemaName = "AccessBadge",
        CollectionName = Badges,
        SchemaType = SchemaType.Entity,
        ReadAccessLevel = SchemaAccessLevel.Custom,
        WriteAccessLevel = SchemaAccessLevel.User,
        EditAccessLevel = SchemaAccessLevel.User,
        DeleteAccessLevel = SchemaAccessLevel.User,
        Fields =
        [
            new FieldDefinition { Name = "ItemId", Type = "String" },
            new FieldDefinition { Name = "Label", Type = "String" },
            new FieldDefinition { Name = "OwnerId", Type = "String" },
        ],
    };

    private static SchemaDefinition DeskSchema() => new()
    {
        ItemId = DeskId,
        SchemaName = "Desk",
        CollectionName = Desks,
        SchemaType = SchemaType.Entity,
        ReadAccessLevel = SchemaAccessLevel.Custom,
        WriteAccessLevel = SchemaAccessLevel.User,
        EditAccessLevel = SchemaAccessLevel.User,
        DeleteAccessLevel = SchemaAccessLevel.User,
        Fields =
        [
            new FieldDefinition { Name = "ItemId", Type = "String" },
            new FieldDefinition { Name = "Label", Type = "String" },
            new FieldDefinition { Name = "OwnerId", Type = "String" },
        ],
    };

    private static List<DataAccessPolicy> Policies() =>
    [
        Policy("employee-same-department", EmployeeId, "Employee", PolicyType.RLS, [], SameDepartment()),
        Policy("employee-edit-same-department", EmployeeId, "Employee", PolicyType.RLS, [], SameDepartment(), operation: PolicyOperation.EDIT),
        Policy("employee-hr-reads-all", EmployeeId, "Employee", PolicyType.RLS, [], Group(IsHr())),
        Policy("employee-salary-hr", EmployeeId, "Employee", PolicyType.CLS, ["Salary"], Group(IsHr())),
        Policy("desk-owner-is-employee", DeskId, "Desk", PolicyType.RLS, [], Group(new PolicyRule
        {
            LeftSource = ConditionSource.SCHEMA_FIELD,
            LeftOperand = "OwnerId",
            Operator = PolicyOperator.EXISTS_IN,
            Reference = new PolicyReference { SchemaName = "Employee", FieldName = "UserId" },
        })),
        Policy("badge-everyone", BadgeId, "AccessBadge", PolicyType.RLS, [], Group(new PolicyRule
        {
            LeftSource = ConditionSource.AUTH,
            LeftOperand = "UserId",
            Operator = PolicyOperator.IS_NOT_NULL,
        })),
        // Deny policies are never resolved (a rule that never matches would lift the deny), so this one reaches
        // evaluation unresolved: the backstop refuses the request.
        Policy("badge-deny", BadgeId, "AccessBadge", PolicyType.RLS, [], Group(new PolicyRule
        {
            LeftSource = ConditionSource.SCHEMA_FIELD,
            LeftOperand = "OwnerId",
            Operator = PolicyOperator.EXISTS_IN,
            Reference = new PolicyReference { SchemaName = "Employee", FieldName = "UserId" },
        }), isAllow: false),
    ];

    /// <summary>The design's rule: DepartmentId EXISTS_IN Employee.DepartmentId WHERE UserId = Auth.UserId.</summary>
    private static PolicyRuleGroup SameDepartment() => Group(new PolicyRule
    {
        LeftSource = ConditionSource.SCHEMA_FIELD,
        LeftOperand = "DepartmentId",
        Operator = PolicyOperator.EXISTS_IN,
        Reference = new PolicyReference
        {
            SchemaName = "Employee",
            FieldName = "DepartmentId",
            Filter = Group(new PolicyRule
            {
                LeftSource = ConditionSource.SCHEMA_FIELD,
                LeftOperand = "UserId",
                Operator = PolicyOperator.EQUAL,
                RightSource = ConditionSource.AUTH,
                RightOperand = "UserId",
            }),
        },
    });

    private static PolicyRule IsHr() => new()
    {
        LeftSource = ConditionSource.AUTH,
        LeftOperand = "permissions",
        Operator = PolicyOperator.CONTAIN,
        RightSource = ConditionSource.STATIC_VALUE,
        StaticValue = HrPermission,
    };

    private static PolicyRuleGroup Group(params PolicyRule[] rules) =>
        new() { LogicalOperator = PolicyLogicalOperator.AND, Rules = [.. rules], NestedGroups = [] };

    private static DataAccessPolicy Policy(
        string id, string schemaId, string schemaName, PolicyType type, string[] fields, PolicyRuleGroup group,
        bool isAllow = true, PolicyOperation operation = PolicyOperation.READ) => new()
    {
        ItemId = id,
        PolicyName = id,
        SchemaId = schemaId,
        SchemaName = schemaName,
        PolicyType = type,
        Operation = operation,
        FieldNames = fields,
        RuleGroup = group,
        IsAllowPolicy = isAllow,
        Priority = 1,
    };
}
