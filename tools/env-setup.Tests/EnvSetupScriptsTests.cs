using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;

namespace EnvSetup.Tests;

[Collection("Mongosh")]
public class HealthPingRowsTests(MongoshFixture mongo)
{
    private const string Script = "env-setup/health-ping-rows.js";

    private static FilterDefinition<BsonDocument> ByName(string name) => Builders<BsonDocument>.Filter.Eq("ServiceName", name);

    [Fact]
    public void Adds_a_row_for_the_new_service_copied_from_the_blocks_os_row()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.HealthRows(mongo.Client, root, Seed.OldHealthServices);
        var source = Seed.Collection(mongo.Client, root, "BlocksServicesHealthConfigurations").Find(ByName("blocks-os")).Single();

        var result = mongo.Run(Script, root);

        result.ExitCode.Should().Be(0, result.Output);
        var rows = Seed.Collection(mongo.Client, root, "BlocksServicesHealthConfigurations");
        var added = rows.Find(ByName(Seed.NewService)).Single();
        added["Endpoint"].Should().Be(source["Endpoint"]);
        added["HealthCheckEnabled"].AsBoolean.Should().BeTrue();
        added["PingIntervalSeconds"].Should().Be(source["PingIntervalSeconds"]);
        added["_id"].Should().NotBe(source["_id"]);
        rows.CountDocuments(FilterDefinition<BsonDocument>.Empty).Should().Be(Seed.OldHealthServices.Length + 1);
    }

    [Fact]
    public void Running_it_twice_leaves_the_same_data_and_keeps_a_changed_row()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.HealthRows(mongo.Client, root, Seed.OldHealthServices);
        mongo.Run(Script, root).ExitCode.Should().Be(0);
        var rows = Seed.Collection(mongo.Client, root, "BlocksServicesHealthConfigurations");
        rows.UpdateOne(ByName(Seed.NewService), Builders<BsonDocument>.Update.Set("PingIntervalSeconds", 300));
        var first = Seed.Dump(mongo.Client, root);

        var second = mongo.Run(Script, root);

        second.ExitCode.Should().Be(0, second.Output);
        Seed.Dump(mongo.Client, root).Should().Be(first, "a row an operator tuned is not overwritten");
    }

    [Fact]
    public void A_missing_blocks_os_row_fails_and_adds_nothing()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.HealthRows(mongo.Client, root, "blocks-data");

        var result = mongo.Run(Script, root);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("blocks-os");
        Seed.Collection(mongo.Client, root, "BlocksServicesHealthConfigurations").Find(ByName(Seed.NewService)).Any().Should().BeFalse();
    }

    [Fact]
    public void Disabling_the_old_rows_keeps_them_and_leaves_the_new_row_on_and_is_repeatable()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.HealthRows(mongo.Client, root, Seed.OldHealthServices);
        mongo.Run(Script, root).ExitCode.Should().Be(0);
        var env = new Dictionary<string, string> { ["DISABLE_OLD_SERVICES"] = "true" };

        var once = mongo.Run(Script, root, env);
        var afterOnce = Seed.Dump(mongo.Client, root);
        var twice = mongo.Run(Script, root, env);

        once.ExitCode.Should().Be(0, once.Output);
        twice.ExitCode.Should().Be(0, twice.Output);
        Seed.Dump(mongo.Client, root).Should().Be(afterOnce);
        var rows = Seed.Collection(mongo.Client, root, "BlocksServicesHealthConfigurations");
        foreach (var old in Seed.OldHealthServices)
        {
            rows.Find(ByName(old)).Single()["HealthCheckEnabled"].AsBoolean.Should().BeFalse(old);
        }

        rows.Find(ByName(Seed.NewService)).Single()["HealthCheckEnabled"].AsBoolean.Should().BeTrue();
    }
}

[Collection("Mongosh")]
public class LocalizationPermissionsTests(MongoshFixture mongo)
{
    private const string Script = "env-setup/localization-permissions.js";

    private static IMongoCollection<BsonDocument> Permissions(MongoshFixture m, string db) => Seed.Collection(m.Client, db, "Permissions");

    [Fact]
    public void Seeds_the_thirty_rows_into_every_enabled_tenant_with_a_permissions_collection()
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

        var result = mongo.Run(Script, root);

        result.ExitCode.Should().Be(0, result.Output);
        foreach (var db in new[] { a, b })
        {
            Permissions(mongo, db).CountDocuments(new BsonDocument("Resource", new BsonDocument("$regex", "^blocks-localization::"))).Should().Be(30);
            Permissions(mongo, db).CountDocuments(new BsonDocument("Resource", "blocks-iam::something")).Should().Be(1, "other rows stay");
        }

