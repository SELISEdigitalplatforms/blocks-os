using Blocks.Genesis;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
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
        "Worker" => WorkerHostFactory.BuildFor<global::Worker.Program>(SeedAllDocuments),
        "Lmt.Worker" => WorkerHostFactory.BuildFor<global::Lmt.Worker.Program>(SeedAllDocuments),
        _ => throw new ArgumentOutOfRangeException(nameof(host), host, "Add the host's Program here."),
    };

    private static readonly (string Area, string Key, string Value)[] AreaKeys =
    [
        (Areas.Os, "OsOnly", "os-value"),
        (Areas.Localization, "LocalizationOnly", "localization-value"),
        (Areas.Monitor, "MonitorOnly", "monitor-value"),
        (Areas.Data, "DataOnly", "data-value"),
        (Areas.Logic, "LogicOnly", "logic-value"),
    ];

    // The Api row is Api.Tests/HostSecretTests (it builds the Api by its real Program); its Every_host_has_a_row checks all three.
    [Theory]
    [InlineData("Worker")]
    [InlineData("Lmt.Worker")]
    public void Loads_only_service_document(string host)
    {
        using var built = Build(host);
        var configuration = built.Configuration;

        configuration["Marker"].Should().Be("service");
        if (host == "Worker")
        {
            // The composed worker loads the document without an area, as the Api does; each part reads its area's view.
            var areas = new AreaConfiguration(configuration);
            foreach (var (area, key, value) in AreaKeys)
            {
                configuration[key].Should().BeNull("the composed worker lifts no area to the top level");
                areas.For(area)[key].Should().Be(value, $"the {area} view sees its own Areas values");
                foreach (var (_, otherKey, _) in AreaKeys.Where(k => k.Area != area))
                {
                    areas.For(area)[otherKey].Should().BeNull($"the {area} view does not see another area's values");
                }
            }
        }
        else
        {
            // The LMT worker belongs to os, as the two old LMT workers did: it lifts os's values, and only os's.
            configuration["OsOnly"].Should().Be("os-value", "a worker lifts its own area's values to the top level");
            foreach (var (_, other, _) in AreaKeys.Where(k => k.Area != Areas.Os))
            {
                configuration[other].Should().BeNull("another area's values stay under Areas");
            }
        }

        foreach (var name in OldDocuments)
        {
            configuration["Old:" + name].Should().BeNull($"{host} must not read {name}");
        }

        configuration.AsEnumerable().Select(e => e.Key)
            .Where(k => k.StartsWith("Old:", StringComparison.Ordinal))
            .Should().BeEmpty();
    }

    /// <summary>
    /// Every worker host of the solution (each project under src/Hosts/Workers with a <c>Program.cs</c>; the others are
    /// the hosts' part libraries) has a row above.
    /// </summary>
    [Fact]
    public void Every_worker_host_has_a_row()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "server", "Blocks.slnx")))
        {
            root = root.Parent;
        }

        root.Should().NotBeNull("the test runs from inside the repository");
        var hosts = Directory.GetDirectories(Path.Combine(root!.FullName, "server", "src", "Hosts", "Workers"))
            .Where(d => Directory.GetFiles(d, "*.csproj").Length > 0 && File.Exists(Path.Combine(d, "Program.cs")))
            .Select(Path.GetFileName)
            .ToList();
        var rows = typeof(HostSecretTests).GetMethod(nameof(Loads_only_service_document))!
            .GetCustomAttributes(typeof(InlineDataAttribute), false).Cast<InlineDataAttribute>()
            .Select(a => (string)a.GetData(null!).Single()[0])
            .ToList();

        hosts.Should().HaveCount(2, "the composed worker and the LMT worker");
        rows.Should().BeEquivalentTo(hosts);
    }

    [Fact]
    public void Host_fails_to_build_when_the_service_document_is_missing()
    {
        var act = () => WorkerHostFactory.BuildFor<global::Worker.Program>(db =>
            db.GetCollection<BsonDocument>("KeyValueStores").InsertOne(new BsonDocument { { "Key", "blocks-secret-os" }, { "Value", new BsonDocument() } }));

        act.Should().Throw<InvalidOperationException>().WithMessage("*blocks-secret-os-net-react*");
    }
}
