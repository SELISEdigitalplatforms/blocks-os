using System.Text.RegularExpressions;

namespace CompatReplay;

/// <summary>Route template helpers shared by the corpus builder and the access-log importer.</summary>
internal static partial class RouteTemplates
{
    public static readonly string[] Areas = ["os", "data", "logic", "localization", "monitor"];

    private const string GuidFixture = "00000000-0000-0000-0000-000000000001";

    [GeneratedRegex(@"\{(\*{0,2})([A-Za-z_]\w*)(?::([^}?]*))?\??\}")]
    private static partial Regex Parameter();

    /// <summary>Where an old route is served in the merged Api (design 7.1): api/&lt;area&gt;/&lt;route&gt;, with the documented exceptions.</summary>
    public static string NewTemplate(string area, string template)
    {
        if (template.StartsWith("api/", StringComparison.OrdinalIgnoreCase))
        {
            return $"api/{area}/{template[4..]}";
        }

        if (area == "logic" && template.Equals("SesEvents/Receive", StringComparison.OrdinalIgnoreCase))
        {
            return "logic/SesEvents/Receive";
        }

        if (area == "monitor" && template.Equals("health/databases", StringComparison.OrdinalIgnoreCase))
        {
            return "api/monitor/health/databases";
        }

        return template;
    }

    /// <summary>Replaces every route parameter with a fixture value fitting its constraint.</summary>
    public static string Fill(string template, IReadOnlyDictionary<string, string> values) =>
        Parameter().Replace(template, m =>
        {
            if (values.TryGetValue(m.Groups[2].Value, out var given))
            {
                return given;
            }

            if (m.Groups[1].Value.Length > 0)
            {
                return "compat/probe";
            }

            return m.Groups[3].Value.ToLowerInvariant() switch
            {
                "guid" => GuidFixture,
                "int" or "long" or "double" or "decimal" or "float" => "1",
                "bool" => "true",
                _ => "compat-fixture",
            };
        });

    /// <summary>
    /// How well a path matches a template, or null for no match: literals count 10, parameters 1, a catch-all costs 5.
    /// Literal segments compare case-insensitively, as ASP.NET routing does.
    /// </summary>
    public static int? Match(string template, string path)
    {
        var t = template.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var p = path.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var score = 0;
        for (var i = 0; i < t.Length; i++)
        {
            var segment = t[i];
            if (segment.StartsWith("{**", StringComparison.Ordinal) || segment.StartsWith("{*", StringComparison.Ordinal))
            {
                return i < p.Length ? score - 5 : null;
            }

            if (i >= p.Length)
            {
                return segment.EndsWith("?}", StringComparison.Ordinal) ? score : null;
            }

            if (segment.StartsWith('{'))
            {
                score += 1;
            }
            else if (segment.Equals(p[i], StringComparison.OrdinalIgnoreCase))
            {
                score += 10;
            }
            else
            {
                return null;
            }
        }

        return t.Length == p.Length ? score : null;
    }
}
