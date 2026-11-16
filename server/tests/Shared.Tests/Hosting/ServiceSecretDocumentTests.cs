using Blocks.Genesis;
using Blocks.Hosting.Configuration;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using MongoDB.Bson;

namespace Shared.Tests.Hosting;

[Collection("Mongo")]
public class ServiceSecretDocumentTests(MongoFixture mongo)
{
    private BlocksSecret SecretFor(string databaseName) => new()
    {
        DatabaseConnectionString = mongo.ConnectionString,
        RootDatabaseName = databaseName,
    };

    private async Task<string> SeedAsync(BsonDocument value)
    {
        var databaseName = MongoFixture.NewDatabaseName();
        await mongo.Client.GetDatabase(databaseName)
            .GetCollection<BsonDocument>("KeyValueStores")
            .InsertOneAsync(new BsonDocument { { "Key", ServiceSecretDocument.Key }, { "Value", value } });
        return databaseName;
    }

    [Fact]
    public void Key_is_the_merged_service_document()
    {
        ServiceSecretDocument.Key.Should().Be("blocks-secret-os-net-react");
    }

    [Fact]
    public async Task Keys_of_the_KeyValueStores_document_load()
    {
        var databaseName = await SeedAsync(new BsonDocument
        {
            { "NotificationServiceUrl", "https://example.test/api/logic/Notifier" },
            { "FrontendRuntime", new BsonDocument { { "BLOCKS_OS_CLIENT_ID", "client-1" } } },
        });

        var configuration = new ConfigurationBuilder().AddServiceSecretDocument(SecretFor(databaseName)).Build();

        configuration["NotificationServiceUrl"].Should().Be("https://example.test/api/logic/Notifier");
        configuration["FrontendRuntime:BLOCKS_OS_CLIENT_ID"].Should().Be("client-1");
    }

    [Fact]
    public void Missing_document_fails_naming_the_key()
    {
        var builder = new ConfigurationBuilder().AddServiceSecretDocument(SecretFor(MongoFixture.NewDatabaseName()));

        var act = () => builder.Build();

        act.Should().Throw<InvalidOperationException>().WithMessage("*blocks-secret-os-net-react*");
    }

    [Theory]
    [InlineData("data", "0.2")]
    [InlineData("Data", "0.2")]
    [InlineData(null, "0.7")]
    [InlineData("localization", "0.7")]
    public async Task Area_lifts_its_own_values_to_the_top_level(string? area, string expected)
    {
        var databaseName = await SeedAsync(new BsonDocument
        {
            { "ChatGptTemperature", "0.7" },
            { "Areas", new BsonDocument { { "Data", new BsonDocument { { "ChatGptTemperature", "0.2" } } } } },
        });

        var configuration = new ConfigurationBuilder()
            .AddServiceSecretDocument(SecretFor(databaseName), area)
            .Build();

        configuration["ChatGptTemperature"].Should().Be(expected);
    }

    [Fact]
    public async Task Area_lift_keeps_nested_keys_and_the_original_area_section()
    {
        var databaseName = await SeedAsync(new BsonDocument
        {
            { "Smtp", new BsonDocument { { "Host", "top" }, { "Port", "25" } } },
            { "Areas", new BsonDocument { { "Logic", new BsonDocument { { "Smtp", new BsonDocument { { "Host", "logic" } } } } } } },
        });

        var configuration = new ConfigurationBuilder()
            .AddServiceSecretDocument(SecretFor(databaseName), "logic")
            .Build();

        configuration["Smtp:Host"].Should().Be("logic");
        configuration["Smtp:Port"].Should().Be("25");
        configuration["Areas:Logic:Smtp:Host"].Should().Be("logic");
    }

    [Fact]
    public void Unknown_area_is_refused()
    {
        var act = () => new ConfigurationBuilder()
            .AddServiceSecretDocument(SecretFor(MongoFixture.NewDatabaseName()), "storage");

        act.Should().Throw<ArgumentException>().WithMessage("*storage*");
    }
}
