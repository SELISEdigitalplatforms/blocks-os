using Blocks.Genesis;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using MongoDB.Bson;
using MongoDB.Driver;

namespace SecretsMerge.Tests;

[Collection("Mongo")]
public class SourceReaderTests(MongoFixture mongo)
{
    private IMongoDatabase NewRoot(out string name)
    {
        name = MongoFixture.NewDatabaseName();
        return mongo.Client.GetDatabase(name);
    }

    private static Task SeedKeyValue(IMongoDatabase db, string key, BsonValue value) =>
        db.GetCollection<BsonDocument>("KeyValueStores")
            .InsertOneAsync(new BsonDocument { { "Key", key }, { "Value", value } });

    private static Task SeedSecret(IMongoDatabase db, string key, BsonDocument pairs) =>
        db.GetCollection<BsonDocument>("Secrets")
            .InsertOneAsync(new BsonDocument { { "SecretKey", key }, { "KeyPairs", pairs } });

    private Dictionary<string, string?> Genesis(string databaseName, string key)
    {
        var secret = new BlocksSecret { DatabaseConnectionString = mongo.ConnectionString, RootDatabaseName = databaseName };
        var configuration = new ConfigurationBuilder().AddKeyValueConfiguration(secret, key, optional: false).Build();
        return Flatten(configuration);
    }

    private static Dictionary<string, string?> Flatten(IConfiguration configuration)
    {
        var data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        void Walk(IConfiguration section)
        {
            foreach (var child in section.GetChildren())
            {
                if (child.Value is not null || !child.GetChildren().Any())
                {
                    data[child.Path] = child.Value;
                }

                Walk(child);
            }
        }

        Walk(configuration);
        return data;
    }

    private static readonly BsonDocument Mixed = new()
    {
        { "Plain", "text" },
        { "Number", 42 },
        { "Flag", true },
        { "Nothing", BsonNull.Value },
        { "Nested", new BsonDocument { { "A", "a" }, { "Deep", new BsonDocument { { "B", 1.5 } } } } },
        { "List", new BsonArray { "zero", "one", new BsonDocument { { "Inner", "two" } } } },
    };

    [Fact]
    public async Task KeyValueStores_wins_over_Secrets()
    {
        var db = NewRoot(out _);
        await SeedKeyValue(db, "blocks-secret-os", new BsonDocument { { "From", "kv" } });
        await SeedSecret(db, "blocks-secret-os", new BsonDocument { { "From", "secrets" }, { "Extra", "x" } });

        var values = SourceReader.Read(db, "blocks-secret-os");

        values.Should().BeEquivalentTo(new Dictionary<string, string?> { ["From"] = "kv" });
    }

    [Fact]
    public async Task Only_in_Secrets_reads_KeyPairs()
    {
        var db = NewRoot(out _);
        await SeedSecret(db, "blocks-secret-data", new BsonDocument { { "From", "secrets" } });

        SourceReader.Read(db, "blocks-secret-data")["From"].Should().Be("secrets");
    }

    [Fact]
    public void In_neither_throws_naming_the_key()
    {
        var db = NewRoot(out _);

        var act = () => SourceReader.Read(db, "blocks-secret-logic");

        act.Should().Throw<InvalidOperationException>().WithMessage("*blocks-secret-logic*");
    }

    [Fact]
    public async Task Flattening_equals_Genesis_for_a_KeyValueStores_document()
    {
        var db = NewRoot(out var name);
        await SeedKeyValue(db, "blocks-secret-localization", Mixed);

        var ours = SourceReader.Read(db, "blocks-secret-localization");

        ours.Should().BeEquivalentTo(Genesis(name, "blocks-secret-localization"));
        ours["List:2:Inner"].Should().Be("two");
    }

    [Fact]
    public async Task Flattening_equals_Genesis_for_a_Secrets_document()
    {
        var db = NewRoot(out var name);
        await SeedSecret(db, "blocks-secret-monitor", Mixed);

        SourceReader.Read(db, "blocks-secret-monitor").Should().BeEquivalentTo(Genesis(name, "blocks-secret-monitor"));
    }

    [Fact]
    public void Sources_are_the_five_old_documents()
    {
        SourceReader.Sources.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["os"] = "blocks-secret-os",
            ["data"] = "blocks-secret-data",
            ["logic"] = "blocks-secret-logic",
            ["localization"] = "blocks-secret-localization",
            ["monitor"] = "blocks-secret-monitor",
        });
    }
}
