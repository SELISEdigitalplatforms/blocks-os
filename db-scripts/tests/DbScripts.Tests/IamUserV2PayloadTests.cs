using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;

namespace DbScripts.Tests;

/// <summary>migrations/2026-11-25-iam-user-v2-payload: the IAM User node's new payload, written from its old keys.</summary>
[Collection("Mongosh")]
public class IamUserV2PayloadTests(MongoshFixture mongo)
{
    private const string Backup = "IamUserPayloadMigration_backup";

    /// <summary>What the new editor builds for <see cref="CreateUserParameters"/>.</summary>
    private const string CreateUserPayload = """
        {
          "organizationId": "org-1",
          "email": "a@x.io",
          "firstName": "Ann",
          "lastName": "",
          "userName": "{{ $json.user }}",
          "phoneNumber": "",
          "language": "en",
          "roles": [
            "admin",
            "user"
          ],
          "permissions": [],
          "sendMail": false,
          "notifyUser": true
        }
        """;

    private static BsonDocument CreateUserParameters() => new()
    {
        { "operation", "createUser" }, { "organizationId", "org-1" }, { "email", "a@x.io" }, { "firstName", "Ann" },
        { "lastName", "  " }, { "userName", "{{ $json.user }}" }, { "phoneNumber", BsonNull.Value }, { "language", "en" },
        { "roles", new BsonArray { "admin", " admin ", "user", "" } }, { "sendActivationMail", "False" }, { "notifyUser", BsonNull.Value },
    };

    private static BsonDocument AssignRolesParameters(string? roleMode)
    {
        var p = new BsonDocument { { "operation", "assignRoles" }, { "userId", "u-1" }, { "organizationId", "org-1" }, { "roles", new BsonArray { "admin" } } };
        if (roleMode is not null)
        {
            p["roleMode"] = roleMode;
        }

        return p;
    }

    private static BsonDocument Node(string id, BsonDocument parameters, string name = "Create", string type = "iamUser")
        => new() { { "Id", id }, { "Name", name }, { "Type", type }, { "Version", "v2" }, { "Parameters", parameters } };

    private string ScriptPath()
        => mongo.PutFile(File.ReadAllText(Path.Combine(MongoshFixture.RepoRoot(), "db-scripts", "migrations", "2026-11-25-iam-user-v2-payload", "iam-user-v2-payload.js")), ".js");

    private ScriptResult Run(string root, IDictionary<string, string>? env = null, bool apply = true, string? expectedHost = null)
        => mongo.Run(ScriptPath(), root, env, apply, expectedHost: expectedHost);

    private IMongoCollection<BsonDocument> C(string db, string name) => Seed.Collection(mongo.Client, db, name);

    /// <summary>A draft workflow holding the given nodes, the first one linked to a "Next" node that reads it.</summary>
    private string Workflow(string db, params BsonDocument[] nodes)
    {
        var id = Guid.NewGuid().ToString();
        var next = Node("next-" + id, new BsonDocument("code", "return $node[\"Create\"].json;"), "Next", "code");
        var all = new BsonArray(nodes) { next };
        C(db, "Workflows").InsertOne(new BsonDocument
        {
            { "_id", id }, { "ItemId", id }, { "Name", "WF " + id },
            { "Nodes", all }, { "Edges", new BsonArray { new BsonDocument { { "Source", nodes[0]["Id"] }, { "Target", next["Id"] } } } },
        });
        return id;
    }

    private BsonDocument ParametersIn(string db, string collection, string id, string path = "Nodes", int index = 0)
    {
        var doc = C(db, collection).Find(new BsonDocument("_id", id)).Single();
        BsonValue cur = doc;
        foreach (var part in path.Split('.'))
        {
            cur = cur.AsBsonDocument[part];
        }

        return cur.AsBsonArray[index].AsBsonDocument["Parameters"].AsBsonDocument;
    }

    private static string HashOf(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];

