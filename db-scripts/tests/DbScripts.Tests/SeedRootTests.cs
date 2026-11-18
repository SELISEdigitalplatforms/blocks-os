using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;

namespace DbScripts.Tests;

/// <summary>seed-root.js: the seed file's parts (allowedApis, healthRows, healthChecksOff, managedServices), the guards and the output.</summary>
[Collection("Mongosh")]
public class SeedRootTests(MongoshFixture mongo)
{
    private const string Script = "seed-root.js";
    private const string ConnectionStringText = "fake-ciphertext-must-not-be-printed";

    private static IMongoCollection<BsonDocument> Health(MongoshFixture m, string root) => Seed.Collection(m.Client, root, "BlocksServicesHealthConfigurations");

    /// <summary>A root database as it is before the switch-over: the old documents, one allow-list, the old health rows.</summary>
    private string OldRoot()
    {
        var root = MongoshFixture.NewDatabaseName();
        Seed.Sources(mongo.Client, root, ("os", new BsonDocument("Salt", "fake-salt")), ("data", new BsonDocument("Salt", "fake-salt")));
        Seed.AllowList(mongo.Client, root, "api/Fake/Get");
        Seed.HealthRows(mongo.Client, root, "blocks-os", "blocks-data", "blocks-logic");
        return root;
    }

    private ScriptResult Run(string root, string? seed = null, bool apply = true, string? expectedDb = null, string? expectedHost = null)
    {
        var env = new Dictionary<string, string> { ["SEED_FILE"] = mongo.PutFile(seed ?? MongoshFixture.Fixture("root.seed.json")) };
        return mongo.Run(Script, root, env, apply, expectedDb, expectedHost);
    }

    [Fact]
    public void A_dry_run_writes_nothing_and_names_every_item_it_would_change()
    {
        var root = OldRoot();
        var before = Seed.Dump(mongo.Client, root);

        var result = Run(root, apply: false);

        result.ExitCode.Should().Be(0, result.Output);
        Seed.Dump(mongo.Client, root).Should().Be(before);
        result.Output.Should()
            .Contain("would add        allowedApis: api/os/Fake/Get")
            .And.Contain("would add        allowedApis: api/data/Fake/Save")
            .And.Contain("would add        healthRows: blocks-os-net-react")
            .And.Contain("would add        managedServices: SB-FAKE0001")
            .And.Contain("would add        secret document: blocks-secret-os-net-react")
            .And.Contain("would switch off healthChecksOff: blocks-os")
            .And.Contain("would switch off healthChecksOff: blocks-data")
            .And.Contain("seed-root: 7 would change, 0 already there, 0 refused (dry run: nothing written)");
    }

    [Fact]
    public void Apply_sets_everything_up_and_a_second_run_changes_nothing()
    {
        var root = OldRoot();

        var first = Run(root);

        first.ExitCode.Should().Be(0, first.Output);
        first.Output.Should().Contain("seed-root: 7 changed, 0 already there, 0 refused");
        Seed.AllowedApis(mongo.Client, root).Should().Equal("api/Fake/Get", "api/os/Fake/Get", "api/data/Fake/Save");
        var row = Health(mongo, root).Find(new BsonDocument("ServiceName", "blocks-os-net-react")).Single();
        row["PingIntervalSeconds"].BsonType.Should().Be(BsonType.Int32);
        row["CreatedDate"].BsonType.Should().Be(BsonType.DateTime, "the seed file is read as Extended JSON");
        row["HealthCheckEnabled"].AsBoolean.Should().BeTrue();
        Health(mongo, root).Find(new BsonDocument("ServiceName", "blocks-logic")).Single()["HealthCheckEnabled"].AsBoolean.Should().BeTrue();
        Seed.Collection(mongo.Client, root, "BlocksManagedServices").CountDocuments(new BsonDocument("ServiceId", "SB-FAKE0001")).Should().Be(1);
        Seed.SecretEntry(mongo.Client, root).Should().NotBeNull();
        var after = Seed.Dump(mongo.Client, root);

        var second = Run(root);

        second.ExitCode.Should().Be(0, second.Output);
        second.Output.Should().Contain("seed-root: 0 changed, 7 already there, 0 refused");
        Seed.Dump(mongo.Client, root).Should().Be(after);
    }

    [Theory]
    [InlineData("", null, "EXPECTED_DB")]
    [InlineData("some_other_db", null, "EXPECTED_DB")]
    [InlineData(null, "", "EXPECTED_HOST")]
    [InlineData(null, "other-cluster.example.net", "EXPECTED_HOST")]
    [InlineData(null, "127.0.0.1:27018", "EXPECTED_HOST")]
    public void Apply_is_refused_without_a_matching_EXPECTED_DB_and_EXPECTED_HOST(string? expectedDb, string? expectedHost, string named)
    {
        var root = OldRoot();
        var before = Seed.Dump(mongo.Client, root);

        var result = Run(root, expectedDb: expectedDb, expectedHost: expectedHost);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("ERROR").And.Contain(named);
        Seed.Dump(mongo.Client, root).Should().Be(before);
    }

