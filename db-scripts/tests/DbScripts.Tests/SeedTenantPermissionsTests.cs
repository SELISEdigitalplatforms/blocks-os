using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;

namespace DbScripts.Tests;

/// <summary>seed-tenant-permissions.js: insert-only permission rows in every enabled tenant on the root's cluster.</summary>
[Collection("Mongosh")]
public class SeedTenantPermissionsTests(MongoshFixture mongo)
{
    private const string Script = "seed-tenant-permissions.js";
    private static readonly BsonDocument SeedRows = new("Resource", new BsonDocument("$regex", "^fake-area::"));

    private static IMongoCollection<BsonDocument> Permissions(MongoshFixture m, string db) => Seed.Collection(m.Client, db, "Permissions");

    private ScriptResult Run(string root, IDictionary<string, string>? env = null, bool apply = true, string? expectedDb = null, string? expectedHost = null)
    {
        var all = new Dictionary<string, string>(env ?? new Dictionary<string, string>());
        all.TryAdd("SEED_FILE", mongo.PutFile(MongoshFixture.Fixture("tenant-permissions.seed.json")));
        return mongo.Run(Script, root, all, apply, expectedDb, expectedHost);
    }

    [Fact]
    public void Seeds_the_rows_into_every_enabled_tenant_with_a_permissions_collection()
    {
        var root = MongoshFixture.NewDatabaseName();
        var a = MongoshFixture.NewDatabaseName();
        var b = MongoshFixture.NewDatabaseName();
        var disabled = MongoshFixture.NewDatabaseName();
        var noPermissions = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "a", a);
        Seed.Tenant(mongo.Client, root, "b", b);
        Seed.Tenant(mongo.Client, root, "c", disabled, disabled: true);
        Seed.Tenant(mongo.Client, root, "d", noPermissions, withPermissions: false);

        var result = Run(root);

        result.ExitCode.Should().Be(0, result.Output);
        foreach (var db in new[] { a, b })
        {
            Permissions(mongo, db).CountDocuments(SeedRows).Should().Be(4);
            Permissions(mongo, db).CountDocuments(new BsonDocument("Resource", "blocks-iam::something")).Should().Be(1, "other rows stay");
        }

