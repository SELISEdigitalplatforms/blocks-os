using System.Text.Json;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;

namespace EnvSetup.Tests;

internal static class Records
{
    public static List<JsonElement> Of(ScriptResult result)
        => result.Output.Split('\n')
            .Where(l => l.StartsWith("CHANGE ", StringComparison.Ordinal))
            .Select(l => JsonDocument.Parse(l["CHANGE ".Length..]).RootElement.Clone())
            .ToList();
}

[Collection("Mongosh")]
public class HealthPingRowsTests(MongoshFixture mongo)
{
    private const string Script = "env-setup/health-ping-rows.js";

    private static FilterDefinition<BsonDocument> ByName(string name) => Builders<BsonDocument>.Filter.Eq("ServiceName", name);

    [Fact]
    public void Adds_a_row_for_the_new_service_copied_from_the_blocks_os_row_with_a_new_item_id()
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
        added["ItemId"].AsString.Should().NotBeNullOrEmpty().And.NotBe(source["ItemId"].AsString);
        rows.CountDocuments(FilterDefinition<BsonDocument>.Empty).Should().Be(Seed.OldHealthServices.Length + 1);
        var record = Records.Of(result).Should().ContainSingle().Subject;
        record.GetProperty("action").GetString().Should().Be("health-row-inserted");
        record.GetProperty("ServiceName").GetString().Should().Be(Seed.NewService);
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
        Records.Of(second).Should().BeEmpty();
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
    public void Disabling_the_old_rows_names_each_keeps_them_and_leaves_the_new_row_on_and_is_repeatable()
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
        var disabled = Records.Of(once).Where(c => c.GetProperty("action").GetString() == "health-row-disabled")
            .Select(c => c.GetProperty("ServiceName").GetString()).ToList();
        disabled.Should().BeEquivalentTo(Seed.OldHealthServices, "every row it switches off is named");
        Records.Of(twice).Should().BeEmpty();
    }

    [Fact]
    public void ENABLE_OLD_SERVICES_switches_the_old_rows_back_on_for_a_rollback()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.HealthRows(mongo.Client, root, Seed.OldHealthServices);
        mongo.Run(Script, root, new Dictionary<string, string> { ["DISABLE_OLD_SERVICES"] = "true" }).ExitCode.Should().Be(0);

        var result = mongo.Run(Script, root, new Dictionary<string, string> { ["ENABLE_OLD_SERVICES"] = "true" });

        result.ExitCode.Should().Be(0, result.Output);
        var rows = Seed.Collection(mongo.Client, root, "BlocksServicesHealthConfigurations");
        foreach (var old in Seed.OldHealthServices)
        {
            rows.Find(ByName(old)).Single()["HealthCheckEnabled"].AsBoolean.Should().BeTrue(old);
        }

        Records.Of(result).Select(c => c.GetProperty("action").GetString()).Should().OnlyContain(a => a == "health-row-enabled");
    }

    [Fact]
    public void Asking_to_disable_and_enable_at_once_is_refused()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.HealthRows(mongo.Client, root, Seed.OldHealthServices);

        var result = mongo.Run(Script, root, new Dictionary<string, string> { ["DISABLE_OLD_SERVICES"] = "true", ["ENABLE_OLD_SERVICES"] = "true" });

        result.ExitCode.Should().Be(1);
    }

    [Fact]
    public void Without_APPLY_nothing_is_written_and_the_would_be_changes_are_recorded()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.HealthRows(mongo.Client, root, Seed.OldHealthServices);
        var before = Seed.Dump(mongo.Client, root);

        var result = mongo.Run(Script, root, new Dictionary<string, string> { ["DISABLE_OLD_SERVICES"] = "true" }, apply: false);

        result.ExitCode.Should().Be(0, result.Output);
        Seed.Dump(mongo.Client, root).Should().Be(before);
        Records.Of(result).Should().NotBeEmpty().And.OnlyContain(c => !c.GetProperty("applied").GetBoolean());
    }

    [Fact]
    public void A_wrong_EXPECTED_DB_refuses()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.HealthRows(mongo.Client, root, Seed.OldHealthServices);
        var before = Seed.Dump(mongo.Client, root);

        var result = mongo.Run(Script, root, expectedDb: "some_other_db");

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("EXPECTED_DB");
        Seed.Dump(mongo.Client, root).Should().Be(before);
    }
}

