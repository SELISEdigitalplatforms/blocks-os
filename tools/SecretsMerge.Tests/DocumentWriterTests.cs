using Blocks.Genesis;
using Blocks.Hosting.Configuration;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using MongoDB.Bson;
using MongoDB.Driver;

namespace SecretsMerge.Tests;

[Collection("Mongo")]
public class DocumentWriterTests(MongoFixture mongo)
{
    private static readonly Dictionary<string, string?> Flat = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Plain"] = "text",
        ["Nested:A"] = "a",
        ["Nested:Deep:B"] = "1.5",
        ["List:0"] = "zero",
        ["List:1"] = "one",
        ["List:2:Inner"] = "two",
        ["Areas:Data:ChatGptTemperature"] = "0.7",
        ["Nothing"] = null,
    };

    private IMongoDatabase NewRoot(out string name)
    {
        name = MongoFixture.NewDatabaseName();
        return mongo.Client.GetDatabase(name);
    }

    private Dictionary<string, string?> LoadWithGenesis(string databaseName)
    {
        var secret = new BlocksSecret { DatabaseConnectionString = mongo.ConnectionString, RootDatabaseName = databaseName };
        var configuration = new ConfigurationBuilder()
            .AddKeyValueConfiguration(secret, ServiceSecretDocument.Key, optional: false)
            .Build();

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

    [Fact]
    public async Task Written_document_loads_through_Genesis_with_exactly_the_merged_keys()
    {
        var db = NewRoot(out var name);

        await DocumentWriter.WriteAsync(db, Flat, replace: false);

        LoadWithGenesis(name).Should().BeEquivalentTo(Flat);
    }

    [Fact]
    public async Task Numeric_children_are_stored_as_an_array()
    {
        var db = NewRoot(out _);

        await DocumentWriter.WriteAsync(db, Flat, replace: false);

        var stored = await db.GetCollection<BsonDocument>("KeyValueStores")
            .Find(new BsonDocument("Key", ServiceSecretDocument.Key)).SingleAsync();
        stored["Value"]["List"].BsonType.Should().Be(BsonType.Array);
        stored["Value"]["List"].AsBsonArray.Should().HaveCount(3);
        stored["Value"]["Nested"].BsonType.Should().Be(BsonType.Document);
    }

    [Fact]
    public async Task Second_write_without_replace_refuses_and_leaves_the_document_unchanged()
    {
        var db = NewRoot(out var name);
        await DocumentWriter.WriteAsync(db, Flat, replace: false);

        var act = () => DocumentWriter.WriteAsync(db, new Dictionary<string, string?> { ["Other"] = "x" }, replace: false);

        await act.Should().ThrowAsync<DocumentExistsException>().WithMessage("*" + ServiceSecretDocument.Key + "*");
        LoadWithGenesis(name).Should().BeEquivalentTo(Flat);
    }

    [Fact]
    public async Task Write_with_replace_replaces_the_value_and_keeps_one_document()
    {
        var db = NewRoot(out var name);
        await DocumentWriter.WriteAsync(db, Flat, replace: false);

        await DocumentWriter.WriteAsync(db, new Dictionary<string, string?> { ["Other"] = "x" }, replace: true);

        LoadWithGenesis(name).Should().BeEquivalentTo(new Dictionary<string, string?> { ["Other"] = "x" });
        (await db.GetCollection<BsonDocument>("KeyValueStores").CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty))
            .Should().Be(1);
    }

    [Fact]
    public async Task A_value_and_children_under_the_same_key_throw_naming_the_key()
    {
        var db = NewRoot(out _);
        var conflicting = new Dictionary<string, string?> { ["Csp"] = "scalar", ["Csp:a"] = "child" };

        var act = () => DocumentWriter.WriteAsync(db, conflicting, replace: false);

        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*Csp*");
    }
}
