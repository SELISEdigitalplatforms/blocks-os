using System.Reflection;
using Blocks.Hosting.Routing;
using YamlDotNet.RepresentationModel;

namespace Api.Composition;

/// <summary>
/// The old hosts' ingress path rules, read from the old-ingress reference table that the alias-table generator reads
/// (<c>tools/alias-table/examples/*.yaml</c>, embedded in this assembly; see <c>tools/alias-table/README.md</c> and
/// <c>docs/devops-handoff.md</c>). Only the simple form is read: <c>area</c> and <c>paths</c> (strings or
/// <c>{ path: ... }</c>). <see cref="LegacyOsRouteResolver"/> uses the <c>/api/...</c> rules for gateway paths that
/// the area does not serve.
/// </summary>
public static class OldHostIngressTable
{
    /// <summary>Resource name prefix of the embedded example files (see Api.csproj).</summary>
    public const string ResourcePrefix = "OldHostIngress/";

    /// <summary>Every rule of every embedded example file.</summary>
    public static IReadOnlyList<OldHostIngressRule> Load()
    {
        var assembly = typeof(OldHostIngressTable).Assembly;
        var names = assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToList();
        if (names.Count == 0)
        {
            throw new InvalidOperationException(
                "The old-ingress reference table (tools/alias-table/examples/*.yaml) is not embedded in the Api assembly.");
        }

        return [.. names.SelectMany(name => Parse(Read(assembly, name), name))];
    }

    /// <summary>The rules of one example file (one or more YAML documents of the simple form).</summary>
    public static IReadOnlyList<OldHostIngressRule> Parse(string yaml, string source)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(yaml));
        var rules = new List<OldHostIngressRule>();
        foreach (var document in stream.Documents)
        {
            if (document.RootNode is not YamlMappingNode root)
            {
                continue;
            }

            var area = Scalar(root, "area")
                ?? throw new InvalidDataException($"{source}: the old-ingress table needs 'area' for each host.");
            if (!root.Children.TryGetValue(new YamlScalarNode("paths"), out var node) || node is not YamlSequenceNode paths)
            {
                continue;
            }

            foreach (var item in paths.Children)
            {
                var path = item switch
                {
                    YamlScalarNode scalar => scalar.Value,
                    YamlMappingNode mapping => Scalar(mapping, "path"),
                    _ => null,
                };
                if (!string.IsNullOrWhiteSpace(path))
                {
                    rules.Add(new OldHostIngressRule(area, path.Trim()));
                }
            }
        }

        return rules;
    }

    private static string? Scalar(YamlMappingNode node, string key) =>
        node.Children.TryGetValue(new YamlScalarNode(key), out var value) && value is YamlScalarNode scalar ? scalar.Value : null;

    private static string Read(Assembly assembly, string name)
    {
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