[Collection("Mongosh")]
public class LocalizationPermissionsTests(MongoshFixture mongo)
{
    private const string Script = "env-setup/localization-permissions.js";
    private static readonly BsonDocument LocalizationRows = new("Resource", new BsonDocument("$regex", "^blocks-localization::"));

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
            Permissions(mongo, db).CountDocuments(LocalizationRows).Should().Be(30);
            Permissions(mongo, db).CountDocuments(new BsonDocument("Resource", "blocks-iam::something")).Should().Be(1, "other rows stay");
        }

        Permissions(mongo, disabled).CountDocuments(LocalizationRows).Should().Be(0);
        mongo.Client.ListDatabaseNames().ToList().Should().NotContain(noPermissions, "a tenant without a Permissions collection is skipped, not created");
        result.Output.Should().Contain("skipped");
        Records.Of(result).Should().HaveCount(60).And.OnlyContain(c => c.GetProperty("action").GetString() == "permission-row-inserted");
    }

    [Fact]
    public void An_inserted_row_has_the_stored_types_enum_ints_and_dates()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenantDb = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "a", tenantDb);

        mongo.Run(Script, root).ExitCode.Should().Be(0);

        var seed = Seed.LocalizationPermissionRows();
        // Genesis ResourceType: None 0, Endpoint 1, FrontendAction 2. PermissionSeverity: None 0, Critical 1, High 2, Medium 3, Low 4.
        var severities = new Dictionary<string, int> { ["None"] = 0, ["Critical"] = 1, ["High"] = 2, ["Medium"] = 3, ["Low"] = 4 };
        foreach (var row in seed)
        {
            var stored = Permissions(mongo, tenantDb).Find(new BsonDocument("_id", row["_id"])).Single();
            stored["Type"].BsonType.Should().Be(BsonType.Int32);
            stored["Type"].AsInt32.Should().Be(1);
            stored["PermissionSeverity"].BsonType.Should().Be(BsonType.Int32);
            stored["PermissionSeverity"].AsInt32.Should().Be(severities[row["PermissionSeverity"].AsString]);
            stored["CreatedDate"].BsonType.Should().Be(BsonType.DateTime);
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
        mongo.Run(Script, root).ExitCode.Should().Be(0);
        var permissions = Permissions(mongo, tenantDb);
        var rows = Seed.LocalizationPermissionRows();
        permissions.UpdateOne(new BsonDocument("_id", rows[0]["_id"]), Builders<BsonDocument>.Update.Set("IsArchived", true));
        permissions.UpdateOne(new BsonDocument("_id", rows[1]["_id"]), Builders<BsonDocument>.Update.Set("Description", "Edited by an admin").Set("Name", "Renamed").Set("Roles", new BsonArray { "admin" }));
        permissions.UpdateOne(new BsonDocument("_id", rows[2]["_id"]), Builders<BsonDocument>.Update.Set("PermissionSeverity", 4));
        var before = Seed.Dump(mongo.Client, tenantDb);

        var result = mongo.Run(Script, root);

        result.ExitCode.Should().Be(0, result.Output);
        Seed.Dump(mongo.Client, tenantDb).Should().Be(before);
        permissions.Find(new BsonDocument("_id", rows[0]["_id"])).Single()["IsArchived"].AsBoolean.Should().BeTrue();
        permissions.Find(new BsonDocument("_id", rows[1]["_id"])).Single()["Description"].AsString.Should().Be("Edited by an admin");
        permissions.Find(new BsonDocument("_id", rows[2]["_id"])).Single()["Type"].BsonType.Should().Be(BsonType.Int32);
        Records.Of(result).Should().BeEmpty();
    }

    [Fact]
    public void A_missing_row_is_inserted_next_to_rows_that_exist_and_the_record_names_its_id()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenantDb = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "a", tenantDb);
        mongo.Run(Script, root).ExitCode.Should().Be(0);
        var row = Seed.LocalizationPermissionRows()[5];
        Permissions(mongo, tenantDb).DeleteOne(new BsonDocument("_id", row["_id"]));

        var result = mongo.Run(Script, root);

        result.ExitCode.Should().Be(0, result.Output);
        Permissions(mongo, tenantDb).CountDocuments(LocalizationRows).Should().Be(30);
        var record = Records.Of(result).Should().ContainSingle().Subject;
        record.GetProperty("_id").GetString().Should().Be(row["_id"].AsString);
        record.GetProperty("tenantId").GetString().Should().Be("a");
        record.GetProperty("db").GetString().Should().Be(tenantDb);
    }

    [Fact]
    public void Without_APPLY_nothing_is_written()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenantDb = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "a", tenantDb);
        var before = Seed.Dump(mongo.Client, tenantDb);

        var result = mongo.Run(Script, root, apply: false);

        result.ExitCode.Should().Be(0, result.Output);
        Seed.Dump(mongo.Client, tenantDb).Should().Be(before);
        Records.Of(result).Should().HaveCount(30).And.OnlyContain(c => !c.GetProperty("applied").GetBoolean());
    }

    [Fact]
    public void A_wrong_EXPECTED_DB_refuses()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenantDb = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "a", tenantDb);
        var before = Seed.Dump(mongo.Client, tenantDb);

        var result = mongo.Run(Script, root, expectedDb: "some_other_db");

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("EXPECTED_DB");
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

        mongo.Run(Script, root, new Dictionary<string, string> { ["TENANT_IDS"] = "b" }).ExitCode.Should().Be(0);

        Permissions(mongo, a).CountDocuments(LocalizationRows).Should().Be(0);
        Permissions(mongo, b).CountDocuments(LocalizationRows).Should().Be(30);
    }

    [Fact]
    public void A_tenant_on_another_cluster_fails_the_run_unless_it_is_listed_in_SKIP_TENANTS_and_is_never_written()
    {
        var root = MongoshFixture.NewDatabaseName();
        var local = MongoshFixture.NewDatabaseName();
        var remote = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "local", local);
        Seed.Tenant(mongo.Client, root, "remote", remote, connectionString: "mongodb://other-cluster.example.net:27017/?tls=true");

        var failing = mongo.Run(Script, root);

        failing.ExitCode.Should().Be(1);
        failing.Output.Should().Contain("remote").And.Contain("another cluster").And.Contain("SKIP_TENANTS");
        failing.Output.Should().NotContain("other-cluster.example.net", "connection strings are never printed");
        Permissions(mongo, local).CountDocuments(LocalizationRows).Should().Be(30, "the other tenants are still done");
        Permissions(mongo, remote).CountDocuments(LocalizationRows).Should().Be(0);

        var skipped = mongo.Run(Script, root, new Dictionary<string, string> { ["SKIP_TENANTS"] = "remote" });

        skipped.ExitCode.Should().Be(0, skipped.Output);
    }

    [Fact]
    public void A_tenant_whose_connection_string_is_missing_counts_as_another_cluster()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenantDb = MongoshFixture.NewDatabaseName();
        var tenant = Seed.Tenant(mongo.Client, root, "a", tenantDb);
        Seed.Collection(mongo.Client, root, "Tenants").UpdateOne(new BsonDocument("_id", tenant["_id"]), Builders<BsonDocument>.Update.Unset("DbConnectionString"));

        var result = mongo.Run(Script, root);

        result.ExitCode.Should().Be(1);
        Permissions(mongo, tenantDb).CountDocuments(LocalizationRows).Should().Be(0);
    }

    [Fact]
    public void One_tenant_failing_does_not_stop_the_others_and_the_run_ends_with_a_summary_and_exit_1()
    {
        var root = MongoshFixture.NewDatabaseName();
        var broken = MongoshFixture.NewDatabaseName();
        var good = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "broken", broken);
        Seed.Tenant(mongo.Client, root, "good", good);
        // A unique index on Name makes the insert of "Save Localization Key" fail when another row already has that name.
        Permissions(mongo, broken).Indexes.CreateOne(new CreateIndexModel<BsonDocument>(new BsonDocument("Name", 1), new CreateIndexOptions { Unique = true }));
        Permissions(mongo, broken).InsertOne(new BsonDocument { { "_id", "x" }, { "Name", "Save Localization Key" }, { "Resource", "other::x" }, { "OrganizationId", "default" } });

        var result = mongo.Run(Script, root);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("failed").And.Contain("broken");
        Permissions(mongo, good).CountDocuments(LocalizationRows).Should().Be(30);
    }
}

