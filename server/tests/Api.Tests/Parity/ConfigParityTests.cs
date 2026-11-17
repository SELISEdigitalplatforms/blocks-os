using System.Text.Json;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;

namespace Api.Tests.Parity;

/// <summary>
/// Every key an area reads today (<c>config-keys.json</c>, from a code scan) gives the merged Api the value the
/// area's old host had (design §7.6), read the way the area's code reads it: through
/// <c>AreaConfiguration.For(area)</c>. Both sides are built from the same fixtures, per environment file
/// (none, Development, dev, stg, prod): the old host from its <c>appsettings*.json</c> (copied at the cut-off into
/// <c>Parity/old-config/&lt;area&gt;/</c>) plus its secret document, the Api from its <c>appsettings*.json</c> plus
/// <c>blocks-secret-os-net-react</c>, and once more from the files alone (no document, no environment variables), so a
/// fixture value cannot hide a difference between the old and the merged appsettings. With one area folded in, both documents hold
/// <see cref="ApiFactory.SecretDocumentValue"/>, and both see the Api's environment variables
/// (<see cref="ApiFactory.EnvironmentValues"/>). The live Api's configuration is checked too (no environment file).
/// Rows are added as areas fold in.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ConfigParityTests(ApiFactory api)
{
    private static readonly string[] Environments = ["", "Development", "dev", "stg", "prod"];

    private static readonly IReadOnlyDictionary<string, string?> Nothing = new Dictionary<string, string?>();

    [Theory]
    [InlineData(Areas.Os)]
    [InlineData(Areas.Localization)]
    [InlineData(Areas.Data)]
    [InlineData(Areas.Monitor)]
    [InlineData(Areas.Logic)]
    public void Area_reads_same_values(string area)
    {
        var (keys, accepted) = ReadKeys(area);
        keys.Should().NotBeEmpty();
        var document = Flatten(ApiFactory.SecretDocumentValue);
        var environmentVariables = api.EnvironmentValues()
            .ToDictionary(e => e.Key.Replace("__", ":", StringComparison.Ordinal), e => (string?)e.Value, StringComparer.OrdinalIgnoreCase);
        var differences = new List<string>();

        foreach (var environment in Environments)
        {
            var old = Build(Path.Combine(RepoPaths.Output("Parity", "old-config", area)), environment, environmentVariables, document);
            var merged = new AreaConfiguration(Build(RepoPaths.ApiProject, environment, environmentVariables, document)).For(area);
            differences.AddRange(Compare(keys, accepted, old, merged, $"env '{environment}'"));

            // The files on their own: a value the document or an environment variable also sets would hide a
            // difference between the old and the merged appsettings.
            var oldFiles = Build(Path.Combine(RepoPaths.Output("Parity", "old-config", area)), environment, Nothing, Nothing);
            var mergedFiles = new AreaConfiguration(Build(RepoPaths.ApiProject, environment, Nothing, Nothing)).For(area);
            differences.AddRange(Compare(keys, accepted, oldFiles, mergedFiles, $"files only, env '{environment}'"));
        }

        var live = new AreaConfiguration(api.Services.GetRequiredService<IConfiguration>()).For(area);
        var oldBase = Build(Path.Combine(RepoPaths.Output("Parity", "old-config", area)), "", environmentVariables, document);
        differences.AddRange(Compare(keys, accepted, oldBase, live, "live Api"));

        string.Join(Environment.NewLine, differences).Should().BeEmpty();
    }

    /// <summary>
    /// The old hosts let the secret document beat the appsettings files. A value kept per area in a file
    /// (<c>Areas:Data:NotificationServiceUrl</c>) must not beat the same key at the document's root, which is a later source.
    /// The data area is not folded in yet, so this reads <c>AreaConfiguration.For("data")</c> directly.
    /// </summary>
    [Fact]
    public void Secret_document_value_beats_the_appsettings_area_value()
    {
        const string key = "NotificationServiceUrl";
        var expected = ApiFactory.SecretDocumentValue[key].AsString;
        var document = Flatten(ApiFactory.SecretDocumentValue);

        foreach (var environment in new[] { "dev", "stg", "prod" })
        {
            var files = Build(RepoPaths.ApiProject, environment, Nothing, Nothing);
            files[$"Areas:Data:{key}"].Should().NotBeNullOrEmpty($"appsettings.{environment}.json keeps the file value per area");
            files[$"Areas:Data:{key}"].Should().NotBe(expected);

            var merged = Build(RepoPaths.ApiProject, environment, Nothing, document);
            foreach (var area in new[] { Areas.Data, Areas.Localization })
            {
                new AreaConfiguration(merged).For(area)[key].Should().Be(expected, $"{area} view, env '{environment}'");
            }
        }

        new AreaConfiguration(api.Services.GetRequiredService<IConfiguration>()).For(Areas.Data)[key].Should().Be(expected, "live Api");
    }

    [Fact]
    public void Accepted_differences_name_keys_of_the_area()
    {
        foreach (var area in Areas.All)
        {
            var (keys, accepted) = ReadKeys(area);
            accepted.Keys.Should().BeSubsetOf(keys, area);
            accepted.Values.Should().OnlyContain(reason => !string.IsNullOrWhiteSpace(reason));
        }
    }

    private static IEnumerable<string> Compare(
        IEnumerable<string> keys, IReadOnlyDictionary<string, string> accepted, IConfiguration old, IConfiguration merged, string where)
    {
        foreach (var key in keys.Where(k => !accepted.ContainsKey(k)))
        {
            var oldValues = Values(old, key);
            var newValues = Values(merged, key);
            if (!oldValues.OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase)
                    .SequenceEqual(newValues.OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase)))
            {
                // Names only, never values (they may be secrets).
                yield return $"{where}: {key} differs (old keys: {string.Join(",", oldValues.Keys)}; new keys: {string.Join(",", newValues.Keys)})";
            }
        }
    }

    /// <summary>The key's value, or every value under it when it names a section.</summary>
    private static Dictionary<string, string> Values(IConfiguration configuration, string key)
    {
        var section = configuration.GetSection(key);
        var values = section.AsEnumerable()
            .Where(e => e.Value is not null)
            .ToDictionary(e => e.Key, e => e.Value!, StringComparer.OrdinalIgnoreCase);
        return values;
    }

    private static IConfiguration Build(
        string folder, string environment, IReadOnlyDictionary<string, string?> environmentVariables, IReadOnlyDictionary<string, string?> document)
    {
        var builder = new ConfigurationBuilder().SetBasePath(folder).AddJsonFile("appsettings.json", optional: false);
        if (environment.Length > 0)
        {
            builder.AddJsonFile($"appsettings.{environment}.json", optional: true);
        }

        // Genesis's order: files, environment variables, then the secret document (AddMongoDbConfiguration on the old
        // host, AddServiceSecretDocument on the Api).
        return builder.AddInMemoryCollection(environmentVariables).AddInMemoryCollection(document).Build();
    }

    private static Dictionary<string, string?> Flatten(BsonDocument document, string? prefix = null)
    {
        var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var element in document)
        {
            var key = prefix is null ? element.Name : $"{prefix}:{element.Name}";
            if (element.Value is BsonDocument child)
            {
                foreach (var (k, v) in Flatten(child, key)) result[k] = v;
            }
            else
            {
                result[key] = element.Value.ToString();
            }
        }

        return result;
    }

    private static (List<string> Keys, Dictionary<string, string> Accepted) ReadKeys(string area)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(RepoPaths.Output("config-keys.json")));
        var keys = json.RootElement.GetProperty("areas").GetProperty(area).EnumerateArray().Select(k => k.GetString()!).ToList();
        var accepted = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (json.RootElement.TryGetProperty("acceptedDifferences", out var all) && all.TryGetProperty(area, out var forArea))
        {
            foreach (var entry in forArea.EnumerateObject()) accepted[entry.Name] = entry.Value.GetString()!;
        }

        return (keys, accepted);
    }
}
