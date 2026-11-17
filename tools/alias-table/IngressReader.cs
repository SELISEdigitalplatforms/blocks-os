using System.Globalization;
using YamlDotNet.RepresentationModel;

namespace AliasTable;

/// <summary>
/// Reads an old host's ingress definition from YAML. Two shapes are accepted, one or several documents per file:
/// <list type="bullet">
/// <item>a Kubernetes <c>Ingress</c> as <c>kubectl get ingress -o yaml</c> prints it (one definition per
/// <c>spec.rules[].host</c>; nginx annotations give the limits);</item>
/// <item>the simple form <c>host</c>, <c>area</c>, <c>paths</c> (strings or <c>{ path, webSocket }</c>), optional
/// <c>settings</c>.</item>
/// </list>
/// The area comes from the annotation <c>alias-table/area</c>, the simple form's <c>area</c>, or the host's first
/// label without an environment prefix (<c>dev-data.example.com</c> is <c>data</c>).
/// </summary>
public static class IngressReader
{
    private const string AreaAnnotation = "alias-table/area";
    private const string NginxPrefix = "nginx.ingress.kubernetes.io/";

    private static readonly string[] _environmentPrefixes = ["dev-", "stg-", "qa-", "prod-", "uat-"];

    private static readonly Dictionary<string, string> _hostLabelAreas = new(StringComparer.OrdinalIgnoreCase)
    {
        ["os"] = "os",
        ["data"] = "data",
        ["logic"] = "logic",
        ["localization"] = "localization",
        ["monitor"] = "monitor",
        ["mail"] = "logic",
        ["mailbox"] = "logic",
        ["ses"] = "logic",
    };

