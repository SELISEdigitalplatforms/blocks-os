using Blocks.Genesis;
using Blocks.Hosting.Routing;
using Microsoft.Extensions.Configuration;

namespace Blocks.Hosting.Configuration;

/// <summary>
/// The configuration document of blocks-os-net-react (design §7.5): root database, collection
/// <c>KeyValueStores</c>, <c>{ Key: "blocks-secret-os-net-react", Value: { ... } }</c>. The Api and all nine
/// workers read only this document. Keys whose values differ by area live under <c>Areas:&lt;Area&gt;:&lt;key&gt;</c>.
/// </summary>
public static class ServiceSecretDocument
{
    public const string Key = "blocks-secret-os-net-react";

    /// <summary>
    /// Loads the document through Genesis <c>AddKeyValueConfiguration(secret, Key, optional: false)</c>: a missing
    /// document or a database error fails startup. With <paramref name="area"/> (a worker host, which belongs to one
    /// area) the document's <c>Areas:&lt;Area&gt;:*</c> values are also lifted to the top level, over the top-level
    /// values of the same name. The Api passes no area; it uses <see cref="AreaConfiguration"/> instead.
    /// </summary>
    public static IConfigurationBuilder AddServiceSecretDocument(
        this IConfigurationBuilder builder,
        IBlocksSecret secret,
        string? area = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(secret);

        if (area is null)
        {
            return builder.AddKeyValueConfiguration(secret, Key, optional: false);
        }

        var sectionName = Areas.SectionName(area);

        // Genesis builds and checks the source; it is then added here wrapped, so the document is read once.
        var staging = new ConfigurationBuilder().AddKeyValueConfiguration(secret, Key, optional: false);
        return builder.Add(new AreaLiftingConfigurationSource(staging.Sources.Single(), sectionName));
    }
}

/// <summary>Wraps a source so its <c>Areas:&lt;Area&gt;:*</c> values also appear at the top level.</summary>
internal sealed class AreaLiftingConfigurationSource(IConfigurationSource inner, string areaSectionName) : IConfigurationSource
{
    public IConfigurationProvider Build(IConfigurationBuilder builder) =>
        new AreaLiftingConfigurationProvider(inner.Build(builder), areaSectionName);
}

internal sealed class AreaLiftingConfigurationProvider(IConfigurationProvider inner, string areaSectionName) : ConfigurationProvider
{
    public override void Load()
    {
        inner.Load();

        var data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        Copy(inner, null, data);

        var prefix = ConfigurationPath.Combine("Areas", areaSectionName) + ConfigurationPath.KeyDelimiter;
        foreach (var (key, value) in data.Where(e => e.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            data[key[prefix.Length..]] = value;
        }

        Data = data;
    }

    private static void Copy(IConfigurationProvider provider, string? parentPath, Dictionary<string, string?> data)
    {
        foreach (var childKey in provider.GetChildKeys([], parentPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var path = parentPath is null ? childKey : ConfigurationPath.Combine(parentPath, childKey);
            if (provider.TryGet(path, out var value))
            {
                data[path] = value;
            }

            Copy(provider, path, data);
        }
    }
}