[Collection("Mongosh")]
public class PreflightTests(MongoshFixture mongo)
{
    private const string Script = "env-setup/preflight.js";

    private ScriptResult Preflight(string root, IDictionary<string, string>? env = null) => mongo.Run(Script, root, env, apply: false);

    [Fact]
    public void An_empty_root_database_lists_every_missing_item()
    {
        var root = MongoshFixture.NewDatabaseName();

        var result = Preflight(root);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("MISSING secret-document").And.Contain("blocks-secret-os-net-react");
        result.Output.Should().Contain("MISSING health-ping-row").And.Contain("blocks-os-net-react");
        result.Output.Should().Contain("MISSING actions");
        result.Output.Should().Contain("MISSING lmt-archive-restore-configuration").And.Contain("LmtArchiveRestoreConfigurations");
        result.Output.Should().Contain("MISSING allowlist-twins");
    }

    /// <summary>
    /// Rollout 3c and rollback step 2 must finish within the shortest grace period of the active heartbeat monitors
    /// (MonitorConfigurationType 1, InboundPing); the preflight reports it, read-only, without failing.
    /// </summary>
    [Fact]
    public void The_shortest_grace_of_the_active_heartbeat_monitors_is_reported()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.EverythingForPreflight(mongo.Client, root, MongoshFixture.NewDatabaseName());
        mongo.Client.GetDatabase(root).GetCollection<BsonDocument>("MonitorConfigurations").InsertMany(
        [
            new BsonDocument { { "_id", "hb-slow" }, { "IsActive", true }, { "MonitorConfigurationType", 1 }, { "IntervalInSeconds", 300 }, { "GracePeriodInSeconds", 120 } },
            new BsonDocument { { "_id", "hb-fast" }, { "IsActive", true }, { "MonitorConfigurationType", 1 }, { "IntervalInSeconds", 60 }, { "GracePeriodInSeconds", 45 } },
            new BsonDocument { { "_id", "hb-off" }, { "IsActive", false }, { "MonitorConfigurationType", 1 }, { "IntervalInSeconds", 60 }, { "GracePeriodInSeconds", 5 } },
            new BsonDocument { { "_id", "outbound" }, { "IsActive", true }, { "MonitorConfigurationType", 0 }, { "IntervalInSeconds", 60 }, { "GracePeriodInSeconds", 1 } },
        ]);

