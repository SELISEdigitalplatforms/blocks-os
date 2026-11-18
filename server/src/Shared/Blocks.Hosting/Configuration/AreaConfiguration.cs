using System.Collections.Concurrent;
using Blocks.Hosting.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;

namespace Blocks.Hosting.Configuration;

/// <summary>
/// Per-area views of the Api's configuration (design §7.3, §7.6). The view for an area decides each key per source,
/// like the workers' <c>AreaLiftingConfigurationProvider</c>: the root's providers are walked from the last to the first,
/// and the first one that has <c>Areas:&lt;Area&gt;:&lt;key&gt;</c> or <c>&lt;key&gt;</c> decides, the area value beating the
/// top-level one inside the same source. A later source (the secret document, environment variables) therefore beats an
/// earlier one (appsettings files) whichever of the two keys it sets. The other areas' <c>Areas:*</c> sections are hidden.
/// Views read through to the root, so later changes are seen. The Api passes the view to each
/// <c>Add&lt;Area&gt;Area</c>; only readers that get it may use a key kept per area.
/// </summary>
public sealed class AreaConfiguration
{
    private readonly IConfigurationRoot _root;
    private readonly ConcurrentDictionary<string, IConfiguration> _views = new(StringComparer.Ordinal);

    public AreaConfiguration(IConfiguration root)
    {
        ArgumentNullException.ThrowIfNull(root);
        _root = root as IConfigurationRoot
            ?? throw new ArgumentException("The area view decides per configuration source, so it needs the configuration root.", nameof(root));
    }

    public IConfiguration For(string area)
    {
        var sectionName = Areas.SectionName(area);
        return _views.GetOrAdd(sectionName, name => new ConfigurationBuilder()
            .Add(new AreaViewSource(_root, name))
            .Build());
    }

    /// <summary>The root as seen by one area: per source, the area's values lifted over the top-level ones.</summary>
    private sealed class AreaViewSource(IConfigurationRoot root, string areaSectionName) : IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => new AreaViewProvider(root, areaSectionName);
    }

    private sealed class AreaViewProvider(IConfigurationRoot root, string areaSectionName) : IConfigurationProvider
    {
        private const string _areasSection = "Areas";

        private string AreaPrefix => ConfigurationPath.Combine(_areasSection, areaSectionName);

        private bool IsOtherArea(string key)
        {
            var segments = key.Split(ConfigurationPath.KeyDelimiter);
            return segments.Length >= 2
                && segments[0].Equals(_areasSection, StringComparison.OrdinalIgnoreCase)
                && !segments[1].Equals(areaSectionName, StringComparison.OrdinalIgnoreCase);
        }

        public bool TryGet(string key, out string? value)
        {
            if (!IsOtherArea(key))
            {
                var areaKey = ConfigurationPath.Combine(AreaPrefix, key);
                foreach (var provider in root.Providers.Reverse())
                {
                    if (provider.TryGet(areaKey, out value) || provider.TryGet(key, out value))
                    {
                        return value is not null;
                    }
                }
            }

            value = null;
            return false;
        }

        public void Set(string key, string? value)
        {
            if (!IsOtherArea(key))
            {
                root[key] = value;
            }
        }

        public IChangeToken GetReloadToken() => root.GetReloadToken();

        public void Load()
        {
            // Reads through to the root; nothing to load.
        }

        public IEnumerable<string> GetChildKeys(IEnumerable<string> earlierKeys, string? parentPath)
        {
            var areaParent = parentPath is null ? AreaPrefix : ConfigurationPath.Combine(AreaPrefix, parentPath);
            var children = new List<string>();
            foreach (var provider in root.Providers)
            {
                children.AddRange(provider.GetChildKeys([], parentPath)
                    .Where(key => !IsOtherArea(parentPath is null ? key : ConfigurationPath.Combine(parentPath, key))));
                children.AddRange(provider.GetChildKeys([], areaParent));
            }

            return children.Concat(earlierKeys).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(key => key, ConfigurationKeyComparer.Instance);
        }
    }
}