        Permissions(mongo, disabled).CountDocuments(new BsonDocument("Resource", new BsonDocument("$regex", "^blocks-localization::"))).Should().Be(0);
        mongo.Client.ListDatabaseNames().ToList().Should().NotContain(noPermissions, "a tenant without a Permissions collection is skipped, not created");
        result.Output.Should().Contain("d").And.Contain("skipped");
    }

    [Fact]
    public void Running_it_twice_leaves_the_same_data()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenantDb = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "a", tenantDb);
        mongo.Run(Script, root).ExitCode.Should().Be(0);
        var first = Seed.Dump(mongo.Client, tenantDb);

        var second = mongo.Run(Script, root);

        second.ExitCode.Should().Be(0, second.Output);
        Seed.Dump(mongo.Client, tenantDb).Should().Be(first);
    }

    [Fact]
    public void A_row_whose_roles_were_assigned_keeps_them_while_a_changed_name_is_restored()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenantDb = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "a", tenantDb);
        mongo.Run(Script, root).ExitCode.Should().Be(0);
        var permissions = Permissions(mongo, tenantDb);
        var row = Seed.LocalizationPermissionRows()[0];
        var id = row["_id"];
        permissions.UpdateOne(new BsonDocument("_id", id), Builders<BsonDocument>.Update.Set("Roles", new BsonArray { "admin" }).Set("Name", "Renamed by hand"));

        var result = mongo.Run(Script, root);

        result.ExitCode.Should().Be(0, result.Output);
        var after = permissions.Find(new BsonDocument("_id", id)).Single();
        after["Roles"].AsBsonArray.Select(v => v.AsString).Should().Equal("admin");
        after["Name"].Should().Be(row["Name"]);
    }

    [Fact]
    public void Tenants_can_be_limited_by_id()
    {
        var root = MongoshFixture.NewDatabaseName();
        var a = MongoshFixture.NewDatabaseName();
        var b = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "a", a);
        Seed.Tenant(mongo.Client, root, "b", b);

        mongo.Run(Script, root, new Dictionary<string, string> { ["TENANT_IDS"] = "b" }).ExitCode.Should().Be(0);

        Permissions(mongo, a).CountDocuments(new BsonDocument("Resource", new BsonDocument("$regex", "^blocks-localization::"))).Should().Be(0);
        Permissions(mongo, b).CountDocuments(new BsonDocument("Resource", new BsonDocument("$regex", "^blocks-localization::"))).Should().Be(30);
    }
}

[Collection("Mongosh")]
public class PreflightTests(MongoshFixture mongo)
{
    private const string Script = "env-setup/preflight.js";

    [Fact]
    public void An_empty_root_database_lists_every_missing_item()
    {
        var root = MongoshFixture.NewDatabaseName();

        var result = mongo.Run(Script, root);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("MISSING secret-document").And.Contain("blocks-secret-os-net-react");
        result.Output.Should().Contain("MISSING health-ping-row").And.Contain("blocks-os-net-react");
        result.Output.Should().Contain("MISSING actions");
        result.Output.Should().Contain("MISSING lmt-archive-restore-configuration").And.Contain("LmtArchiveRestoreConfigurations");
        result.Output.Should().Contain("MISSING allowlist-twins");
    }

    [Fact]
    public void A_seeded_root_database_reports_nothing()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.EverythingForPreflight(mongo.Client, root, MongoshFixture.NewDatabaseName());

        var result = mongo.Run(Script, root);

        result.ExitCode.Should().Be(0, result.Output);
        result.Output.Should().NotContain("MISSING");
        result.Output.Should().Contain("preflight clean");
    }

    [Fact]
    public void Only_what_is_missing_is_listed_and_no_secret_value_is_printed()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenantDb = MongoshFixture.NewDatabaseName();
        Seed.EverythingForPreflight(mongo.Client, root, tenantDb);
        Seed.Collection(mongo.Client, root, "BlocksServicesHealthConfigurations").DeleteMany(new BsonDocument("ServiceName", Seed.NewService));
        Seed.Collection(mongo.Client, root, "KeyValueStores").DeleteMany(new BsonDocument("Key", "blocks-secret-os-net-react"));
        Seed.SecretDocument(mongo.Client, root, complete: false);

        var result = mongo.Run(Script, root);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("MISSING health-ping-row");
        result.Output.Should().Contain("MISSING secret-key").And.Contain("AzureAIEncryptionKey").And.Contain("DataGateway");
        result.Output.Should().NotContain("MISSING actions").And.NotContain("MISSING allowlist-twins").And.NotContain("MISSING secret-document");
        result.Output.Should().NotContain(Seed.SecretValueThatMustNeverBePrinted);
    }

    [Fact]
    public void A_missing_allow_list_twin_and_missing_localization_permissions_are_listed()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenantDb = MongoshFixture.NewDatabaseName();
        Seed.EverythingForPreflight(mongo.Client, root, tenantDb);
        Seed.Collection(mongo.Client, root, "IdentityConfigurations").UpdateOne(
            FilterDefinition<BsonDocument>.Empty,
            Builders<BsonDocument>.Update.Set("AllowedApis", new BsonArray { "/api/Project/Create", "/api/os/Project/Create", "/api/Log/GetLogs" }));
        Seed.Collection(mongo.Client, tenantDb, "Permissions").DeleteMany(new BsonDocument("Resource", new BsonDocument("$regex", "^blocks-localization::").Add("$options", "i")));

        var result = mongo.Run(Script, root);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("MISSING allowlist-twins").And.Contain("/api/os/Log/GetLogs");
        result.Output.Should().Contain("MISSING localization-permissions").And.Contain("tenant-a").And.Contain("30");
    }

    [Fact]
    public void It_changes_nothing()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenantDb = MongoshFixture.NewDatabaseName();
        mongo.Run(Script, root).ExitCode.Should().Be(1);
        mongo.Client.ListDatabaseNames().ToList().Should().NotContain(root, "an empty root database stays absent");

        Seed.Tenant(mongo.Client, root, "tenant-a", tenantDb);
        Seed.AllowList(mongo.Client, root, "/api/Project/Create");
        Seed.HealthRows(mongo.Client, root, "blocks-os");
        var before = Seed.Dump(mongo.Client, root) + "\n" + Seed.Dump(mongo.Client, tenantDb);

        mongo.Run(Script, root).ExitCode.Should().Be(1);

        (Seed.Dump(mongo.Client, root) + "\n" + Seed.Dump(mongo.Client, tenantDb)).Should().Be(before);
    }
}