    public static IReadOnlyList<IngressDefinition> ReadDirectory(string dir)
    {
        var files = Directory.EnumerateFiles(dir, "*.y*ml", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList();
        if (files.Count == 0)
        {
            throw new AliasTableException($"No .yaml or .yml files found in '{dir}'.");
        }

        return files.SelectMany(f => ReadText(File.ReadAllText(f), f)).ToList();
    }

    public static IReadOnlyList<IngressDefinition> ReadText(string yaml, string source)
    {
        var stream = new YamlStream();
        try
        {
            stream.Load(new StringReader(yaml));
        }
        catch (YamlDotNet.Core.YamlException ex)
        {
            throw new AliasTableException($"{source}: not valid YAML: {ex.Message}");
        }

        var result = new List<IngressDefinition>();
        foreach (var document in stream.Documents)
        {
            if (document.RootNode is not YamlMappingNode root)
            {
                continue;
            }

            var kind = Scalar(root, "kind");
            if (kind is null && Scalar(root, "host") is not null)
            {
                result.Add(ReadSimple(root, source));
            }
            else if (string.Equals(kind, "Ingress", StringComparison.Ordinal))
            {
                result.AddRange(ReadIngress(root, source));
            }
        }

        return result;
    }

    /// <summary>Bytes of an nginx size (<c>100m</c>, <c>1g</c>, <c>512k</c>, <c>51Mi</c>, plain bytes); 0 means unlimited.</summary>
    public static long ParseSize(string text)
    {
        var value = text.Trim().ToLowerInvariant();
        var multiplier = 1L;
        foreach (var (suffix, factor) in new[] { ("gi", 1L << 30), ("mi", 1L << 20), ("ki", 1L << 10), ("g", 1L << 30), ("m", 1L << 20), ("k", 1L << 10) })
        {
            if (value.EndsWith(suffix, StringComparison.Ordinal))
            {
                multiplier = factor;
                value = value[..^suffix.Length];
                break;
            }
        }

        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        {
            throw new AliasTableException($"'{text}' is not an nginx size (for example 100m).");
        }

        return number == 0 ? long.MaxValue : checked(number * multiplier);
    }

    private static IngressDefinition ReadSimple(YamlMappingNode root, string source)
    {
        var host = Scalar(root, "host")!;
        var area = Scalar(root, "area") ?? AreaFromHost(host, null, source);
        var paths = new List<IngressPath>();
        if (root.Children.TryGetValue("paths", out var node) && node is YamlSequenceNode sequence)
        {
            foreach (var item in sequence.Children)
            {
                paths.Add(item switch
                {
                    YamlScalarNode s => new IngressPath(s.Value ?? string.Empty),
                    YamlMappingNode m => new IngressPath(Scalar(m, "path") ?? throw new AliasTableException($"{source}: a path entry of '{host}' has no path."), Scalar(m, "webSocket") == "true"),
                    _ => throw new AliasTableException($"{source}: paths of '{host}' must be strings or {{ path, webSocket }}."),
                });
            }
        }

        IngressSettings? settings = null;
        if (root.Children.TryGetValue("settings", out var settingsNode) && settingsNode is YamlMappingNode map)
        {
            settings = new IngressSettings(
                Scalar(map, "proxyBodySize") is { } size ? ParseSize(size) : null,
                Seconds(Scalar(map, "readTimeoutSeconds")),
                Seconds(Scalar(map, "sendTimeoutSeconds")),
                Seconds(Scalar(map, "connectTimeoutSeconds")),
                Scalar(map, "proxyBufferingOff") is { } off ? off == "true" : null,
                Scalar(map, "webSocketServices") == "true");
        }

        return new IngressDefinition(host, area.ToLowerInvariant(), paths, settings);
    }

    private static IEnumerable<IngressDefinition> ReadIngress(YamlMappingNode root, string source)
    {
        var annotations = Map(Map(root, "metadata"), "annotations");
        var annotated = Value(annotations, AreaAnnotation);
        var settings = ReadAnnotations(annotations);

        var rules = Sequence(Map(root, "spec"), "rules");
        foreach (var rule in rules.OfType<YamlMappingNode>())
        {
            var host = Scalar(rule, "host");
            if (host is null)
            {
                continue; // a default-backend rule has no host; nothing to alias
            }

            var paths = Sequence(Map(rule, "http"), "paths")
                .OfType<YamlMappingNode>()
                .Select(p => Scalar(p, "path"))
                .Where(p => p is not null)
                .Select(p => new IngressPath(LiteralPrefix(p!)))
                .ToList();
            yield return new IngressDefinition(host, (annotated ?? AreaFromHost(host, null, source)).ToLowerInvariant(), paths, settings);
        }
    }

    private static IngressSettings? ReadAnnotations(YamlMappingNode? annotations)
    {
        if (annotations is null)
        {
            return null;
        }

        var size = Value(annotations, NginxPrefix + "proxy-body-size");
        var read = Value(annotations, NginxPrefix + "proxy-read-timeout");
        var send = Value(annotations, NginxPrefix + "proxy-send-timeout");
        var connect = Value(annotations, NginxPrefix + "proxy-connect-timeout");
        var buffering = Value(annotations, NginxPrefix + "proxy-buffering");
        var webSocket = Value(annotations, NginxPrefix + "websocket-services");
        if (size is null && read is null && send is null && connect is null && buffering is null && webSocket is null)
        {
            return null;
        }

        return new IngressSettings(
            size is null ? null : ParseSize(size),
            Seconds(read),
            Seconds(send),
            Seconds(connect),
            buffering is null ? null : string.Equals(buffering, "off", StringComparison.OrdinalIgnoreCase),
            !string.IsNullOrWhiteSpace(webSocket));
    }

    /// <summary>A regex rule such as <c>/api(/|$)(.*)</c> covers everything under its literal start: <c>/api</c>.</summary>
    private static string LiteralPrefix(string path)
    {
        var end = path.IndexOfAny(['(', '[', '$', '^', '*', '+', '?', '\\', '{']);
        var literal = end < 0 ? path : path[..end];
        return literal.Length > 1 ? literal.TrimEnd('/') : literal;
    }

    private static string AreaFromHost(string host, string? hint, string source)
    {
        var label = host.Split('.')[0];
        foreach (var prefix in _environmentPrefixes)
        {
            if (label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                label = label[prefix.Length..];
                break;
            }
        }

        return _hostLabelAreas.TryGetValue(label, out var area)
            ? area
            : throw new AliasTableException(
                $"{source}: cannot tell which service '{host}' was ({hint ?? "its first label is not data, logic, localization, monitor, os or mail"}). "
                + $"Add the annotation '{AreaAnnotation}: <area>' to the ingress, or 'area:' to the simple form.");
    }

    private static int? Seconds(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var digits = text.Trim().TrimEnd('s', 'S');
        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            ? seconds
            : throw new AliasTableException($"'{text}' is not a timeout in seconds.");
    }

    private static string? Scalar(YamlMappingNode? map, string key)
        => map is not null && map.Children.TryGetValue(key, out var node) && node is YamlScalarNode s ? s.Value : null;

    private static string? Value(YamlMappingNode? map, string key) => Scalar(map, key);

    private static YamlMappingNode? Map(YamlMappingNode? map, string key)
        => map is not null && map.Children.TryGetValue(key, out var node) ? node as YamlMappingNode : null;

    private static IEnumerable<YamlNode> Sequence(YamlMappingNode? map, string key)
        => map is not null && map.Children.TryGetValue(key, out var node) && node is YamlSequenceNode s ? s.Children : [];
}