        Permissions(mongo, disabled).CountDocuments(SeedRows).Should().Be(0);
        mongo.Client.ListDatabaseNames().ToList().Should().NotContain(noPermissions, "a tenant without a Permissions collection is skipped, not created");
        result.Output.Should().Contain("tenant d: skipped").And.Contain("tenant a: added 4, already there 0")
            .And.Contain("seed-tenant-permissions: 2 tenants done, 0 failed; 8 rows added, 0 already there");
    }

    [Fact]
    public void An_inserted_row_has_the_stored_types_enum_ints_and_dates()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenantDb = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "a", tenantDb);

        Run(root).ExitCode.Should().Be(0);

        // Genesis ResourceType: None 0, Endpoint 1, FrontendAction 2. PermissionSeverity: None 0, Critical 1, High 2, Medium 3, Low 4.
        var severities = new Dictionary<string, int> { ["None"] = 0, ["Critical"] = 1, ["High"] = 2, ["Medium"] = 3, ["Low"] = 4 };
        foreach (var row in Seed.PermissionRows())
        {
            var stored = Permissions(mongo, tenantDb).Find(new BsonDocument("_id", row["_id"])).Single();
            stored["Type"].BsonType.Should().Be(BsonType.Int32);
            stored["Type"].AsInt32.Should().Be(1);
            stored["PermissionSeverity"].BsonType.Should().Be(BsonType.Int32);
            stored["PermissionSeverity"].AsInt32.Should().Be(severities[row["PermissionSeverity"].AsString]);
            stored["CreatedDate"].BsonType.Should().Be(BsonType.DateTime);
            stored["CreatedDate"].ToUniversalTime().Should().Be(new DateTime(2026, 1, 2, 3, 4, 5, 678, DateTimeKind.Utc));
            stored["LastUpdatedDate"].BsonType.Should().Be(BsonType.DateTime);
            stored["Roles"].AsBsonArray.Should().BeEmpty();
            stored["Resource"].Should().Be(row["Resource"]);
            stored["IsBuiltIn"].AsBoolean.Should().BeTrue();
        }
    }

    [Fact]
    public void It_only_inserts_an_archived_row_an_edited_description_and_an_int_type_are_left_as_they_are()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenantDb = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "a", tenantDb);
        Run(root).ExitCode.Should().Be(0);
        var permissions = Permissions(mongo, tenantDb);
        var rows = Seed.PermissionRows();
        permissions.UpdateOne(new BsonDocument("_id", rows[0]["_id"]), Builders<BsonDocument>.Update.Set("IsArchived", true));
        permissions.UpdateOne(new BsonDocument("_id", rows[1]["_id"]), Builders<BsonDocument>.Update.Set("Description", "Edited by an admin").Set("Name", "Renamed").Set("Roles", new BsonArray { "admin" }));
        permissions.UpdateOne(new BsonDocument("_id", rows[2]["_id"]), Builders<BsonDocument>.Update.Set("PermissionSeverity", 4));
        var before = Seed.Dump(mongo.Client, tenantDb);

        var result = Run(root);

        result.ExitCode.Should().Be(0, result.Output);
        result.Output.Should().Contain("tenant a: added 0, already there 4");
        Seed.Dump(mongo.Client, tenantDb).Should().Be(before);
        permissions.Find(new BsonDocument("_id", rows[0]["_id"])).Single()["IsArchived"].AsBoolean.Should().BeTrue();
        permissions.Find(new BsonDocument("_id", rows[1]["_id"])).Single()["Description"].AsString.Should().Be("Edited by an admin");
    }

    [Fact]
    public void A_missing_row_is_inserted_next_to_rows_that_exist_and_its_line_names_its_id()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenantDb = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "a", tenantDb);
        Run(root).ExitCode.Should().Be(0);
        var row = Seed.PermissionRows()[3];
        Permissions(mongo, tenantDb).DeleteOne(new BsonDocument("_id", row["_id"]));

        var result = Run(root);

        result.ExitCode.Should().Be(0, result.Output);
        Permissions(mongo, tenantDb).CountDocuments(SeedRows).Should().Be(4);
        result.Output.Should().Contain("added a " + tenantDb + ": " + row["Resource"].AsString + " (" + row["_id"].AsString + ")")
            .And.Contain("tenant a: added 1, already there 3");
    }

    [Fact]
    public void A_row_with_another_id_but_the_same_Resource_and_OrganizationId_counts_as_present()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenantDb = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "a", tenantDb);
        var row = Seed.PermissionRows()[0];
        Permissions(mongo, tenantDb).InsertOne(new BsonDocument { { "_id", "admin-made" }, { "Resource", row["Resource"] }, { "OrganizationId", "default" } });

        var result = Run(root);

        result.ExitCode.Should().Be(0, result.Output);
        Permissions(mongo, tenantDb).CountDocuments(new BsonDocument("Resource", row["Resource"])).Should().Be(1);
        result.Output.Should().Contain("tenant a: added 3, already there 1");
    }

    [Fact]
    public void Without_APPLY_nothing_is_written()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenantDb = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "a", tenantDb);
        var before = Seed.Dump(mongo.Client, tenantDb);

        var result = Run(root, apply: false);

        result.ExitCode.Should().Be(0, result.Output);
        Seed.Dump(mongo.Client, tenantDb).Should().Be(before);
        result.Output.Should().Contain("tenant a: would add 4, already there 0").And.Contain("(dry run: nothing written)");
    }

    [Theory]
    [InlineData("some_other_db", null, "EXPECTED_DB")]
    [InlineData("", null, "EXPECTED_DB")]
    [InlineData(null, "other-cluster.example.net", "EXPECTED_HOST")]
    [InlineData(null, "", "EXPECTED_HOST")]
    public void A_wrong_or_missing_EXPECTED_DB_or_EXPECTED_HOST_refuses(string? expectedDb, string? expectedHost, string named)
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenantDb = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "a", tenantDb);
        var before = Seed.Dump(mongo.Client, tenantDb);

        var result = Run(root, expectedDb: expectedDb, expectedHost: expectedHost);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain(named);
        Seed.Dump(mongo.Client, tenantDb).Should().Be(before);
    }

    [Fact]
    public void Tenants_can_be_limited_by_id()
    {
        var root = MongoshFixture.NewDatabaseName();
        var a = MongoshFixture.NewDatabaseName();
        var b = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "a", a);
        Seed.Tenant(mongo.Client, root, "b", b);

        Run(root, new Dictionary<string, string> { ["TENANT_IDS"] = "b" }).ExitCode.Should().Be(0);

        Permissions(mongo, a).CountDocuments(SeedRows).Should().Be(0);
        Permissions(mongo, b).CountDocuments(SeedRows).Should().Be(4);
    }

    [Fact]
    public void A_tenant_on_another_cluster_fails_the_run_unless_it_is_listed_in_SKIP_TENANTS_and_is_never_written()
    {
        var root = MongoshFixture.NewDatabaseName();
        var local = MongoshFixture.NewDatabaseName();
        var remote = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "local", local);
        Seed.Tenant(mongo.Client, root, "remote", remote, connectionString: "mongodb://other-cluster.example.net:27017/?tls=true");

        var failing = Run(root);

        failing.ExitCode.Should().Be(1);
        failing.Output.Should().Contain("remote").And.Contain("another cluster").And.Contain("SKIP_TENANTS").And.Contain("failed tenants: remote");
        failing.Output.Should().NotContain("other-cluster.example.net", "connection strings are never printed");
        Permissions(mongo, local).CountDocuments(SeedRows).Should().Be(4, "the other tenants are still done");
        Permissions(mongo, remote).CountDocuments(SeedRows).Should().Be(0);

        var skipped = Run(root, new Dictionary<string, string> { ["SKIP_TENANTS"] = "remote" });

        skipped.ExitCode.Should().Be(0, skipped.Output);
        skipped.Output.Should().Contain("tenant remote: skipped (listed in SKIP_TENANTS)");
    }

    [Fact]
    public void A_tenant_whose_connection_string_is_missing_counts_as_another_cluster()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenantDb = MongoshFixture.NewDatabaseName();
        var tenant = Seed.Tenant(mongo.Client, root, "a", tenantDb);
        Seed.Collection(mongo.Client, root, "Tenants").UpdateOne(new BsonDocument("_id", tenant["_id"]), Builders<BsonDocument>.Update.Unset("DbConnectionString"));

        var result = Run(root);

        result.ExitCode.Should().Be(1);
        Permissions(mongo, tenantDb).CountDocuments(SeedRows).Should().Be(0);
    }

    // Tenant DB connection strings are encrypted at rest (enc:v1:...); the script holds no key and must say so.
    [Fact]
    public void A_tenant_whose_connection_string_is_encrypted_fails_with_a_clear_message()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenantDb = MongoshFixture.NewDatabaseName();
        var tenant = Seed.Tenant(mongo.Client, root, "a", tenantDb);
        Seed.Collection(mongo.Client, root, "Tenants").UpdateOne(new BsonDocument("_id", tenant["_id"]),
            Builders<BsonDocument>.Update.Set("DbConnectionString", "enc:v1:t1:c2VjcmV0LXZhbHVlLW5vdC1mb3ItbG9ncw=="));

        var result = Run(root);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("connection string is encrypted").And.NotContain("c2VjcmV0");
        Permissions(mongo, tenantDb).CountDocuments(SeedRows).Should().Be(0);
    }

    [Fact]
    public void One_tenant_failing_does_not_stop_the_others_and_the_run_ends_with_a_summary_and_exit_1()
    {
        var root = MongoshFixture.NewDatabaseName();
        var broken = MongoshFixture.NewDatabaseName();
        var good = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "broken", broken);
        Seed.Tenant(mongo.Client, root, "good", good);
        // A unique index on Name makes the insert of "Fake Delete Thing" fail when another row already has that name.
        Permissions(mongo, broken).Indexes.CreateOne(new CreateIndexModel<BsonDocument>(new BsonDocument("Name", 1), new CreateIndexOptions { Unique = true }));
        Permissions(mongo, broken).InsertOne(new BsonDocument { { "_id", "x" }, { "Name", "Fake Delete Thing" }, { "Resource", "other::x" }, { "OrganizationId", "default" } });

        var result = Run(root);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("tenant broken: failed").And.Contain("failed tenants: broken").And.Contain("1 tenants done, 1 failed");
        Permissions(mongo, good).CountDocuments(SeedRows).Should().Be(4);
    }

    [Fact]
    public void A_second_run_inserts_nothing()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenantDb = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "a", tenantDb);
        Run(root).ExitCode.Should().Be(0);
        var before = Seed.Dump(mongo.Client, tenantDb);

        var result = Run(root);

        result.ExitCode.Should().Be(0, result.Output);
        result.Output.Should().Contain("0 rows added, 4 already there");
        Seed.Dump(mongo.Client, tenantDb).Should().Be(before);
    }

    [Theory]
    [InlineData("""[ { "_id": "x", "Type": "Nope", "PermissionSeverity": "Low", "CreatedDate": "2026-01-01T00:00:00Z", "LastUpdatedDate": "2026-01-01T00:00:00Z" } ]""", "unknown Type 'Nope'")]
    [InlineData("""[ { "_id": "x", "Type": "Endpoint", "PermissionSeverity": "Huge", "CreatedDate": "2026-01-01T00:00:00Z", "LastUpdatedDate": "2026-01-01T00:00:00Z" } ]""", "unknown PermissionSeverity 'Huge'")]
    [InlineData("""[ { "_id": "x", "Type": "Endpoint", "PermissionSeverity": "Low", "CreatedDate": "soon", "LastUpdatedDate": "2026-01-01T00:00:00Z" } ]""", "'soon' is not a date")]
    [InlineData("""{ "rows": [] }""", "must hold a JSON array")]
    public void A_bad_seed_file_stops_the_run_before_any_tenant_is_written(string seed, string message)
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenantDb = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "a", tenantDb);
        var before = Seed.Dump(mongo.Client, tenantDb);

        var result = Run(root, new Dictionary<string, string> { ["SEED_FILE"] = mongo.PutFile(seed) });

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("ERROR").And.Contain(message);
        Seed.Dump(mongo.Client, tenantDb).Should().Be(before);
    }

    [Fact]
    public void A_missing_SEED_FILE_setting_is_named()
    {
        var result = mongo.Run(Script, MongoshFixture.NewDatabaseName(), new Dictionary<string, string>(), apply: false);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("SEED_FILE");
    }
}
