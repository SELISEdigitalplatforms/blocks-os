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
/// ("$.items[0].name"), "body" or "decode:old" / "decode:new". Values are filled only for status and headers; body
/// values never are (they can hold tokens), and Set-Cookie values arrive already redacted.
/// </summary>
public sealed record Difference(DifferenceKind Kind, string Name, string? OldValue = null, string? NewValue = null);

public sealed record CompareResult(IReadOnlyList<Difference> Differences, int OldStatus, int NewStatus, IReadOnlyDictionary<string, string>? OldHeaders = null)
{
    public bool Equal => Differences.Count == 0;
}

/// <summary>Compares two responses on status, the headers clients depend on (design 11.1) and the normalised body.</summary>
public static class Comparer
{
    /// <summary>Headers a client depends on. Anything else (Date, Server, trace headers) is not compared.</summary>
    public static readonly IReadOnlyList<string> ComparedHeaders =
    [
        "Content-Type", "Content-Encoding", "Content-Disposition", "Cache-Control", "ETag", "Location", "Content-Security-Policy",
        "Access-Control-Allow-Origin", "Access-Control-Allow-Credentials", "Access-Control-Allow-Methods",
        "Access-Control-Allow-Headers", "Access-Control-Expose-Headers", "Access-Control-Max-Age", "Deprecation", "Sunset", "Link",
        "Vary", "Allow", "WWW-Authenticate", "Retry-After", "Set-Cookie",
    ];

    private static readonly HashSet<string> SetLike = new(StringComparer.OrdinalIgnoreCase)
    {
        "Vary", "Allow", "Access-Control-Allow-Methods", "Access-Control-Allow-Headers", "Access-Control-Expose-Headers",
    };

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

        var list = values.ToList();
        if (name.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase))
        {
            return string.Join(" | ", list.Select(NormaliseCookie).Order(StringComparer.Ordinal));
        }

        var value = string.Join(", ", list);
        if (SetLike.Contains(name))
        {
            return string.Join(", ", value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(t => t.ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal));
        }

        return name.ToLowerInvariant() switch
        {
            "content-type" => NormaliseContentType(value),
            "location" => NormaliseLocation(value, response.RequestMessage?.RequestUri?.Authority),
            _ => value,
        };
    }

    /// <summary>name=[redacted] plus the attributes in lower case, sorted; Expires and Max-Age keep no value (they move with the clock).</summary>
    private static string NormaliseCookie(string cookie)
    {
        var parts = cookie.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return string.Empty;
        }

        var name = parts[0].Split('=', 2)[0].Trim();
        var attributes = parts.Skip(1).Select(a =>
        {
            var pair = a.Split('=', 2);
            var key = pair[0].Trim().ToLowerInvariant();
            return key is "expires" or "max-age" || pair.Length == 1 ? key : $"{key}={pair[1].Trim()}";
        }).Order(StringComparer.Ordinal);
        return string.Join("; ", new[] { $"{name}={ReportWriter.Redacted}" }.Concat(attributes));
    }

    private static string NormaliseContentType(string value) =>
        MediaTypeHeaderValue.TryParse(value, out var parsed)
            ? $"{parsed.MediaType?.ToLowerInvariant()}{(parsed.CharSet is null ? string.Empty : "; charset=" + parsed.CharSet.ToLowerInvariant())}"
            : value;

    /// <summary>An absolute Location to the answering service itself compares by path and query; to any other host it keeps the host.</summary>
    private static string NormaliseLocation(string value, string? ownAuthority)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            return value;
        }

        return ownAuthority is not null && uri.Authority.Equals(ownAuthority, StringComparison.OrdinalIgnoreCase)
            ? uri.PathAndQuery
            : value;
    }

    private static void CompareBodies(HttpResponseMessage oldResponse, HttpResponseMessage newResponse, NormaliseRules.Effective rules, List<Difference> differences)
    {
        if (rules.IgnoreBody)
        {
            return;
        }

        var (oldBytes, oldError) = ReadBody(oldResponse);
        var (newBytes, newError) = ReadBody(newResponse);
        if (oldError || newError)
        {
            if (oldError)
            {
                differences.Add(new Difference(DifferenceKind.Body, "decode:old"));
            }

            if (newError)
            {
                differences.Add(new Difference(DifferenceKind.Body, "decode:new"));
            }

            return;
        }

        if (oldBytes.Length == 0 && newBytes.Length == 0)
        {
            return;
        }

        if (IsJson(oldResponse) && IsJson(newResponse)
            && TryParse(oldBytes, out var oldJson) && TryParse(newBytes, out var newJson))
        {
            DiffJson(oldJson, newJson, "$", null, rules, differences);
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

    private static string Kind(JsonNode? node) => node is null ? "null" : node.GetValueKind().ToString();

    private static void DiffJson(JsonNode? oldNode, JsonNode? newNode, string path, string? key, NormaliseRules.Effective rules, List<Difference> differences)
    {
        switch (oldNode, newNode)
        {
            case (JsonObject o, JsonObject n):
                var keys = o.Select(p => p.Key).Concat(n.Select(p => p.Key))
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
                foreach (var name in keys)
                {
                    var hasOld = o.TryGetPropertyValue(name, out var oldChild);
                    var hasNew = n.TryGetPropertyValue(name, out var newChild);
                    var childPath = $"{path}.{name}";
                    if (hasOld != hasNew)
                    {
                        differences.Add(new Difference(DifferenceKind.Body, childPath));
                    }
                    else if (rules.IgnoreKeys.Contains(name))
                    {
                        // Only the value is skipped: the key must be there on both sides with the same JSON kind.
                        if (Kind(oldChild) != Kind(newChild))
                        {
                            differences.Add(new Difference(DifferenceKind.Body, childPath));
                        }
                    }
                    else
                    {
                        DiffJson(oldChild, newChild, childPath, name, rules, differences);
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
                    DiffJson(oa[i], na[i], $"{path}[{i}]", key, rules, differences);
                }

                break;
            case (JsonValue ov, JsonValue nv):
                if (!ScalarEqual(ov, nv, key, rules))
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

    /// <summary>Same JSON kind and, for numbers, the same raw text (1 and 1.0 differ); strings may match a value pattern scoped to the key.</summary>
    private static bool ScalarEqual(JsonValue a, JsonValue b, string? key, NormaliseRules.Effective rules)
    {
        if (a.GetValueKind() != b.GetValueKind())
        {
            return false;
        }

        if (a.TryGetValue<string>(out var sa) && b.TryGetValue<string>(out var sb))
        {
            if (sa == sb)
            {
                return true;
            }

            return rules.ValuePatterns.Any(p =>
                (p.Keys is null || (key is not null && p.Keys.Contains(key))) && p.Regex.IsMatch(sa) && p.Regex.IsMatch(sb));
        }

        return a.ToJsonString() == b.ToJsonString();
    }

    private static (byte[] Bytes, bool Failed) ReadBody(HttpResponseMessage response)
    {
        var raw = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
        var encoding = response.Content.Headers.ContentEncoding.FirstOrDefault()?.ToLowerInvariant();
        if (raw.Length == 0 || encoding is null)
        {
            return (raw, false);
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
            return (output.ToArray(), false);
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            return (raw, true);
        }
    }
}
