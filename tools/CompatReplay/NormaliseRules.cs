using System.Text.Json;
using System.Text.RegularExpressions;

namespace CompatReplay;

/// <summary>
/// What a JSON body comparison ignores or normalises (rules.json). <c>ignoreKeys</c> drop a property wherever it
/// appears (ids, trace ids); <c>valuePatterns</c> turn a string that fully matches into a named placeholder
/// (timestamps, GUIDs), so two different values of the same kind are equal but a value of another kind is not.
/// <c>endpoints</c> add keys and patterns for requests whose method and path match. Key names only, never values.
/// </summary>
public sealed class NormaliseRules
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    private readonly RuleSet _default;
    private readonly IReadOnlyList<EndpointRule> _endpoints;

    private NormaliseRules(RuleSet defaults, IReadOnlyList<EndpointRule> endpoints)
    {
        _default = defaults;
        _endpoints = endpoints;
    }

    public static NormaliseRules None { get; } = new(new RuleSet(), []);

    public static NormaliseRules Parse(string json)
    {
        var file = JsonSerializer.Deserialize<RulesFile>(json, Options) ?? new RulesFile();
        return new NormaliseRules(file.Default ?? new RuleSet(), file.Endpoints ?? []);
    }

    public static NormaliseRules Load(string path) => Parse(File.ReadAllText(path));

    /// <summary>The effective rules for one request: the defaults plus every endpoint entry that matches.</summary>
    public Effective For(string? method, IEnumerable<string> paths)
    {
        var keys = new HashSet<string>(_default.IgnoreKeys ?? [], StringComparer.OrdinalIgnoreCase);
        var patterns = new List<ValuePatternRule>(Compile(_default.ValuePatterns));
        var pathList = paths.ToList();
        var ignoreBody = false;
        foreach (var endpoint in _endpoints)
        {
            if (!string.IsNullOrEmpty(endpoint.Method)
                && !string.Equals(endpoint.Method, method, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!string.IsNullOrEmpty(endpoint.PathRegex)
                && !pathList.Any(p => Regex.IsMatch(p, endpoint.PathRegex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)))
            {
                continue;
            }

            ignoreBody |= endpoint.IgnoreBody;
            keys.UnionWith(endpoint.IgnoreKeys ?? []);
            patterns.AddRange(Compile(endpoint.ValuePatterns));
        }

        return new Effective(keys, patterns, ignoreBody);
    }

    private static IEnumerable<ValuePatternRule> Compile(IEnumerable<ValuePattern>? patterns) =>
        (patterns ?? []).Select(p => new ValuePatternRule(
            p.Name ?? "value",
            new Regex(p.Regex ?? "(?!)", RegexOptions.CultureInvariant),
            p.Keys is { Count: > 0 } ? new HashSet<string>(p.Keys, StringComparer.OrdinalIgnoreCase) : null));

    /// <summary>A pattern, with the property names it is limited to (null: any string value).</summary>
    public sealed record ValuePatternRule(string Name, Regex Regex, HashSet<string>? Keys);

    public sealed record Effective(HashSet<string> IgnoreKeys, IReadOnlyList<ValuePatternRule> ValuePatterns, bool IgnoreBody);

    private sealed class RulesFile
    {
        public RuleSet? Default { get; set; }

        public List<EndpointRule>? Endpoints { get; set; }
    }

    private class RuleSet
    {
        public List<string>? IgnoreKeys { get; set; }

        public List<ValuePattern>? ValuePatterns { get; set; }
    }

    private sealed class EndpointRule : RuleSet
    {
        public string? Method { get; set; }

        public string? PathRegex { get; set; }

        /// <summary>Skip the body comparison (the console HTML differs by build hash; its headers are still compared).</summary>
        public bool IgnoreBody { get; set; }
    }

    private sealed class ValuePattern
    {
        public string? Name { get; set; }

        public string? Regex { get; set; }

        /// <summary>Property names the pattern applies to; absent means every string value.</summary>
        public List<string>? Keys { get; set; }
    }
}
