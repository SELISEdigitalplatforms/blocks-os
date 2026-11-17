using System.Collections.Concurrent;
using Blocks.Hosting.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;

namespace Blocks.Hosting.Configuration;

/// <summary>
/// Per-area views of the Api's configuration (design §7.3, §7.6). In the view for an area,
/// <c>Areas:&lt;Area&gt;:&lt;key&gt;</c> overrides <c>&lt;key&gt;</c>, and the other areas' <c>Areas:*</c> sections are
/// hidden. Views read through to the root, so later changes are seen. The Api passes the view to each
/// <c>Add&lt;Area&gt;Area</c>; only readers that get it may use a key kept per area.
/// </summary>
public sealed class AreaConfiguration
{
    private readonly IConfiguration _root;
    private readonly ConcurrentDictionary<string, IConfiguration> _views = new(StringComparer.Ordinal);

    public AreaConfiguration(IConfiguration root)
    {
        ArgumentNullException.ThrowIfNull(root);
        _root = root;
    }

    public IConfiguration For(string area)
    {
        var sectionName = Areas.SectionName(area);
        return _views.GetOrAdd(sectionName, name => new ConfigurationBuilder()
            .Add(new AreaViewSource(_root, name))
            .AddConfiguration(_root.GetSection(ConfigurationPath.Combine("Areas", name)), shouldDisposeConfiguration: false)
            .Build());
    }

    /// <summary>The root as seen by one area: everything except the other areas' <c>Areas:*</c> sections.</summary>
    private sealed class AreaViewSource(IConfiguration root, string areaSectionName) : IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => new AreaViewProvider(root, areaSectionName);
    }

    private sealed class AreaViewProvider(IConfiguration root, string areaSectionName) : IConfigurationProvider
    {
        private const string _areasSection = "Areas";

        private bool IsOtherArea(string key)
        {
            var segments = key.Split(ConfigurationPath.KeyDelimiter);
            return segments.Length >= 2
                && segments[0].Equals(_areasSection, StringComparison.OrdinalIgnoreCase)
                && !segments[1].Equals(areaSectionName, StringComparison.OrdinalIgnoreCase);
        }

        public bool TryGet(string key, out string? value)
        {
            if (IsOtherArea(key))
            {
                value = null;
                return false;
            }

            value = root[key];
            return value is not null;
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
            var section = parentPath is null ? root : root.GetSection(parentPath);
            var children = section.GetChildren()
                .Select(child => child.Key)
                .Where(key => !IsOtherArea(parentPath is null ? key : ConfigurationPath.Combine(parentPath, key)));

            return children.Concat(earlierKeys).OrderBy(key => key, ConfigurationKeyComparer.Instance);
        }
    }
}
