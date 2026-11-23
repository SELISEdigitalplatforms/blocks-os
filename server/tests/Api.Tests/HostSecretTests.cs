using System.Text.RegularExpressions;
using Api.Composition;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;

namespace Api.Tests;

/// <summary>Markers <see cref="ApiFactory"/> seeds for <see cref="HostSecretTests"/>.</summary>
public static class HostSecretMarkers
{
    public const string ServiceMarkerKey = "HostSecretMarker";
    public const string ServiceMarkerValue = "service";
    public const string OldMarkerPrefix = "Old:";

    public static readonly string[] OldDocuments =
        ["blocks-secret-os", "blocks-secret-data", "blocks-secret-logic", "blocks-secret-localization", "blocks-secret-monitor"];

    /// <summary>One value per area under <c>Areas:&lt;Area&gt;</c>, as in <c>Workers.Tests/HostSecretTests</c>.</summary>
    public static BsonDocument AreaValues => new()
    {
        { "Os", new BsonDocument { { "OsOnly", "os-value" } } },
        { "Localization", new BsonDocument { { "LocalizationOnly", "localization-value" } } },
        { "Monitor", new BsonDocument { { "MonitorOnly", "monitor-value" } } },
        { "Data", new BsonDocument { { "DataOnly", "data-value" } } },
        { "Logic", new BsonDocument { { "LogicOnly", "logic-value" } } },
    };
}

/// <summary>
/// Design §7.5, the Api row of the host secret table (the nine worker rows are <c>Workers.Tests/HostSecretTests</c>,
/// which builds worker hosts; the Api is built here, by its real <c>Program</c>, against the same kind of seed): the Api
/// loads only <c>blocks-secret-os-net-react</c>. The five old documents are seeded (in <c>KeyValueStores</c> and the
/// legacy <c>Secrets</c> collection) with a marker key each; none may reach the configuration. Unlike a worker, the Api
/// lifts no area's values to the top level: each area reads them through <see cref="AreaConfiguration"/>.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class HostSecretTests(ApiFactory api)
{
    [Theory]
    [InlineData("Api")]
    public void Loads_only_service_document(string host)
    {
        host.Should().Be("Api");
        var configuration = api.Services.GetRequiredService<IConfiguration>();

        configuration[HostSecretMarkers.ServiceMarkerKey].Should().Be(HostSecretMarkers.ServiceMarkerValue);

        string[] areaKeys = ["OsOnly", "LocalizationOnly", "MonitorOnly", "DataOnly", "LogicOnly"];
        foreach (var key in areaKeys)
        {
            configuration[key].Should().BeNull("the Api lifts no area's values to the top level");
        }

        var areas = new AreaConfiguration(configuration);
        areas.For(Areas.Os)["OsOnly"].Should().Be("os-value");
        areas.For(Areas.Localization)["LocalizationOnly"].Should().Be("localization-value");
        areas.For(Areas.Monitor)["MonitorOnly"].Should().Be("monitor-value");
        areas.For(Areas.Data)["DataOnly"].Should().Be("data-value");
        areas.For(Areas.Logic)["LogicOnly"].Should().Be("logic-value");
        areas.For(Areas.Data)["OsOnly"].Should().BeNull("an area sees only its own Areas values");

        foreach (var name in HostSecretMarkers.OldDocuments)
        {
            configuration[HostSecretMarkers.OldMarkerPrefix + name].Should().BeNull($"the Api must not read {name}");
        }

        configuration.AsEnumerable().Select(e => e.Key)
            .Where(k => k.StartsWith(HostSecretMarkers.OldMarkerPrefix, StringComparison.Ordinal))
            .Should().BeEmpty();
    }

    /// <summary>
    /// Three hosts, three rows: the Api (above) and each worker host under <c>server/src/Hosts/Workers</c> (a project with a
    /// <c>Program.cs</c>; the others are the hosts' part libraries) (rows of
    /// <c>Workers.Tests/HostSecretTests.Loads_only_service_document</c>, read from its source: Api.Tests does not
    /// reference the worker hosts).
    /// </summary>
    [Fact]
    public void Every_host_has_a_row()
    {
        var hosts = new List<string> { "Api" };
        hosts.AddRange(Directory.GetDirectories(Path.Combine(RepoPaths.Server, "src", "Hosts", "Workers"))
            .Where(d => Directory.GetFiles(d, "*.csproj").Length > 0 && File.Exists(Path.Combine(d, "Program.cs")))
            .Select(d => Path.GetFileName(d)!));
        Directory.GetFiles(Path.Combine(RepoPaths.Server, "src", "Hosts", "Api"), "*.csproj").Should().ContainSingle();

        var apiRows = typeof(HostSecretTests).GetMethod(nameof(Loads_only_service_document))!
            .GetCustomAttributes(typeof(InlineDataAttribute), false).Cast<InlineDataAttribute>()
            .Select(a => (string)a.GetData(null!).Single()[0]);

        var workerSource = File.ReadAllText(Path.Combine(RepoPaths.Server, "tests", "Workers.Tests", "HostSecretTests.cs"));
        var theory = workerSource[workerSource.IndexOf("[Theory]", StringComparison.Ordinal)..workerSource.IndexOf("public void Loads_only_service_document", StringComparison.Ordinal)];
        var workerRows = Regex.Matches(theory, "\\[InlineData\\(\"([^\"]+)\"\\)\\]").Select(m => m.Groups[1].Value);

        var rows = apiRows.Concat(workerRows).ToList();
        hosts.Should().HaveCount(3, "the Api, the composed worker and the LMT worker");
        rows.Should().OnlyHaveUniqueItems().And.BeEquivalentTo(hosts);
    }
}
