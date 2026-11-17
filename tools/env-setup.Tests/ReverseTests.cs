using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;

namespace EnvSetup.Tests;

/// <summary>reverse.js undoes exactly what the CHANGE lines of an apply run say, and nothing else.</summary>
[Collection("Mongosh")]
public class ReverseTests(MongoshFixture mongo)
{
    private const string Script = "env-setup/reverse.js";

    private static string ChangeLines(ScriptResult result)
        => string.Join('\n', result.Output.Split('\n').Where(l => l.StartsWith("CHANGE ", StringComparison.Ordinal)));

    private ScriptResult Reverse(string root, string changes, bool apply = true, string? expectedDb = null, string? expectedHost = null)
        => mongo.Run(Script, root, new Dictionary<string, string> { ["CHANGES_FILE"] = mongo.PutFile(changes) }, apply, expectedDb, expectedHost);

    [Fact]
    public void Allow_list_twins_apply_then_reverse_gives_back_the_original_data()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.AllowList(mongo.Client, root, "api/Project/Create", "api/Log/GetLogs", "api/Monitor/GetMonitorList");
        var original = Seed.Dump(mongo.Client, root);
        var applied = mongo.Run("allowlist-twins.js", root);
        applied.ExitCode.Should().Be(0, applied.Output);
        Seed.Dump(mongo.Client, root).Should().NotBe(original);

        var result = Reverse(root, ChangeLines(applied));

