using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CompatReplay;

public enum DifferenceKind
{
    Status,
    Header,
    Body,
    Transport,
}

/// <summary>
/// One difference between the old and the new answer. <see cref="Name"/> is "status", a header name, a JSON path
/// ("$.items[0].name") or "body". Values are filled only for status and for headers outside the sensitive list;
/// body values never are (they can hold tokens).
/// </summary>
public sealed record Difference(DifferenceKind Kind, string Name, string? OldValue = null, string? NewValue = null);

public sealed record CompareResult(IReadOnlyList<Difference> Differences, int OldStatus, int NewStatus, IReadOnlyDictionary<string, string>? OldHeaders = null)
{
    public bool Equal => Differences.Count == 0;
}

/// <summary>Compares two responses on status, the headers clients depend on (design 11.1) and the normalised body.</summary>
public static class Comparer
{
    /// <summary>Headers a client depends on. Anything else (Date, Server, Set-Cookie, trace headers) is not compared.</summary>
    public static readonly IReadOnlyList<string> ComparedHeaders =
    [
        "Content-Type", "Content-Encoding", "Cache-Control", "ETag", "Location", "Content-Security-Policy",
        "Access-Control-Allow-Origin", "Access-Control-Allow-Credentials", "Access-Control-Allow-Methods",
        "Access-Control-Allow-Headers", "Deprecation", "Sunset", "Link",
    ];

    public static CompareResult Compare(HttpResponseMessage oldResponse, HttpResponseMessage newResponse, NormaliseRules rules)
    {
        var differences = new List<Difference>();
        var oldStatus = (int)oldResponse.StatusCode;
        var newStatus = (int)newResponse.StatusCode;
        if (oldStatus != newStatus)
        {
            differences.Add(new Difference(DifferenceKind.Status, "status", oldStatus.ToString(), newStatus.ToString()));
        }

        var oldHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in ComparedHeaders)
        {
            var oldValue = HeaderValue(oldResponse, name);
            if (oldValue is not null)
            {
                oldHeaders[name] = oldValue;
            }

            var newValue = HeaderValue(newResponse, name);
            if (!string.Equals(oldValue, newValue, StringComparison.Ordinal))
            {
                differences.Add(new Difference(DifferenceKind.Header, name, oldValue, newValue));
            }
        }

        var paths = new[] { oldResponse.RequestMessage?.RequestUri?.AbsolutePath, newResponse.RequestMessage?.RequestUri?.AbsolutePath }
            .Where(p => p is not null).Select(p => p!);
        var method = (newResponse.RequestMessage ?? oldResponse.RequestMessage)?.Method.Method;
        CompareBodies(oldResponse, newResponse, rules.For(method, paths), differences);

