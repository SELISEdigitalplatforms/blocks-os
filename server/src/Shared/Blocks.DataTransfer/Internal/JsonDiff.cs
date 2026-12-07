using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Blocks.DataTransfer.Contracts;

namespace Blocks.DataTransfer.Internal;

/// <summary>
/// Field-level diff over the wire JSON (adapted from ProxyChangeSet.Diff, never called). A property is a dot path
/// with optional <c>[n]</c> indexes (<c>settings.alert.workflowId</c>, <c>nodes[0].name</c>). Object key order is
/// ignored, array order kept; a path missing on one side is null there.
/// </summary>
internal static partial class JsonDiff
{
    [GeneratedRegex(@"^(?<name>[^.\[\]]+)(?:\[(?<index>\d+)\])*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SegmentPattern();

    public static IReadOnlyList<FieldChange> Check<T>(T? mine, T? incoming, IEnumerable<string> properties)
    {
        var paths = properties?.ToList() ?? throw new ArgumentException("At least one property is required.", nameof(properties));
        if (paths.Count == 0) throw new ArgumentException("At least one property is required.", nameof(properties));
        var parsed = paths.Distinct(StringComparer.Ordinal).Select(p => (Path: p, Steps: Parse(p))).ToList();

        var left = ToNode(mine);
        var right = ToNode(incoming);
        var changes = new List<FieldChange>();
        foreach (var (path, steps) in parsed)
        {
            var a = Walk(left, steps);
            var b = Walk(right, steps);
            if (JsonNode.DeepEquals(a, b)) continue;
            changes.Add(new FieldChange { Field = path, Mine = a?.DeepClone(), Incoming = b?.DeepClone() });
        }

        return changes;
    }

    private static JsonNode? ToNode<T>(T? value) => value switch
    {
        null => null,
        JsonNode node => node,
        _ => JsonSerializer.SerializeToNode(value, value.GetType(), DataTransferJson.Options),
    };

    private static List<object> Parse(string path)
    {
        if (string.IsNullOrEmpty(path)) throw new ArgumentException("A property path is empty.", nameof(path));
        var steps = new List<object>();
        foreach (var segment in path.Split('.'))
        {
            var match = SegmentPattern().Match(segment);
            if (!match.Success) throw new ArgumentException($"The property path '{path}' is malformed.", nameof(path));
            steps.Add(match.Groups["name"].Value);
            foreach (Capture index in match.Groups["index"].Captures)
            {
                if (!int.TryParse(index.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var i))
                {
                    throw new ArgumentException($"The property path '{path}' is malformed.", nameof(path));
                }

                steps.Add(i);
            }
        }

        return steps;
    }

    private static JsonNode? Walk(JsonNode? node, List<object> steps)
    {
        foreach (var step in steps)
        {
            node = (node, step) switch
            {
                (JsonObject obj, string name) => obj[name],
                (JsonArray array, int index) => index < array.Count ? array[index] : null,
                _ => null,
            };
            if (node is null) return null;
        }

        return node;
    }
}
