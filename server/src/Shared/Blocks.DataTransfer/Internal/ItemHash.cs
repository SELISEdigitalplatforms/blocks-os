using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Blocks.DataTransfer.Internal;

/// <summary>
/// The hash of one item: lowercase hex SHA-256 over its canonical JSON (object keys sorted, null properties left out,
/// array order kept), with the given top-level properties left out. The same content always gives the same hash,
/// whatever its key order, so an item read back from a file hashes the same as the item that was written.
/// </summary>
internal static class ItemHash
{
    public static string Compute<T>(T item, IEnumerable<string>? ignore)
    {
        var node = item switch
        {
            null => null,
            JsonNode json => json,
            _ => JsonSerializer.SerializeToNode(item, item.GetType(), DataTransferJson.Options),
        };
        var skip = ignore is null ? null : new HashSet<string>(ignore, StringComparer.Ordinal);
        var text = new StringBuilder();
        Write(text, node, skip);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private static void Write(StringBuilder text, JsonNode? node, HashSet<string>? skip)
    {
        switch (node)
        {
            case JsonObject obj:
                text.Append('{');
                var first = true;
                foreach (var (key, value) in obj.Where(p => p.Value is not null && (skip is null || !skip.Contains(p.Key))).OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    if (!first) text.Append(',');
                    first = false;
                    text.Append(JsonSerializer.Serialize(key)).Append(':');
                    Write(text, value, null);
                }
                text.Append('}');
                break;
            case JsonArray array:
                text.Append('[');
                for (var i = 0; i < array.Count; i++)
                {
                    if (i > 0) text.Append(',');
                    Write(text, array[i], null);
                }
                text.Append(']');
                break;
            case null:
                text.Append("null");
                break;
            default:
                text.Append(node.ToJsonString());
                break;
        }
    }
}