    [Fact]
    public void Writes_the_editors_payload_in_drafts_versions_and_open_runs_of_the_root_and_every_tenant()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenant = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "a", tenant, withPermissions: false);

        var draft = Workflow(tenant, Node("n1", CreateUserParameters()));
        var rootDraft = Workflow(root, Node("r1", CreateUserParameters()));
        C(tenant, "WorkflowVersions").InsertOne(new BsonDocument
        {
            { "_id", "v1" }, { "WorkflowId", draft },
            { "Snapshot", new BsonDocument { { "ItemId", draft }, { "Name", "WF" }, { "Nodes", new BsonArray { Node("n1", CreateUserParameters()) } }, { "Edges", new BsonArray() } } },
        });
        foreach (var (id, status) in new[] { ("pending", 2), ("failed", 5), ("completed", 4) })
        {
            C(tenant, "WorkflowExecutions").InsertOne(new BsonDocument
            {
                { "_id", id }, { "WorkflowId", draft }, { "Status", status },
                { "WorkflowSnapshot", new BsonDocument { { "Name", "WF" }, { "Nodes", new BsonArray { Node("n1", CreateUserParameters()) } } } },
            });
        }

        var result = Run(root);

        result.ExitCode.Should().Be(0, result.Output);
        var expected = CreateUserPayload.ReplaceLineEndings("\n");
        var written = new[]
        {
            ParametersIn(tenant, "Workflows", draft), ParametersIn(root, "Workflows", rootDraft),
            ParametersIn(tenant, "WorkflowVersions", "v1", "Snapshot.Nodes"),
            ParametersIn(tenant, "WorkflowExecutions", "pending", "WorkflowSnapshot.Nodes"),
            ParametersIn(tenant, "WorkflowExecutions", "failed", "WorkflowSnapshot.Nodes"),
        };
        foreach (var p in written)
        {
            p["payload"].AsString.Should().Be(expected);
            p["payloadMigratedHash"].AsString.Should().Be(HashOf(expected));
            p["email"].AsString.Should().Be("a@x.io", "the old keys stay");
            p["roles"].AsBsonArray.Count.Should().Be(4, "the old keys stay as they were");
        }

        ParametersIn(tenant, "WorkflowExecutions", "completed", "WorkflowSnapshot.Nodes").Contains("payload").Should().BeFalse("a completed run never runs again");
        ParametersIn(tenant, "Workflows", draft, index: 1).Contains("payload").Should().BeFalse("other node types are not touched");
        C(tenant, Backup).CountDocuments(FilterDefinition<BsonDocument>.Empty).Should().Be(4);
        C(root, Backup).CountDocuments(FilterDefinition<BsonDocument>.Empty).Should().Be(1);
        result.Output.Should().Contain("\"readers\":[\"Next\"]").And.Contain("(root)")
            .And.Contain("totals: 2 database(s) done, 0 failed; nodes: migrated 5,");
        result.Output.Should().NotContain("a@x.io", "parameter values are never printed");
    }

    [Fact]
    public void Reaches_a_tenant_through_its_own_connection_string_and_does_disabled_tenants_too()
    {
        var root = MongoshFixture.NewDatabaseName();
        var elsewhere = MongoshFixture.NewDatabaseName();
        var disabled = MongoshFixture.NewDatabaseName();
        // Another host name for the same server: the root's host list does not hold it.
        Seed.Tenant(mongo.Client, root, "b", elsewhere, withPermissions: false, connectionString: "mongodb://localhost:27017/?authSource=admin");
        Seed.Tenant(mongo.Client, root, "c", disabled, disabled: true, withPermissions: false);
        var a = Workflow(elsewhere, Node("n1", CreateUserParameters()));
        var b = Workflow(disabled, Node("n1", CreateUserParameters()));

        var result = Run(root);

        result.ExitCode.Should().Be(0, result.Output);
        ParametersIn(elsewhere, "Workflows", a).Contains("payload").Should().BeTrue();
        ParametersIn(disabled, "Workflows", b).Contains("payload").Should().BeTrue();
        result.Output.Should().Contain("connection localhost:27017: 1 database(s)").And.NotContain("authSource");
    }

    [Fact]
    public void A_dry_run_writes_nothing()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenant = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "a", tenant, withPermissions: false);
        Workflow(tenant, Node("n1", CreateUserParameters()));
        var before = Seed.Dump(mongo.Client, tenant);

        var result = Run(root, apply: false);

        result.ExitCode.Should().Be(0, result.Output);
        Seed.Dump(mongo.Client, tenant).Should().Be(before);
        result.Output.Should().Contain("\"action\":\"would-migrate\"").And.Contain("would-migrate 1").And.Contain("(dry run: nothing written)");
    }

    [Fact]
    public void A_rerun_is_up_to_date_refreshes_an_old_editor_edit_and_leaves_a_new_editor_save()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenant = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "a", tenant, withPermissions: false);
        var oldEdit = Workflow(tenant, Node("n1", CreateUserParameters()));
        var newEdit = Workflow(tenant, Node("n2", CreateUserParameters()));
        Run(root).ExitCode.Should().Be(0);

        Run(root).Output.Should().Contain("up-to-date 2");

        C(tenant, "Workflows").UpdateOne(new BsonDocument("_id", oldEdit), Builders<BsonDocument>.Update.Set("Nodes.0.Parameters.email", "b@x.io"));
        C(tenant, "Workflows").UpdateOne(new BsonDocument("_id", newEdit), Builders<BsonDocument>.Update.Set("Nodes.0.Parameters.payload", "{ \"email\": \"c@x.io\" }"));
        var result = Run(root);

        result.ExitCode.Should().Be(0, result.Output);
        result.Output.Should().Contain("refreshed 1").And.Contain("edited 1");
        ParametersIn(tenant, "Workflows", oldEdit)["payload"].AsString.Should().Contain("\"email\": \"b@x.io\"");
        ParametersIn(tenant, "Workflows", newEdit)["payload"].AsString.Should().Be("{ \"email\": \"c@x.io\" }");
    }

    [Fact]
    public void Assign_roles_in_add_mode_is_left_for_review_unless_replace_is_chosen()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenant = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "a", tenant, withPermissions: false);
        var add = Workflow(tenant, Node("n1", AssignRolesParameters(null)));
        var replace = Workflow(tenant, Node("n2", AssignRolesParameters("replace")));

        var result = Run(root);

        result.ExitCode.Should().Be(0, result.Output);
        result.Output.Should().Contain("\"action\":\"review\"").And.Contain("migrated 1");
        ParametersIn(tenant, "Workflows", add).Contains("payload").Should().BeFalse();
        ParametersIn(tenant, "Workflows", replace).Contains("payload").Should().BeTrue();

        Run(root, new Dictionary<string, string> { ["ASSIGN_ROLES_ADD"] = "replace" }).Output.Should().Contain("migrated 1");
        ParametersIn(tenant, "Workflows", add)["payload"].AsString.Should().Contain("\"roles\": [\n    \"admin\"\n  ]");
    }

    [Fact]
    public void Undo_puts_the_old_values_back_leaves_a_node_saved_since_and_drop_backup_removes_the_copies()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenant = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "a", tenant, withPermissions: false);
        var restored = Workflow(tenant, Node("n1", CreateUserParameters()));
        var savedSince = Workflow(tenant, Node("n2", CreateUserParameters()));
        var original = ParametersIn(tenant, "Workflows", restored);
        Run(root).ExitCode.Should().Be(0);
        C(tenant, "Workflows").UpdateOne(new BsonDocument("_id", savedSince), Builders<BsonDocument>.Update.Set("Nodes.0.Parameters.payload", "{}"));
        var undo = new Dictionary<string, string> { ["REVERSE"] = "true" };

        Run(root, undo, apply: false).Output.Should().Contain("would-restore 1").And.Contain("changed-since 1");
        var result = Run(root, undo);

        result.ExitCode.Should().Be(0, result.Output);
        result.Output.Should().Contain("restored 1").And.Contain("changed-since 1");
        ParametersIn(tenant, "Workflows", restored).ToJson().Should().Be(original.ToJson(), "the node is exactly as before");
        ParametersIn(tenant, "Workflows", savedSince)["payload"].AsString.Should().Be("{}");
        C(tenant, Backup).CountDocuments(FilterDefinition<BsonDocument>.Empty).Should().Be(1, "only the restored entry is removed");

        var drop = new Dictionary<string, string> { ["DROP_BACKUP"] = "true" };
        Run(root, drop, apply: false).Output.Should().Contain("would drop " + Backup);
        Run(root, drop).ExitCode.Should().Be(0);
        mongo.Client.GetDatabase(tenant).ListCollectionNames().ToList().Should().NotContain(Backup);
    }

    [Fact]
    public void An_unreachable_tenant_is_reported_with_its_only_tenants_line_and_the_rest_still_runs()
    {
        var root = MongoshFixture.NewDatabaseName();
        var good = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "good", good, withPermissions: false);
        Seed.Tenant(mongo.Client, root, "bad", MongoshFixture.NewDatabaseName(), withPermissions: false,
            connectionString: "mongodb://127.0.0.1:1/?serverSelectionTimeoutMS=1000&connectTimeoutMS=1000");
        var id = Workflow(good, Node("n1", CreateUserParameters()));

        var result = Run(root);

        result.ExitCode.Should().Be(1, result.Output);
        result.Output.Should().Contain("FAILED: bad").And.Contain("ONLY_TENANTS=bad");
        ParametersIn(good, "Workflows", id).Contains("payload").Should().BeTrue();
    }

    [Fact]
    public void A_write_needs_the_expected_host()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenant = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "a", tenant, withPermissions: false);
        Workflow(tenant, Node("n1", CreateUserParameters()));
        var before = Seed.Dump(mongo.Client, tenant);

        var missing = Run(root, expectedHost: string.Empty);
        var wrong = Run(root, expectedHost: "10.0.0.1");

        missing.ExitCode.Should().Be(1);
        missing.Output.Should().Contain("APPLY=true needs EXPECTED_HOST");
        wrong.ExitCode.Should().Be(1);
        wrong.Output.Should().Contain("refusing to run (wrong cluster?)");
        Seed.Dump(mongo.Client, tenant).Should().Be(before);
    }
}