        var result = Preflight(root);

        result.ExitCode.Should().Be(0, result.Output);
        result.Output.Should().Contain("INFO heartbeat-grace: 2 active heartbeat monitors; the shortest grace period is 45 s");
        result.Output.Should().Contain("preflight clean");
    }

    [Fact]
    public void Without_heartbeat_monitors_the_preflight_says_so()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.EverythingForPreflight(mongo.Client, root, MongoshFixture.NewDatabaseName());

        var result = Preflight(root);

        result.Output.Should().Contain("INFO heartbeat-grace: no active heartbeat monitor");
    }

    [Fact]
    public void A_seeded_root_database_reports_nothing()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.EverythingForPreflight(mongo.Client, root, MongoshFixture.NewDatabaseName());

        var result = Preflight(root);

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

        var result = Preflight(root);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("MISSING health-ping-row");
        result.Output.Should().Contain("MISSING secret-key").And.Contain("AzureAIEncryptionKey").And.Contain("DataGateway");
        result.Output.Should().NotContain("MISSING actions").And.NotContain("MISSING allowlist-twins").And.NotContain("MISSING secret-document");
        result.Output.Should().NotContain(Seed.SecretValueThatMustNeverBePrinted);
    }

    [Fact]
    public void A_missing_allow_list_twin_is_compared_in_its_exact_form_after_case_folding_only()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenantDb = MongoshFixture.NewDatabaseName();
        Seed.EverythingForPreflight(mongo.Client, root, tenantDb);
        // API/OS/project/create is the twin of api/Project/Create ignoring case. '/api/os/Log/GetLogs' has a leading slash, which Genesis
        // would not match, so it is not the twin of api/Log/GetLogs.
        Seed.Collection(mongo.Client, root, "IdentityConfigurations").UpdateOne(
            FilterDefinition<BsonDocument>.Empty,
            Builders<BsonDocument>.Update.Set("AllowedApis", new BsonArray { "api/Project/Create", "API/OS/project/create", "api/Log/GetLogs", "/api/os/Log/GetLogs" }));

        var result = Preflight(root);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("MISSING allowlist-twins").And.Contain("api/os/Log/GetLogs");
        result.Output.Should().NotContain("api/os/Project/Create");
    }

    [Fact]
    public void An_api_Monitor_entry_is_reported_missing_its_twins_until_they_are_added()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenantDb = MongoshFixture.NewDatabaseName();
        Seed.EverythingForPreflight(mongo.Client, root, tenantDb);
        Seed.Collection(mongo.Client, root, "IdentityConfigurations").UpdateOne(
            FilterDefinition<BsonDocument>.Empty,
            Builders<BsonDocument>.Update.Set("AllowedApis", new BsonArray { "api/Monitor/GetMonitorList", "api/os/Project/Get" }));

        var missing = Preflight(root);

        missing.ExitCode.Should().Be(1);
        missing.Output.Should().Contain("api/monitor/Monitor/GetMonitorList").And.Contain("api/logic/Monitor/GetMonitorList");
        missing.Output.Should().NotContain("api/os/os/Project/Get").And.NotContain("api/os/Project/Get'");

        mongo.Run("allowlist-twins.js", root).ExitCode.Should().Be(0);
        var clean = Preflight(root);

        clean.ExitCode.Should().Be(0, clean.Output);
    }

    [Fact]
    public void A_tenant_with_no_permissions_collection_is_missing_unless_listed_in_SKIP_TENANTS()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenantDb = MongoshFixture.NewDatabaseName();
        Seed.EverythingForPreflight(mongo.Client, root, tenantDb);
        Seed.Tenant(mongo.Client, root, "bare", MongoshFixture.NewDatabaseName(), withPermissions: false);

        var failing = Preflight(root);
        var skipped = Preflight(root, new Dictionary<string, string> { ["SKIP_TENANTS"] = "bare" });

        failing.ExitCode.Should().Be(1);
        failing.Output.Should().Contain("MISSING localization-permissions").And.Contain("bare").And.Contain("no Permissions collection");
        skipped.ExitCode.Should().Be(0, skipped.Output);
    }

    [Fact]
    public void Several_owning_areas_each_need_a_twin()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenantDb = MongoshFixture.NewDatabaseName();
        Seed.EverythingForPreflight(mongo.Client, root, tenantDb);
        Seed.Collection(mongo.Client, root, "IdentityConfigurations").UpdateOne(
            FilterDefinition<BsonDocument>.Empty,
            Builders<BsonDocument>.Update.Set("AllowedApis", new BsonArray { "api/Health/Ping/{itemId}", "api/logic/Health/Ping/{itemId}" }));

        var result = Preflight(root);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("api/monitor/Health/Ping/{itemId}").And.NotContain("api/logic/Health/Ping/{itemId}'");
    }

    [Fact]
    public void Other_than_exactly_one_identity_configuration_document_is_missing()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.EverythingForPreflight(mongo.Client, root, MongoshFixture.NewDatabaseName());
        Seed.AllowList(mongo.Client, root, "api/Project/Create");

        var result = Preflight(root);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("MISSING allowlist-twins").And.Contain("exactly one");
    }

    [Fact]
    public void Missing_localization_permissions_are_listed_per_tenant()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenantDb = MongoshFixture.NewDatabaseName();
        Seed.EverythingForPreflight(mongo.Client, root, tenantDb);
        Seed.Collection(mongo.Client, tenantDb, "Permissions").DeleteMany(new BsonDocument("Resource", new BsonDocument("$regex", "^blocks-localization::")));

        var result = Preflight(root);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("MISSING localization-permissions").And.Contain("tenant-a").And.Contain("30");
    }

    [Fact]
    public void A_tenant_on_another_cluster_is_missing_unless_it_is_listed_in_SKIP_TENANTS()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenantDb = MongoshFixture.NewDatabaseName();
        Seed.EverythingForPreflight(mongo.Client, root, tenantDb);
        Seed.Tenant(mongo.Client, root, "remote", MongoshFixture.NewDatabaseName(), connectionString: "mongodb://other-cluster.example.net:27017/?tls=true");

        var failing = Preflight(root);
        var skipped = Preflight(root, new Dictionary<string, string> { ["SKIP_TENANTS"] = "remote" });

        failing.ExitCode.Should().Be(1);
        failing.Output.Should().Contain("MISSING localization-permissions").And.Contain("remote").And.Contain("another cluster");
        failing.Output.Should().NotContain("other-cluster.example.net");
        skipped.ExitCode.Should().Be(0, skipped.Output);
        skipped.Output.Should().Contain("preflight clean");
    }

    [Fact]
    public void It_changes_nothing_and_needs_no_EXPECTED_DB()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenantDb = MongoshFixture.NewDatabaseName();
        Preflight(root).ExitCode.Should().Be(1);
        mongo.Client.ListDatabaseNames().ToList().Should().NotContain(root, "an empty root database stays absent");

        Seed.Tenant(mongo.Client, root, "tenant-a", tenantDb);
        Seed.AllowList(mongo.Client, root, "api/Project/Create");
        Seed.HealthRows(mongo.Client, root, "blocks-os");
        var before = Seed.Dump(mongo.Client, root) + "\n" + Seed.Dump(mongo.Client, tenantDb);

        Preflight(root).ExitCode.Should().Be(1);

        (Seed.Dump(mongo.Client, root) + "\n" + Seed.Dump(mongo.Client, tenantDb)).Should().Be(before);
    }
}