        result.ExitCode.Should().Be(0, result.Output);
        Seed.Dump(mongo.Client, root).Should().Be(original);
        result.Output.Should().Contain("REVERSE");
    }

    [Fact]
    public void Health_rows_apply_then_reverse_removes_the_new_row_and_re_enables_exactly_the_rows_that_were_disabled()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.HealthRows(mongo.Client, root, Seed.OldHealthServices);
        var rows = Seed.Collection(mongo.Client, root, "BlocksServicesHealthConfigurations");
        rows.UpdateOne(new BsonDocument("ServiceName", "blocks-data"), Builders<BsonDocument>.Update.Set("HealthCheckEnabled", false)); // off before we started
        var original = Seed.Dump(mongo.Client, root);
        var insert = mongo.Run("env-setup/health-ping-rows.js", root);
        var disable = mongo.Run("env-setup/health-ping-rows.js", root, new Dictionary<string, string> { ["DISABLE_OLD_SERVICES"] = "true" });
        insert.ExitCode.Should().Be(0, insert.Output);
        disable.ExitCode.Should().Be(0, disable.Output);

        var result = Reverse(root, ChangeLines(insert) + "\n" + ChangeLines(disable));

        result.ExitCode.Should().Be(0, result.Output);
        Seed.Dump(mongo.Client, root).Should().Be(original, "blocks-data was off before and stays off; the other four are back on; the new row is gone");
    }

    [Fact]
    public void Localization_permissions_apply_then_reverse_deletes_only_the_inserted_rows_by_db_and_id()
    {
        var root = MongoshFixture.NewDatabaseName();
        var a = MongoshFixture.NewDatabaseName();
        var b = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "a", a);
        Seed.Tenant(mongo.Client, root, "b", b);
        // tenant b already has one of the rows: it was not inserted by us and must survive the reverse
        var existing = Seed.LocalizationPermissionRows()[3];
        Seed.Collection(mongo.Client, b, "Permissions").InsertOne(existing);
        var original = Seed.Dump(mongo.Client, a) + "\n" + Seed.Dump(mongo.Client, b);
        var applied = mongo.Run("env-setup/localization-permissions.js", root);
        applied.ExitCode.Should().Be(0, applied.Output);

        var result = Reverse(root, ChangeLines(applied));

        result.ExitCode.Should().Be(0, result.Output);
        (Seed.Dump(mongo.Client, a) + "\n" + Seed.Dump(mongo.Client, b)).Should().Be(original);
    }

    [Fact]
    public void Localization_permissions_change_records_carry_the_Resource_of_the_inserted_row()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.Tenant(mongo.Client, root, "a", MongoshFixture.NewDatabaseName());

        var applied = mongo.Run("env-setup/localization-permissions.js", root);

        applied.ExitCode.Should().Be(0, applied.Output);
        var lines = ChangeLines(applied);
        foreach (var row in Seed.LocalizationPermissionRows())
        {
            lines.Should().Contain("\"Resource\":\"" + row["Resource"].AsString + "\"");
        }
    }

    [Fact]
    public void Reverse_does_not_delete_a_row_with_the_recorded_id_but_another_Resource()
    {
        var root = MongoshFixture.NewDatabaseName();
        var tenantDb = MongoshFixture.NewDatabaseName();
        var row = Seed.LocalizationPermissionRows()[0];
        var changed = row.DeepClone().AsBsonDocument;
        changed["Resource"] = "somebody-else::resource";
        Seed.Collection(mongo.Client, tenantDb, "Permissions").InsertOne(changed);
        var before = Seed.Dump(mongo.Client, tenantDb);
        var record = new BsonDocument
        {
            ["applied"] = true, ["action"] = "permission-row-inserted", ["tenantId"] = "a", ["db"] = tenantDb,
            ["collection"] = "Permissions", ["_id"] = row["_id"], ["Resource"] = row["Resource"],
        };

        var result = Reverse(root, "CHANGE " + record.ToJson());

        result.ExitCode.Should().Be(0, result.Output);
        Seed.Dump(mongo.Client, tenantDb).Should().Be(before);
    }

    [Fact]
    public void Without_APPLY_it_only_says_what_it_would_undo()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.AllowList(mongo.Client, root, "api/Project/Create");
        var applied = mongo.Run("allowlist-twins.js", root);
        var afterApply = Seed.Dump(mongo.Client, root);

        var result = Reverse(root, ChangeLines(applied), apply: false);

        result.ExitCode.Should().Be(0, result.Output);
        Seed.Dump(mongo.Client, root).Should().Be(afterApply);
        result.Output.Should().Contain("dry run").And.Contain("api/os/Project/Create");
    }

    [Fact]
    public void A_wrong_EXPECTED_DB_or_EXPECTED_HOST_refuses_and_changes_nothing()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.AllowList(mongo.Client, root, "api/Project/Create");
        var changes = ChangeLines(mongo.Run("allowlist-twins.js", root));
        var afterApply = Seed.Dump(mongo.Client, root);

        var wrongDb = Reverse(root, changes, expectedDb: "some_other_db");
        var wrongHost = Reverse(root, changes, expectedHost: "other-cluster.example.net");

        wrongDb.ExitCode.Should().Be(1);
        wrongDb.Output.Should().Contain("EXPECTED_DB");
        wrongHost.ExitCode.Should().Be(1);
        wrongHost.Output.Should().Contain("EXPECTED_HOST");
        Seed.Dump(mongo.Client, root).Should().Be(afterApply);
    }

    [Fact]
    public void A_record_it_does_not_know_stops_the_run_before_anything_is_undone()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.AllowList(mongo.Client, root, "api/Project/Create");
        var applied = mongo.Run("allowlist-twins.js", root);
        var afterApply = Seed.Dump(mongo.Client, root);

        var result = Reverse(root, ChangeLines(applied) + "\nCHANGE {\"applied\":true,\"action\":\"something-new\"}");

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("something-new");
        Seed.Dump(mongo.Client, root).Should().Be(afterApply);
    }

    [Fact]
    public void Records_of_a_dry_run_are_not_undone()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.AllowList(mongo.Client, root, "api/Project/Create");
        var dry = mongo.Run("allowlist-twins.js", root, apply: false);
        var before = Seed.Dump(mongo.Client, root);

        var result = Reverse(root, ChangeLines(dry));

        result.ExitCode.Should().Be(0, result.Output);
        Seed.Dump(mongo.Client, root).Should().Be(before);
    }
}
