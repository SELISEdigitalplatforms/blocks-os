using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Services;
using DataGateway.Rest;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using StackExchange.Redis;

namespace Api.Tests.Data;

/// <summary>
/// Cross-schema access rules (EXISTS_IN / NOT_EXISTS_IN) on every kind of write, end to end through the real Api over
/// GraphQL and REST: insert, insert many, update, delete, delete many and upsert (REST only: GraphQL has no upsert, so
/// it is compared with the GraphQL insert / update it amounts to). Each kind runs from the same seed on both
/// transports; the rows each one changed (and left alone) and whether it was refused must agree.
/// <para>
/// XwTask has one lookup rule per operation, READ included: TeamId EXISTS_IN XwMember.TeamId WHERE UserId =
/// Auth.UserId. u1 is a member of team A only. A kind whose operation set (<see cref="GatewayPolicyOperations"/>)
/// misses an operation it evaluates would reach that rule unresolved and be refused (the backstop), so every allowed
/// case also proves its set. XwVault allows everyone and has a deny EDIT rule with a lookup: deny rules are never
/// resolved, so an update reaches the backstop on both transports while an insert (WRITE only) is unaffected.
/// </para>
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class CrossSchemaWriteParityTests(ApiFactory api) : IAsyncLifetime
{
    private const string TaskId = "xw-task";
    private const string MemberId = "xw-member";
    private const string VaultId = "xw-vault";
    private const string Tasks = "XwTasks";
    private const string Members = "XwMembers";
    private const string Vaults = "XwVaults";
    private const string AccessCheckFailed = "DATA_GATEWAY_ACCESS_CHECK_FAILED";

    private static readonly SemaphoreSlim PublishGate = new(1, 1);
    private static bool _published;

    public async Task InitializeAsync()
    {
        await UseDefaultDataSourceAsync();
        await PublishOnceAsync();
        await SeedAsync();
    }

    /// <summary>The data-source route goes again, so the other Api tests see the tenant as before.</summary>
    public Task DisposeAsync() => api.Services.GetRequiredService<ICacheClient>().RemoveKeyAsync(api.TenantId);

    // ---- every REST operation has its operation set ----

    [Fact]
    public void RestPolicyOperations_CoverEveryRestOperation()
    {
        foreach (var operation in Enum.GetValues<RestOperation>())
        {
            var set = RestPolicyOperations.For(operation);
            set.Should().NotBeEmpty(operation.ToString());
            var expected = operation switch
            {
                RestOperation.Get or RestOperation.GetById => GatewayPolicyOperations.Read,
                RestOperation.Insert or RestOperation.InsertMany => GatewayPolicyOperations.Insert,
                RestOperation.Update or RestOperation.UpdateMany => GatewayPolicyOperations.Update,
                RestOperation.Upsert => GatewayPolicyOperations.Upsert,
                RestOperation.Delete or RestOperation.DeleteMany => GatewayPolicyOperations.Delete,
                _ => throw new InvalidOperationException($"{operation} has no expected operation set: add it here and to RestPolicyOperations."),
            };
            set.Should().BeSameAs(expected, operation.ToString());
        }

        // Each set covers the operation it is named after, and READ wherever the call is bounded by the read rules.
        GatewayPolicyOperations.Read.Should().Equal(PolicyOperation.READ);
        GatewayPolicyOperations.Insert.Should().Equal(PolicyOperation.WRITE);
        GatewayPolicyOperations.Update.Should().BeEquivalentTo([PolicyOperation.EDIT, PolicyOperation.READ]);
        GatewayPolicyOperations.Upsert.Should().BeEquivalentTo([PolicyOperation.WRITE, PolicyOperation.EDIT, PolicyOperation.READ]);
        GatewayPolicyOperations.Delete.Should().BeEquivalentTo([PolicyOperation.DELETE, PolicyOperation.READ]);
    }

    // ---- parity per mutation kind ----

    /// <summary>The seed: two tasks of team A (u1's), one of team B.</summary>
    private static readonly string[] Seed = ["t-a1|A|Task|False", "t-a2|A|Task|False", "t-b1|B|Task|False"];

    [Theory]
    [InlineData("A", true)]
    [InlineData("B", false)]
    public async Task Insert_SameOnBothTransports(string team, bool allowed)
    {
        var graphQl = await RunGraphQlAsync($$"""mutation { insertXwTask(input: { TeamId: "{{team}}", Title: "New" }) { acknowledged itemId } }""", "insertXwTask");
        var rest = await RunRestAsync(HttpMethod.Post, "/api/data/gateway/XwTask", $$"""{ "TeamId": "{{team}}", "Title": "New" }""");

        ShouldAgree(graphQl, rest, allowed, allowed ? [.. Seed, $"new|{team}|New|False"] : Seed);
    }

    [Theory]
    [InlineData("A", "A", true)]
    [InlineData("A", "B", false)]
    [InlineData("B", "B", false)]
    public async Task InsertMany_SameOnBothTransports(string first, string second, bool allowed)
    {
        var graphQl = await RunGraphQlAsync(
            $$"""mutation { insertManyXwTask(input: [{ TeamId: "{{first}}", Title: "New" }, { TeamId: "{{second}}", Title: "New" }]) { acknowledged totalImpactedData } }""",
            "insertManyXwTask");
        var rest = await RunRestAsync(HttpMethod.Post, "/api/data/gateway/XwTask:insertMany",
            $$"""[{ "TeamId": "{{first}}", "Title": "New" }, { "TeamId": "{{second}}", "Title": "New" }]""");

        ShouldAgree(graphQl, rest, allowed, allowed ? [.. Seed, $"new|{first}|New|False", $"new|{second}|New|False"] : Seed);
    }

    [Theory]
    [InlineData("t-a1", true)]
    [InlineData("t-b1", false)]
    public async Task Update_SameOnBothTransports(string itemId, bool allowed)
    {
        var graphQl = await RunGraphQlAsync(
            $$"""mutation { updateXwTask(where: { ItemId: { eq: "{{itemId}}" } }, input: { Title: "Changed" }) { acknowledged totalImpactedData } }""",
            "updateXwTask");
        var rest = await RunRestAsync(HttpMethod.Patch, $"/api/data/gateway/XwTask/{itemId}", """{ "Title": "Changed" }""");

        ShouldAgree(graphQl, rest, allowed, allowed ? Seed.Select(row => row.StartsWith(itemId + "|", StringComparison.Ordinal) ? row.Replace("|Task|", "|Changed|") : row) : Seed);
    }

    /// <summary>
    /// The row as it will be saved must match the Edit rule too: moving u1's own task to a team u1 isn't in is
    /// refused as a validation error on both transports (REST 400), and nothing is written.
    /// </summary>
    [Fact]
    public async Task Update_MovingOutOfOwnTeam_RefusedOnBothTransports()
    {
        var graphQl = await RunGraphQlAsync(
            """mutation { updateXwTask(where: { ItemId: { eq: "t-a1" } }, input: { TeamId: "B" }) { acknowledged totalImpactedData } }""",
            "updateXwTask");
        var rest = await RunRestAsync(HttpMethod.Patch, "/api/data/gateway/XwTask/t-a1", """{ "TeamId": "B" }""");

        ShouldAgree(graphQl, rest, false, Seed);
        ShouldBeSavedRowRefusal(graphQl, rest);
    }

    [Fact]
    public async Task UpdateMany_MovingOutOfOwnTeam_RefusedOnBothTransports()
    {
        var graphQl = await RunGraphQlAsync(
            """mutation { updateManyXwTask(where: { Title: { eq: "Task" } }, input: { TeamId: "B" }) { acknowledged totalImpactedData } }""",
            "updateManyXwTask");
        var rest = await RunRestAsync(HttpMethod.Post, "/api/data/gateway/XwTask:updateMany",
            """{ "where": { "Title": { "eq": "Task" } }, "input": { "TeamId": "B" } }""");

        ShouldAgree(graphQl, rest, false, Seed);
        ShouldBeSavedRowRefusal(graphQl, rest);
        rest.Message.Should().Contain("Record t-a1: ");
    }

    [Fact]
    public async Task Upsert_ExistingRecord_MovingOutOfOwnTeam_SameAsGraphQlUpdate()
    {
        var graphQl = await RunGraphQlAsync(
            """mutation { updateXwTask(where: { ItemId: { eq: "t-a1" } }, input: { TeamId: "B", Title: "Changed" }) { acknowledged totalImpactedData } }""",
            "updateXwTask");
        var rest = await RunRestAsync(HttpMethod.Put, "/api/data/gateway/XwTask/t-a1", """{ "TeamId": "B", "Title": "Changed" }""");

        ShouldAgree(graphQl, rest, false, Seed);
        ShouldBeSavedRowRefusal(graphQl, rest);
    }

    private static void ShouldBeSavedRowRefusal(Outcome graphQl, Outcome rest)
    {
        const string expected = "You don't have permission to change TeamId to this value.";
        graphQl.Code.Should().Be("VALIDATION_ERROR", graphQl.Body);
        graphQl.Message.Should().Contain(expected, graphQl.Body);
        rest.Status.Should().Be(HttpStatusCode.BadRequest, rest.Body);
        rest.Code.Should().Be("VALIDATION_ERROR", rest.Body);
        rest.Message.Should().Contain(expected, rest.Body);
    }

    [Theory]
    [InlineData("t-a1", true)]
    [InlineData("t-b1", false)]
    public async Task Delete_SameOnBothTransports(string itemId, bool allowed)
    {
        var graphQl = await RunGraphQlAsync($$"""mutation { deleteXwTask(where: { ItemId: { eq: "{{itemId}}" } }) { acknowledged totalImpactedData } }""", "deleteXwTask");
        var rest = await RunRestAsync(HttpMethod.Delete, $"/api/data/gateway/XwTask/{itemId}");

        ShouldAgree(graphQl, rest, allowed, allowed ? Seed.Where(row => !row.StartsWith(itemId + "|", StringComparison.Ordinal)) : Seed);
    }

    [Fact]
    public async Task DeleteMany_ReachesOwnTeamOnly_SameOnBothTransports()
    {
        var graphQl = await RunGraphQlAsync("""mutation { deleteManyXwTask(where: { Title: { eq: "Task" } }) { acknowledged totalImpactedData } }""", "deleteManyXwTask");
        var rest = await RunRestAsync(HttpMethod.Post, "/api/data/gateway/XwTask:deleteMany", """{ "where": { "Title": { "eq": "Task" } } }""");

        ShouldAgree(graphQl, rest, true, ["t-b1|B|Task|False"]);
        graphQl.Impacted.Should().Be(2);
        rest.Impacted.Should().Be(2);
    }

    /// <summary>
    /// Upsert (REST only) with lookup rules on WRITE, EDIT and READ: a new record goes the insert way, an existing one
    /// the update way, and each agrees with the GraphQL mutation it amounts to.
    /// </summary>
    [Theory]
    [InlineData("t-new", "A", true)]
    [InlineData("t-new", "B", false)]
    public async Task Upsert_NewRecord_SameAsGraphQlInsert(string itemId, string team, bool allowed)
    {
        var graphQl = await RunGraphQlAsync(
            $$"""mutation { insertXwTask(input: { ItemId: "{{itemId}}", TeamId: "{{team}}", Title: "New" }) { acknowledged itemId } }""", "insertXwTask");
        var rest = await RunRestAsync(HttpMethod.Put, $"/api/data/gateway/XwTask/{itemId}", $$"""{ "TeamId": "{{team}}", "Title": "New" }""");

        ShouldAgree(graphQl, rest, allowed, allowed ? [.. Seed, $"{itemId}|{team}|New|False"] : Seed);
    }

    [Theory]
    [InlineData("t-a1", "A", true)]
    [InlineData("t-b1", "B", false)]
    public async Task Upsert_ExistingRecord_SameAsGraphQlUpdate(string itemId, string team, bool allowed)
    {
        var graphQl = await RunGraphQlAsync(
            $$"""mutation { updateXwTask(where: { ItemId: { eq: "{{itemId}}" } }, input: { TeamId: "{{team}}", Title: "Changed" }) { acknowledged totalImpactedData } }""",
            "updateXwTask");
        var rest = await RunRestAsync(HttpMethod.Put, $"/api/data/gateway/XwTask/{itemId}", $$"""{ "TeamId": "{{team}}", "Title": "Changed" }""");

        ShouldAgree(graphQl, rest, allowed, allowed ? Seed.Select(row => row.StartsWith(itemId + "|", StringComparison.Ordinal) ? row.Replace("|Task|", "|Changed|") : row) : Seed);
    }

    /// <summary>
    /// A write whose operation set includes an operation with an unresolved (deny) lookup rule: refused with the access
    /// check error on both transports, nothing written. An insert (WRITE only) doesn't evaluate that rule.
    /// </summary>
    [Fact]
    public async Task Update_UnresolvedDenyLookup_AccessCheckFailed_OnBothTransports()
    {
        const string message = "Access to XwVault couldn't be checked. Ask the project's admin to review its access rules.";

        var graphQl = await RunGraphQlAsync("""mutation { updateXwVault(where: { ItemId: { eq: "v-1" } }, input: { Label: "Changed" }) { acknowledged } }""", "updateXwVault");
        var rest = await RunRestAsync(HttpMethod.Patch, "/api/data/gateway/XwVault/v-1", """{ "Label": "Changed" }""");

        graphQl.Succeeded.Should().BeFalse(graphQl.Body);
        graphQl.Code.Should().Be(AccessCheckFailed, graphQl.Body);
        graphQl.Message.Should().Be(message);
        rest.Succeeded.Should().BeFalse(rest.Body);
        rest.Status.Should().Be(HttpStatusCode.Forbidden, rest.Body);
        rest.Code.Should().Be(AccessCheckFailed, rest.Body);
        rest.Message.Should().Be(message);
        (await VaultLabelsAsync()).Should().Equal("Safe");

        // Insert evaluates WRITE only: the EDIT deny rule isn't involved.
        var insert = await RunRestAsync(HttpMethod.Post, "/api/data/gateway/XwVault", """{ "Label": "Second" }""");
        insert.Succeeded.Should().BeTrue(insert.Body);
    }

    // ---- running one call from the seed ----

    private sealed record Outcome(bool Succeeded, string? Code, string? Message, long? Impacted, HttpStatusCode Status, string Body, List<string> State);

    private static void ShouldAgree(Outcome graphQl, Outcome rest, bool allowed, IEnumerable<string> expectedState)
    {
        var expected = expectedState.OrderBy(s => s, StringComparer.Ordinal).ToList();
        graphQl.State.Should().Equal(expected, "GraphQL: " + graphQl.Body);
        rest.State.Should().Equal(expected, "REST: " + rest.Body);
        rest.State.Should().Equal(graphQl.State);
        if (allowed)
        {
            graphQl.Succeeded.Should().BeTrue(graphQl.Body);
            rest.Succeeded.Should().BeTrue(rest.Body);
        }
        else
        {
            // Refused on both: an insert outside u1's teams is a VALIDATION_ERROR on both transports; an update or
            // delete of a row u1 can't reach is not acknowledged (GraphQL) / NOT_FOUND (REST), as for any row rule.
            // Never the backstop: the lookup rule was resolved.
            graphQl.Succeeded.Should().BeFalse(graphQl.Body);
            rest.Succeeded.Should().BeFalse(rest.Body);
            graphQl.Code.Should().NotBe(AccessCheckFailed, graphQl.Body);
            rest.Code.Should().NotBe(AccessCheckFailed, rest.Body);
            if (graphQl.Code is not null && rest.Code is not null)
                rest.Code.Should().Be(graphQl.Code, $"GraphQL: {graphQl.Body} REST: {rest.Body}");
        }
    }

    private async Task<Outcome> RunGraphQlAsync(string mutation, string field)
    {
        await SeedAsync();
        var response = await GraphQlAsync(Token("u1"), mutation);
        var error = response["errors"]?.AsArray().FirstOrDefault();
        var data = response["data"]?[field];
        var acknowledged = data?["acknowledged"]?.GetValue<bool>();
        var impacted = data?["totalImpactedData"]?.GetValue<long>();
        var succeeded = error is null && acknowledged == true;
        return new Outcome(succeeded, error?["extensions"]?["code"]?.GetValue<string>(), error?["message"]?.GetValue<string>(), impacted,
            HttpStatusCode.OK, response.ToJsonString(), await TaskStateAsync());
    }

    private async Task<Outcome> RunRestAsync(HttpMethod method, string path, string? body = null)
    {
        await SeedAsync();
        var (status, json) = await RestAsync(method, path, Token("u1"), body);
        var ok = (int)status is >= 200 and < 300;
        var impacted = json["totalImpactedData"]?.GetValue<long>();
        var acknowledged = json["acknowledged"]?.GetValue<bool>();
        return new Outcome(ok && acknowledged != false, ok ? null : json["code"]?.GetValue<string>(), ok ? null : json["detail"]?.GetValue<string>(),
            impacted, status, $"{(int)status} {json.ToJsonString()}", await TaskStateAsync());
    }

    /// <summary>
    /// The tasks as "id|team|title|deleted", sorted; a record the call created is "new" (its id is generated), a
    /// soft-deleted one is left out (hard and soft deletes read the same).
    /// </summary>
    private async Task<List<string>> TaskStateAsync()
    {
        var rows = await api.RootDatabase.GetCollection<BsonDocument>(Tasks).Find(FilterDefinition<BsonDocument>.Empty).ToListAsync();
        return rows
            .Where(row => !(row.TryGetValue("IsDeleted", out var deleted) && deleted.IsBoolean && deleted.AsBoolean))
            .Select(row =>
            {
                var id = row["_id"].ToString()!;
                return $"{(id.StartsWith("t-", StringComparison.Ordinal) ? id : "new")}|{row.GetValue("TeamId", BsonNull.Value)}|{row.GetValue("Title", BsonNull.Value)}|False";
            })
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();
    }

    private async Task<List<string>> VaultLabelsAsync() =>
        (await api.RootDatabase.GetCollection<BsonDocument>(Vaults).Find(new BsonDocument("_id", "v-1")).ToListAsync())
        .Select(d => d["Label"].AsString).ToList();

    // ---- transports ----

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

    // ---- seeding ----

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
            foreach (var schema in new[] { TaskSchema(), MemberSchema(), VaultSchema() })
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

    private async Task WaitForGraphQlSchemaAsync()
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            var response = await GraphQlAsync(Token("u1"), "{ getXwVaults(paging: { pageNo: 1, pageSize: 1 }) { pageNo } }");
            var unknownField = response["errors"]?.AsArray().Any(e => e?["message"]?.GetValue<string>().Contains("does not exist", StringComparison.Ordinal) == true) == true;
            if (!unknownField)
                return;
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("The published schema never reached GraphQL: " + response.ToJsonString());
            await Task.Delay(250);
        }
    }

    private async Task SeedAsync()
    {
        var tasks = api.RootDatabase.GetCollection<BsonDocument>(Tasks);
        await tasks.DeleteManyAsync(FilterDefinition<BsonDocument>.Empty);
        await tasks.InsertManyAsync(
        [
            Row("t-a1", ("TeamId", "A"), ("Title", "Task")),
            Row("t-a2", ("TeamId", "A"), ("Title", "Task")),
            Row("t-b1", ("TeamId", "B"), ("Title", "Task")),
        ]);

        var members = api.RootDatabase.GetCollection<BsonDocument>(Members);
        await members.DeleteManyAsync(FilterDefinition<BsonDocument>.Empty);
        await members.InsertManyAsync(
        [
            Row("m-1", ("UserId", "u1"), ("TeamId", "A")),
            Row("m-2", ("UserId", "u2"), ("TeamId", "B")),
        ]);

        var vaults = api.RootDatabase.GetCollection<BsonDocument>(Vaults);
        await vaults.DeleteManyAsync(FilterDefinition<BsonDocument>.Empty);
        await vaults.InsertOneAsync(Row("v-1", ("Label", "Safe"), ("OwnerId", "u1")));
    }

    private static BsonDocument Row(string id, params (string Name, string Value)[] values)
    {
        var row = new BsonDocument { { "_id", id }, { "ItemId", id }, { "IsDeleted", false } };
        foreach (var (name, value) in values)
            row[name] = value;
        return row;
    }

    private static SchemaDefinition Schema(string id, string name, string collection, SchemaAccessLevel level, params string[] fields) => new()
    {
        ItemId = id,
        SchemaName = name,
        CollectionName = collection,
        SchemaType = SchemaType.Entity,
        ReadAccessLevel = level,
        WriteAccessLevel = level,
        EditAccessLevel = level,
        DeleteAccessLevel = level,
        Fields = [new FieldDefinition { Name = "ItemId", Type = "String" }, .. fields.Select(f => new FieldDefinition { Name = f, Type = "String" })],
    };

    private static SchemaDefinition TaskSchema() => Schema(TaskId, "XwTask", Tasks, SchemaAccessLevel.Custom, "TeamId", "Title");

    private static SchemaDefinition MemberSchema() => Schema(MemberId, "XwMember", Members, SchemaAccessLevel.User, "UserId", "TeamId");

    private static SchemaDefinition VaultSchema() => Schema(VaultId, "XwVault", Vaults, SchemaAccessLevel.Custom, "Label", "OwnerId");

    private static List<DataAccessPolicy> Policies() =>
    [
        .. new[] { PolicyOperation.READ, PolicyOperation.WRITE, PolicyOperation.EDIT, PolicyOperation.DELETE }
            .Select(operation => Policy($"xw-task-own-team-{operation}", TaskId, "XwTask", operation, OwnTeam())),
        .. new[] { PolicyOperation.READ, PolicyOperation.WRITE, PolicyOperation.EDIT, PolicyOperation.DELETE }
            .Select(operation => Policy($"xw-vault-everyone-{operation}", VaultId, "XwVault", operation, Group(new PolicyRule
            {
                LeftSource = ConditionSource.AUTH,
                LeftOperand = "UserId",
                Operator = PolicyOperator.IS_NOT_NULL,
            }))),
        // Never resolved (a rule that never matches would lift the deny): an update reaches the backstop.
        Policy("xw-vault-deny-edit", VaultId, "XwVault", PolicyOperation.EDIT, Group(new PolicyRule
        {
            LeftSource = ConditionSource.SCHEMA_FIELD,
            LeftOperand = "OwnerId",
            Operator = PolicyOperator.EXISTS_IN,
            Reference = new PolicyReference { SchemaName = "XwMember", FieldName = "UserId" },
        }), isAllow: false),
    ];

    /// <summary>TeamId EXISTS_IN XwMember.TeamId WHERE UserId = Auth.UserId.</summary>
    private static PolicyRuleGroup OwnTeam() => Group(new PolicyRule
    {
        LeftSource = ConditionSource.SCHEMA_FIELD,
        LeftOperand = "TeamId",
        Operator = PolicyOperator.EXISTS_IN,
        Reference = new PolicyReference
        {
            SchemaName = "XwMember",
            FieldName = "TeamId",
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

    private static PolicyRuleGroup Group(params PolicyRule[] rules) =>
        new() { LogicalOperator = PolicyLogicalOperator.AND, Rules = [.. rules], NestedGroups = [] };

    private static DataAccessPolicy Policy(string id, string schemaId, string schemaName, PolicyOperation operation, PolicyRuleGroup group, bool isAllow = true) => new()
    {
        ItemId = id,
        PolicyName = id,
        SchemaId = schemaId,
        SchemaName = schemaName,
        PolicyType = PolicyType.RLS,
        Operation = operation,
        FieldNames = [],
        RuleGroup = group,
        IsAllowPolicy = isAllow,
        Priority = 1,
    };
}