    [Fact]
    public void A_wrong_EXPECTED_DB_is_refused_in_a_dry_run_too()
    {
        var root = OldRoot();

        var result = Run(root, apply: false, expectedDb: "some_other_db");

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("EXPECTED_DB").And.NotContain("would add");
    }

    [Fact]
    public void AllowedApis_are_added_with_addToSet_keep_the_existing_entries_and_a_second_run_adds_nothing()
    {
        var root = OldRoot();
        Seed.Collection(mongo.Client, root, "IdentityConfigurations").UpdateMany(
            FilterDefinition<BsonDocument>.Empty, new BsonDocument("$push", new BsonDocument("AllowedApis", "api/os/Fake/Get")));
        var seed = """{ "allowedApis": ["api/os/Fake/Get", "api/data/Fake/Save", "api/data/Fake/Save"] }""";

        var first = Run(root, seed);

        first.ExitCode.Should().Be(0, first.Output);
        first.Output.Should().Contain("already there    allowedApis: api/os/Fake/Get").And.Contain("added            allowedApis: api/data/Fake/Save");
        Seed.AllowedApis(mongo.Client, root).Should().Equal("api/Fake/Get", "api/os/Fake/Get", "api/data/Fake/Save");

        var second = Run(root, seed);

        second.ExitCode.Should().Be(0, second.Output);
        second.Output.Should().NotContain("added            allowedApis");
        Seed.AllowedApis(mongo.Client, root).Should().Equal("api/Fake/Get", "api/os/Fake/Get", "api/data/Fake/Save");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void AllowedApis_are_refused_unless_there_is_exactly_one_identity_document_and_the_other_items_still_run(int documents)
    {
        var root = OldRoot();
        Seed.Collection(mongo.Client, root, "IdentityConfigurations").DeleteMany(FilterDefinition<BsonDocument>.Empty);
        for (var i = 0; i < documents; i++)
        {
            Seed.AllowList(mongo.Client, root, "api/Fake/Get");
        }

        var identityBefore = Seed.Dump(mongo.Client, root).Split('\n').Where(l => l.StartsWith("IdentityConfigurations:", StringComparison.Ordinal)).ToList();

        var result = Run(root);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("refused          allowedApis: IdentityConfigurations must hold exactly one document, found " + documents);
        Seed.Dump(mongo.Client, root).Split('\n').Where(l => l.StartsWith("IdentityConfigurations:", StringComparison.Ordinal)).Should().Equal(identityBefore);
        Health(mongo, root).CountDocuments(new BsonDocument("ServiceName", "blocks-os-net-react")).Should().Be(1, "the other items are still done");
        result.Output.Should().Contain("1 refused");
    }

    [Fact]
    public void An_existing_health_row_is_never_changed()
    {
        var root = OldRoot();
        Seed.HealthRows(mongo.Client, root, "blocks-os-net-react");
        Health(mongo, root).UpdateOne(new BsonDocument("ServiceName", "blocks-os-net-react"), new BsonDocument("$set", new BsonDocument("PingIntervalSeconds", 15)));
        var before = Health(mongo, root).Find(new BsonDocument("ServiceName", "blocks-os-net-react")).Single();

        var result = Run(root, """{ "healthRows": [ { "ServiceName": "blocks-os-net-react", "PingIntervalSeconds": 60, "Endpoint": "https://other.example.test/ping" } ] }""");

        result.ExitCode.Should().Be(0, result.Output);
        result.Output.Should().Contain("already there    healthRows: blocks-os-net-react");
        Health(mongo, root).Find(new BsonDocument("ServiceName", "blocks-os-net-react")).ToList().Select(d => d.ToJson()).Should().Equal(before.ToJson());
    }

    [Fact]
    public void HealthChecksOff_switches_off_only_the_named_rows_and_keeps_them()
    {
        var root = OldRoot();
        var seed = """{ "healthChecksOff": ["blocks-os", "blocks-data"] }""";

        var first = Run(root, seed);

        first.ExitCode.Should().Be(0, first.Output);
        first.Output.Should().Contain("switched off     healthChecksOff: blocks-os").And.Contain("switched off     healthChecksOff: blocks-data");
        Health(mongo, root).Find(new BsonDocument("ServiceName", "blocks-os")).Single()["HealthCheckEnabled"].AsBoolean.Should().BeFalse();
        Health(mongo, root).Find(new BsonDocument("ServiceName", "blocks-data")).Single()["HealthCheckEnabled"].AsBoolean.Should().BeFalse();
        Health(mongo, root).Find(new BsonDocument("ServiceName", "blocks-logic")).Single()["HealthCheckEnabled"].AsBoolean.Should().BeTrue();

        var second = Run(root, seed);

        second.ExitCode.Should().Be(0, second.Output);
        second.Output.Should().Contain("already there    healthChecksOff: blocks-os (already off)");
    }

    [Fact]
    public void HealthChecksOff_for_a_service_without_a_row_is_refused()
    {
        var root = OldRoot();

        var result = Run(root, """{ "healthChecksOff": ["blocks-monitor-api"] }""");

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("refused          healthChecksOff: blocks-monitor-api: no row with this ServiceName");
    }

    [Fact]
    public void A_managed_service_is_inserted_once_by_ServiceId_and_its_connection_string_is_never_printed()
    {
        var root = OldRoot();
        Seed.Collection(mongo.Client, root, "BlocksManagedServices").InsertOne(new BsonDocument { { "_id", "existing" }, { "ServiceId", "SB-EXISTING" }, { "Name", "kept" } });
        var seed = """
            { "managedServices": [
                { "ServiceId": "SB-EXISTING", "Name": "changed", "ServiceBusConnectionString": "fake-ciphertext-must-not-be-printed" },
                { "ServiceId": "SB-NEW", "Name": "new", "ServiceBusConnectionString": "fake-ciphertext-must-not-be-printed" }
            ] }
            """;

        var first = Run(root, seed);
        var second = Run(root, seed);

        first.ExitCode.Should().Be(0, first.Output);
        first.Output.Should().Contain("already there    managedServices: SB-EXISTING").And.Contain("added            managedServices: SB-NEW");
        second.Output.Should().Contain("already there    managedServices: SB-NEW");
        var services = Seed.Collection(mongo.Client, root, "BlocksManagedServices");
        services.Find(new BsonDocument("ServiceId", "SB-EXISTING")).Single()["Name"].AsString.Should().Be("kept");
        services.CountDocuments(new BsonDocument("ServiceId", "SB-NEW")).Should().Be(1);
        (first.Output + second.Output).Should().NotContain(ConnectionStringText);
    }

    [Fact]
    public void A_refused_secret_document_does_not_stop_the_other_items()
    {
        var root = OldRoot();
        Seed.Collection(mongo.Client, root, "KeyValueStores").DeleteOne(new BsonDocument("Key", "blocks-secret-monitor"));

        var result = Run(root);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("refused          secret document").And.Contain("blocks-secret-monitor");
        Seed.AllowedApis(mongo.Client, root).Should().Contain("api/os/Fake/Get");
        Health(mongo, root).Find(new BsonDocument("ServiceName", "blocks-os")).Single()["HealthCheckEnabled"].AsBoolean.Should().BeFalse();
        result.Output.Should().Contain("seed-root: 6 changed, 0 already there, 1 refused");
    }

    [Fact]
    public void An_existing_secret_document_is_already_there_when_the_old_documents_are_gone()
    {
        var root = OldRoot();
        Run(root, "{}").ExitCode.Should().Be(0);
        Seed.Collection(mongo.Client, root, "KeyValueStores").DeleteMany(new BsonDocument("Key", new BsonDocument("$regex", "^blocks-secret-(os|data|logic|localization|monitor)$")));

        var result = Run(root, "{}");

        result.ExitCode.Should().Be(0, result.Output);
        result.Output.Should().Contain("already there    secret document: blocks-secret-os-net-react (drift not checked");
    }

    [Theory]
    [InlineData("""{ "allowedApi": ["api/os/Fake/Get"] }""", "unknown key 'allowedApi'")]
    [InlineData("""{ "healthRows": { "ServiceName": "x" } }""", "'healthRows' must be a list")]
    [InlineData("""[]""", "must hold a JSON object")]
    [InlineData("""{ "allowedApis": [ """, "is not valid JSON")]
    public void A_malformed_seed_file_stops_the_run_before_anything_is_written(string seed, string message)
    {
        var root = OldRoot();
        var before = Seed.Dump(mongo.Client, root);

        var result = Run(root, seed);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("ERROR").And.Contain(message);
        Seed.Dump(mongo.Client, root).Should().Be(before);
    }

    [Fact]
    public void A_seed_file_that_does_not_exist_is_named()
    {
        var env = new Dictionary<string, string> { ["SEED_FILE"] = "/work/no-such-seed.json" };

        var result = mongo.Run(Script, OldRoot(), env, apply: false);

        result.ExitCode.Should().Be(1);
        result.Output.Should().Contain("/work/no-such-seed.json").And.Contain("not found");
    }
}
