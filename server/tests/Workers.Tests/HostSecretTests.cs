using Blocks.Genesis;
using Blocks.Hosting.Configuration;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Workers.Tests;

/// <summary>
/// Design §7.5: every host loads only <c>blocks-secret-os-net-react</c>. Each of the five old documents is seeded
/// (in <c>KeyValueStores</c> and in the legacy <c>Secrets</c> collection) with a marker key; none may show up.
/// </summary>
public class HostSecretTests
{
    private static readonly string[] OldDocuments =
        ["blocks-secret-os", "blocks-secret-data", "blocks-secret-logic", "blocks-secret-localization", "blocks-secret-monitor"];

    private static void SeedAllDocuments(IMongoDatabase database)
    {
        var keyValueStores = database.GetCollection<BsonDocument>("KeyValueStores");
        var secrets = database.GetCollection<BsonDocument>("Secrets");

        keyValueStores.InsertOne(new BsonDocument
        {
            { "Key", ServiceSecretDocument.Key },
            { "Value", new BsonDocument { { "Marker", "service" }, { "Areas", new BsonDocument
            {
                { "Os", new BsonDocument { { "OsOnly", "os-value" } } },
                { "Localization", new BsonDocument { { "LocalizationOnly", "localization-value" } } },
                { "Monitor", new BsonDocument { { "MonitorOnly", "monitor-value" } } },
                { "Data", new BsonDocument { { "DataOnly", "data-value" } } },
                { "Logic", new BsonDocument { { "LogicOnly", "logic-value" } } },
            } } } },
        });

        foreach (var name in OldDocuments)
        {
            keyValueStores.InsertOne(new BsonDocument { { "Key", name }, { "Value", new BsonDocument { { "Old:" + name, "x" } } } });
            secrets.InsertOne(new BsonDocument
            {
                { "SecretKey", name },
                { "KeyPairs", new BsonDocument { { "Old:" + name, "x" } } },
            });
        }
    }

    private static BuiltWorkerHost Build(string host) => host switch
    {
        "Os.Worker" => WorkerHostFactory.BuildFor<Os.Worker.Program>(SeedAllDocuments),
        "Lmt.ManagedService.Worker" => WorkerHostFactory.BuildFor<Lmt.ManagedService.Worker.Program>(SeedAllDocuments),
        "Lmt.ArchiveRestore.Worker" => WorkerHostFactory.BuildFor<Lmt.ArchiveRestore.Worker.Program>(SeedAllDocuments),
        "Localization.Worker" => WorkerHostFactory.BuildFor<Localization.Worker.Program>(SeedAllDocuments),
        "Monitor.Worker" => WorkerHostFactory.BuildFor<Monitor.Worker.Program>(SeedAllDocuments),
        "Data.Worker" => WorkerHostFactory.BuildFor<Data.Worker.Program>(SeedAllDocuments),
        "Logic.Worker" => WorkerHostFactory.BuildFor<Logic.Worker.Program>(SeedAllDocuments),
        "Scheduler.Worker" => WorkerHostFactory.BuildFor<Scheduler.Worker.Program>(SeedAllDocuments),
        "MailBoxSync.Worker" => WorkerHostFactory.BuildFor<MailBoxSync.Worker.Program>(SeedAllDocuments),
        _ => throw new ArgumentOutOfRangeException(nameof(host), host, "Add the host's Program here."),
    };

    // The Api row is added when the Api branch merges.
    [Theory]
    [InlineData("Os.Worker")]
    [InlineData("Lmt.ManagedService.Worker")]
    [InlineData("Lmt.ArchiveRestore.Worker")]
    [InlineData("Localization.Worker")]
    [InlineData("Monitor.Worker")]
    [InlineData("Data.Worker")]
    [InlineData("Logic.Worker")]
    [InlineData("Scheduler.Worker")]
    [InlineData("MailBoxSync.Worker")]
    public void Loads_only_service_document(string host)
    {
        using var built = Build(host);
        var configuration = built.Configuration;

        configuration["Marker"].Should().Be("service");
        // A worker lifts its own area's values to the top level, and only its own.
        string[] areaKeys = ["OsOnly", "LocalizationOnly", "MonitorOnly", "DataOnly", "LogicOnly"];
        var (own, value) = host switch
        {
            "Localization.Worker" => ("LocalizationOnly", "localization-value"),
            "Monitor.Worker" => ("MonitorOnly", "monitor-value"),
            "Data.Worker" => ("DataOnly", "data-value"),
            "Logic.Worker" => ("LogicOnly", "logic-value"),
            "Scheduler.Worker" => ("LogicOnly", "logic-value"),
            "MailBoxSync.Worker" => ("LogicOnly", "logic-value"),
            _ => ("OsOnly", "os-value"),
        };
        configuration[own].Should().Be(value, "a worker lifts its own area's values to the top level");
        foreach (var other in areaKeys.Where(k => k != own))
        {
            configuration[other].Should().BeNull("another area's values stay under Areas");
        }

        foreach (var name in OldDocuments)
        {
            configuration["Old:" + name].Should().BeNull($"{host} must not read {name}");
        }

        configuration.AsEnumerable().Select(e => e.Key)
            .Where(k => k.StartsWith("Old:", StringComparison.Ordinal))
            .Should().BeEmpty();
    }

    [Fact]
    public void Host_fails_to_build_when_the_service_document_is_missing()
    {
        var act = () => WorkerHostFactory.BuildFor<Os.Worker.Program>(db =>
            db.GetCollection<BsonDocument>("KeyValueStores").InsertOne(new BsonDocument { { "Key", "blocks-secret-os" }, { "Value", new BsonDocument() } }));

        act.Should().Throw<InvalidOperationException>().WithMessage("*blocks-secret-os-net-react*");
    }
}
