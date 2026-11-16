using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;

namespace SecretsMerge.Tests;

[Collection("Mongo")]
public class OutputTests(MongoFixture mongo) : IDisposable
{
    private const string Sentinel = "VALUE-SENTINEL";
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private readonly string _databaseName = MongoFixture.NewDatabaseName();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private IMongoDatabase Root => mongo.Client.GetDatabase(_databaseName);

    private Task SeedAsync(string key, BsonDocument value, string collection = "KeyValueStores") =>
        Root.GetCollection<BsonDocument>(collection).ReplaceOneAsync(
            new BsonDocument(collection == "Secrets" ? "SecretKey" : "Key", key),
            new BsonDocument { { collection == "Secrets" ? "SecretKey" : "Key", key }, { collection == "Secrets" ? "KeyPairs" : "Value", value } },
            new ReplaceOptions { IsUpsert = true });

    private async Task SeedAllAsync(string temperatureData = Sentinel + "-0.7")
    {
        await SeedAsync("blocks-secret-os", new BsonDocument
        {
            { "Salt", Sentinel + "-salt" }, { "NotificationServiceUrl", Sentinel + "-n" },
            { "Csp", new BsonDocument { { "default-src", Sentinel + "-csp-os" } } },
        }, "Secrets");
        await SeedAsync("blocks-secret-data", new BsonDocument
        {
            { "Salt", Sentinel + "-salt" }, { "ChatGptTemperature", temperatureData }, { "OnlyData", Sentinel + "-d" },
        }, "Secrets");
        await SeedAsync("blocks-secret-logic", new BsonDocument { { "OnlyLogic", Sentinel + "-l" } }, "Secrets");
        await SeedAsync("blocks-secret-localization", new BsonDocument
        {
            { "ChatGptTemperature", Sentinel + "-0.2" }, { "Salt", Sentinel + "-salt" },
        });
        await SeedAsync("blocks-secret-monitor", new BsonDocument
        {
            { "NotificationServiceUrl", Sentinel + "-n" },
            { "Csp", new BsonDocument { { "default-src", Sentinel + "-csp-mon" } } },
        }, "Secrets");
    }

    private string WriteResolutions(string json = """{ "ChatGptTemperature": "per-area", "Csp": "manual" }""")
    {
        var path = Path.Combine(_dir, "resolutions.json");
        File.WriteAllText(path, json);
        File.WriteAllText(Path.Combine(_dir, "per-area-readers.json"), """{ "ChatGptTemperature": ["data", "localization"] }""");
        return path;
    }

    private async Task<(int Code, string Out, string Err)> RunAsync(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var env = new Dictionary<string, string?>
        {
            ["SECRETS_MERGE_MONGO"] = mongo.ConnectionString,
            ["SECRETS_MERGE_ROOT_DB"] = _databaseName,
        };

        var code = await Cli.RunAsync([.. args, "--resolutions", WriteResolutions()], name => env.GetValueOrDefault(name), stdout, stderr);
        return (code, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public async Task Plan_write_and_check_never_print_a_value()
    {
        await SeedAllAsync();

        var plan = await RunAsync("plan");
        var write = await RunAsync("write");
        var check = await RunAsync("check");

        plan.Code.Should().Be(0);
        write.Code.Should().Be(0);
        check.Code.Should().Be(1); // the manual Csp key is not in the new document yet
        foreach (var output in new[] { plan, write, check })
        {
            output.Out.Should().NotContain(Sentinel);
            output.Err.Should().NotContain(Sentinel);
        }

        plan.Out.Should().Contain("ChatGptTemperature").And.Contain("PerArea");
    }

    [Fact]
    public async Task Unresolved_keys_exit_1_and_nothing_is_printed_or_written()
    {
        await SeedAllAsync();
        var path = WriteResolutions("{}");

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var env = new Dictionary<string, string?> { ["SECRETS_MERGE_MONGO"] = mongo.ConnectionString, ["SECRETS_MERGE_ROOT_DB"] = _databaseName };
        var code = await Cli.RunAsync(["write", "--resolutions", path], name => env.GetValueOrDefault(name), stdout, stderr);

        code.Should().Be(1);
        stdout.ToString().Should().Contain("ChatGptTemperature").And.Contain("Unresolved").And.NotContain(Sentinel);
        stderr.ToString().Should().NotContain(Sentinel);
        (await Root.GetCollection<BsonDocument>("KeyValueStores")
            .CountDocumentsAsync(new BsonDocument("Key", "blocks-secret-os-net-react"))).Should().Be(0);
    }

    [Fact]
    public async Task Check_exits_1_naming_a_key_whose_source_value_changed()
    {
        await SeedAllAsync();
        (await RunAsync("write")).Code.Should().Be(0);
        await SeedAllAsync(temperatureData: Sentinel + "-changed");

        var check = await RunAsync("check");

        check.Code.Should().Be(1);
        check.Out.Should().Contain("Areas:Data:ChatGptTemperature");
        check.Out.Should().NotContain(Sentinel);
        check.Err.Should().NotContain(Sentinel);
    }

    [Fact]
    public async Task Check_exits_1_naming_a_manual_key_missing_from_the_new_document()
    {
        await SeedAllAsync();
        (await RunAsync("write")).Code.Should().Be(0);

        var check = await RunAsync("check");

        check.Code.Should().Be(1);
        check.Out.Should().Contain("Csp:default-src");
        check.Out.Should().NotContain(Sentinel);
    }

    [Fact]
    public async Task Check_passes_once_the_manual_key_is_added()
    {
        await SeedAllAsync();
        (await RunAsync("write")).Code.Should().Be(0);
        await Root.GetCollection<BsonDocument>("KeyValueStores").UpdateOneAsync(
            new BsonDocument("Key", "blocks-secret-os-net-react"),
            new BsonDocument("$set", new BsonDocument("Value.Csp", new BsonDocument("default-src", Sentinel + "-agreed"))));

        var check = await RunAsync("check");

        check.Out.Should().NotContain("Csp:default-src");
        check.Code.Should().Be(0);
    }

    [Fact]
    public async Task Write_with_replace_keeps_manually_added_keys()
    {
        await SeedAllAsync();
        (await RunAsync("write")).Code.Should().Be(0);
        await Root.GetCollection<BsonDocument>("KeyValueStores").UpdateOneAsync(
            new BsonDocument("Key", "blocks-secret-os-net-react"),
            new BsonDocument("$set", new BsonDocument("Value.Csp", new BsonDocument("default-src", Sentinel + "-agreed"))));

        (await RunAsync("write")).Code.Should().Be(1);
        (await RunAsync("write", "--replace")).Code.Should().Be(0);

        (await RunAsync("check")).Code.Should().Be(0);
    }

    [Fact]
    public async Task Missing_environment_variable_exits_2_naming_it()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var code = await Cli.RunAsync(["plan"], _ => null, stdout, stderr);

        code.Should().Be(2);
        (stdout.ToString() + stderr.ToString()).Should().Contain("SECRETS_MERGE_MONGO");
    }

    [Fact]
    public async Task Unknown_command_exits_2()
    {
        var code = await Cli.RunAsync(["frobnicate"], _ => null, new StringWriter(), new StringWriter());

        code.Should().Be(2);
    }

    [Fact]
    public async Task A_missing_source_document_exits_2_naming_its_key()
    {
        await SeedAsync("blocks-secret-os", new BsonDocument { { "A", Sentinel } });

        var plan = await RunAsync("plan");

        plan.Code.Should().Be(2);
        (plan.Out + plan.Err).Should().Contain("blocks-secret-data").And.NotContain(Sentinel);
    }
}