        return new CompareResult(differences, oldStatus, newStatus, oldHeaders);
    }

    private static string? HeaderValue(HttpResponseMessage response, string name)
    {
        IEnumerable<string>? values = null;
        if (!response.Headers.TryGetValues(name, out values))
        {
            response.Content.Headers.TryGetValues(name, out values);
        }

        if (values is null)
        {
            return null;
        }

        var value = string.Join(", ", values);
        return name.ToLowerInvariant() switch
        {
            "content-type" => NormaliseContentType(value),
            "location" => NormaliseLocation(value),
            _ => value,
        };
    }

    private static string NormaliseContentType(string value) =>
        MediaTypeHeaderValue.TryParse(value, out var parsed)
            ? $"{parsed.MediaType?.ToLowerInvariant()}{(parsed.CharSet is null ? string.Empty : "; charset=" + parsed.CharSet.ToLowerInvariant())}"
            : value;

    private static string NormaliseLocation(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri.PathAndQuery : value;

    private static void CompareBodies(HttpResponseMessage oldResponse, HttpResponseMessage newResponse, NormaliseRules.Effective rules, List<Difference> differences)
    {
        if (rules.IgnoreBody)
        {
            return;
        }

        var oldBytes = ReadBody(oldResponse);
        var newBytes = ReadBody(newResponse);
        if (oldBytes.Length == 0 && newBytes.Length == 0)
        {
            return;
        }

        if (IsJson(oldResponse) && IsJson(newResponse)
            && TryParse(oldBytes, out var oldJson) && TryParse(newBytes, out var newJson))
        {
            DiffJson(oldJson, newJson, "$", rules, differences);
            return;
        }

        if (!oldBytes.AsSpan().SequenceEqual(newBytes))
        {
            differences.Add(new Difference(DifferenceKind.Body, "body"));
        }
    }

    private static bool IsJson(HttpResponseMessage response)
    {
        var mediaType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
        return mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
            || mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryParse(byte[] bytes, out JsonNode? node)
    {
        try
        {
            node = bytes.Length == 0 ? null : JsonNode.Parse(bytes);
            return true;
        }
        catch (JsonException)
        {
            node = null;
            return false;
        }
    }

    private static void DiffJson(JsonNode? oldNode, JsonNode? newNode, string path, NormaliseRules.Effective rules, List<Difference> differences)
    {
        switch (oldNode, newNode)
        {
            case (JsonObject o, JsonObject n):
                var keys = o.Select(p => p.Key).Concat(n.Select(p => p.Key))
                    .Where(k => !rules.IgnoreKeys.Contains(k))
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
                foreach (var key in keys)
                {
                    var hasOld = o.TryGetPropertyValue(key, out var oldChild);
                    var hasNew = n.TryGetPropertyValue(key, out var newChild);
                    var childPath = $"{path}.{key}";
                    if (hasOld != hasNew)
                    {
                        differences.Add(new Difference(DifferenceKind.Body, childPath));
                    }
                    else
                    {
                        DiffJson(oldChild, newChild, childPath, rules, differences);
                    }
                }

                break;
            case (JsonArray oa, JsonArray na):
                if (oa.Count != na.Count)
                {
                    differences.Add(new Difference(DifferenceKind.Body, $"{path}.length"));
                }

                for (var i = 0; i < Math.Min(oa.Count, na.Count); i++)
                {
                    DiffJson(oa[i], na[i], $"{path}[{i}]", rules, differences);
                }

                break;
            case (JsonValue ov, JsonValue nv):
                if (!ScalarEqual(ov, nv, rules))
                {
                    differences.Add(new Difference(DifferenceKind.Body, path));
                }

                break;
            default:
                if (oldNode is null && newNode is null)
                {
                    break;
                }

                differences.Add(new Difference(DifferenceKind.Body, path));
                break;
        }
    }

    private static bool ScalarEqual(JsonValue a, JsonValue b, NormaliseRules.Effective rules)
    {
        if (a.TryGetValue<string>(out var sa) && b.TryGetValue<string>(out var sb))
        {
            if (sa == sb)
            {
                return true;
            }

            foreach (var (_, regex) in rules.ValuePatterns)
            {
                if (regex.IsMatch(sa) && regex.IsMatch(sb))
                {
                    return true;
                }
            }

            return false;
        }

        return JsonNode.DeepEquals(a, b);
    }

    private static byte[] ReadBody(HttpResponseMessage response)
    {
        var raw = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
        var encoding = response.Content.Headers.ContentEncoding.FirstOrDefault()?.ToLowerInvariant();
        if (raw.Length == 0 || encoding is null)
        {
            return raw;
        }

        try
        {
            using var input = new MemoryStream(raw);
            using Stream decoder = encoding switch
            {
                "gzip" => new GZipStream(input, CompressionMode.Decompress),
                "br" => new BrotliStream(input, CompressionMode.Decompress),
                "deflate" => new ZLibStream(input, CompressionMode.Decompress),
                _ => input,
            };
            using var output = new MemoryStream();
            decoder.CopyTo(output);
            return output.ToArray();
        }
        catch (InvalidDataException)
        {
            return raw;
        }
    }
}
