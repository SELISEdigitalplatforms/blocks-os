using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.Routing.Template;
using Microsoft.Extensions.Primitives;

namespace Blocks.Hosting.Routing;

/// <summary>
/// Picks the area for a legacy os-host path <c>/api/&lt;path&gt;</c> (one whose first segment is not an area):
/// <list type="number">
/// <item>os, when an os endpoint matches <c>/api/os/&lt;path&gt;</c> for the method;</item>
/// <item>else the one other area (data, logic, localization, monitor) with an endpoint matching
/// <c>/api/&lt;area&gt;/&lt;path&gt;</c> for the method;</item>
/// <item>else os (no area, or more than one non-os area): unknown paths 404 under os, as before.</item>
/// </list>
/// Matching runs against the app's <see cref="EndpointDataSource"/> with routing's own pieces: each
/// <see cref="RouteEndpoint"/>'s <see cref="RoutePattern"/> through a <see cref="TemplateMatcher"/> (literals
/// case-insensitive, parameters, optional parameters, defaults, catch-alls), its constraints through
/// <see cref="ParameterPolicyFactory"/>, and its <see cref="IHttpMethodMetadata"/> (none: any method). Only endpoints
/// whose template starts with the literals <c>api/&lt;area&gt;/</c> count. The table is built on first use and rebuilt
/// after the data source's change token fires (for example when MVC's actions change).
/// </summary>
public sealed class LegacyOsRouteResolver(EndpointDataSource endpoints, ParameterPolicyFactory policies)
{
    private static readonly PathString _api = new("/api");
    private static readonly string[] _otherAreas = [Areas.Data, Areas.Logic, Areas.Localization, Areas.Monitor];
    private static readonly string[] _allAreas = [Areas.Os, .. _otherAreas];

    private volatile Table? _table;

    /// <summary>
    /// The area a legacy path goes to for <paramref name="method"/>; <c>null</c> when <paramref name="path"/> is not a
    /// legacy path (outside <c>/api/</c>, or its first segment is already an area). <paramref name="httpContext"/>
    /// is handed to route constraints.
    /// </summary>
    public string? ResolveArea(string method, PathString path, HttpContext? httpContext = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(method);
        if (!TrySplit(path, out var first, out var rest))
        {
            return null;
        }

        var table = CurrentTable();
        if (table.Matches(Areas.Os, method, first, rest, httpContext))
        {
            return Areas.Os;
        }

        string? only = null;
        foreach (var area in _otherAreas)
        {
            if (table.Matches(area, method, first, rest, httpContext))
            {
                if (only is not null)
                {
                    return Areas.Os; // ambiguous
                }

                only = area;
            }
        }

        return only ?? Areas.Os;
    }

    /// <summary>
    /// Every area with an endpoint matching the legacy path for <paramref name="method"/> (os first, then data, logic,
    /// localization, monitor); empty when none does or <paramref name="path"/> is not a legacy path. For diagnostics and
    /// tests; <see cref="ResolveArea"/> decides.
    /// </summary>
    public IReadOnlyList<string> AreasServing(string method, PathString path, HttpContext? httpContext = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(method);
        if (!TrySplit(path, out var first, out var rest))
        {
            return [];
        }

        var table = CurrentTable();
        return [.. _allAreas.Where(area => table.Matches(area, method, first, rest, httpContext))];
    }

    /// <summary>
    /// The area path for the request's legacy path (<c>/api/&lt;area&gt;/&lt;path&gt;</c>); false when it is not a
    /// legacy path. A CORS preflight is placed by the method it announces (<c>Access-Control-Request-Method</c>), so it
    /// lands in the same area as the request that follows it.
    /// </summary>
    public bool TryRewrite(HttpContext context, out PathString rewritten)
    {
        ArgumentNullException.ThrowIfNull(context);
        var request = context.Request;
        rewritten = request.Path;

        var method = request.Method;
        if (HttpMethods.IsOptions(method)
            && !StringValues.IsNullOrEmpty(request.Headers.Origin)
            && !StringValues.IsNullOrEmpty(request.Headers.AccessControlRequestMethod))
        {
            method = request.Headers.AccessControlRequestMethod.ToString();
        }

        var area = ResolveArea(method, request.Path, context);
        if (area is null)
        {
            return false;
        }

        TrySplit(request.Path, out _, out var rest);
        rewritten = _api.Add("/" + area).Add(rest);
        return true;
    }

    /// <summary><c>/api/&lt;first&gt;[/...]</c> with <c>first</c> not an area: <paramref name="rest"/> is the path after <c>/api</c>.</summary>
    private static bool TrySplit(PathString path, out string first, out PathString rest)
    {
        first = string.Empty;
        if (!path.StartsWithSegments(_api, StringComparison.OrdinalIgnoreCase, out rest) || !rest.HasValue)
        {
            return false;
        }

        var value = rest.Value!;
        var end = value.IndexOf('/', 1);
        first = end < 0 ? value[1..] : value[1..end];
        return first.Length != 0 && !Areas.All.Contains(first);
    }

    private Table CurrentTable()
    {
        var table = _table;
        if (table is null || table.ChangeToken.HasChanged)
        {
            // Token first: a change while reading the endpoints then rebuilds again on the next request.
            var token = endpoints.GetChangeToken();
            table = Table.Build(endpoints.Endpoints, token, policies);
            _table = table;
        }

        return table;
    }

    private sealed class Table
    {
        // area -> first segment after the area (a literal) -> candidates
        private readonly Dictionary<string, Dictionary<string, List<Candidate>>> _byLiteral = new(StringComparer.Ordinal);
        // area -> candidates whose segment after the area is not a plain literal (parameter, catch-all, complex)
        private readonly Dictionary<string, List<Candidate>> _other = new(StringComparer.Ordinal);

        private Table(IChangeToken changeToken) => ChangeToken = changeToken;

        public IChangeToken ChangeToken { get; }

        public static Table Build(IReadOnlyList<Endpoint> endpoints, IChangeToken token, ParameterPolicyFactory policies)
        {
            var table = new Table(token);
            foreach (var endpoint in endpoints.OfType<RouteEndpoint>())
            {
                if (endpoint.Metadata.GetMetadata<ISuppressMatchingMetadata>()?.SuppressMatching == true)
                {
                    continue;
                }

                var pattern = endpoint.RoutePattern;
                if (pattern.PathSegments.Count < 3
                    || Literal(pattern.PathSegments[0]) is not { } api
                    || !api.Equals("api", StringComparison.OrdinalIgnoreCase)
                    || Literal(pattern.PathSegments[1]) is not { } segment
                    || !Areas.All.Contains(segment))
                {
                    continue;
                }

                var area = Areas.Normalize(segment);
                var candidate = Candidate.Create(endpoint, pattern, policies);
                if (Literal(pattern.PathSegments[2]) is { } literal)
                {
                    if (!table._byLiteral.TryGetValue(area, out var byLiteral))
                    {
                        table._byLiteral[area] = byLiteral = new Dictionary<string, List<Candidate>>(StringComparer.OrdinalIgnoreCase);
                    }

                    Add(byLiteral, literal, candidate);
                }
                else
                {
                    Add(table._other, area, candidate);
                }
            }

            return table;
        }

        public bool Matches(string area, string method, string first, PathString rest, HttpContext? httpContext)
        {
            List<Candidate>? literal = null;
            var hasLiteral = _byLiteral.TryGetValue(area, out var byLiteral) && byLiteral.TryGetValue(first, out literal);
            var hasOther = _other.TryGetValue(area, out var other);
            if (!hasLiteral && !hasOther)
            {
                return false;
            }

            var path = _api.Add("/" + area).Add(rest);
            return (literal?.Exists(c => c.Matches(method, path, httpContext)) ?? false)
                || (other?.Exists(c => c.Matches(method, path, httpContext)) ?? false);
        }

        private static void Add<TKey>(Dictionary<TKey, List<Candidate>> map, TKey key, Candidate candidate)
            where TKey : notnull
        {
            if (!map.TryGetValue(key, out var list))
            {
                map[key] = list = [];
            }

            list.Add(candidate);
        }

        private static string? Literal(RoutePatternPathSegment segment) =>
            segment.IsSimple && segment.Parts[0] is RoutePatternLiteralPart literal ? literal.Content : null;
    }

    private sealed class Candidate
    {
        private readonly TemplateMatcher _matcher;
        private readonly IReadOnlyList<string>? _methods;
        private readonly (string Name, IRouteConstraint Constraint)[] _constraints;

        private Candidate(TemplateMatcher matcher, IReadOnlyList<string>? methods, (string, IRouteConstraint)[] constraints)
        {
            _matcher = matcher;
            _methods = methods;
            _constraints = constraints;
        }

        public static Candidate Create(RouteEndpoint endpoint, RoutePattern pattern, ParameterPolicyFactory policies)
        {
            var matcher = new TemplateMatcher(new RouteTemplate(pattern), new RouteValueDictionary(pattern.Defaults));
            var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods is { Count: > 0 } m ? m : null;
            var constraints = new List<(string, IRouteConstraint)>();
            foreach (var (name, references) in pattern.ParameterPolicies)
            {
                var parameter = pattern.GetParameter(name);
                if (parameter is null)
                {
                    continue;
                }

                foreach (var reference in references)
                {
                    if (policies.Create(parameter, reference) is IRouteConstraint constraint)
                    {
                        constraints.Add((name, constraint));
                    }
                }
            }

            return new Candidate(matcher, methods, [.. constraints]);
        }

        public bool Matches(string method, PathString path, HttpContext? httpContext)
        {
            if (_methods is not null && !_methods.Contains(method, StringComparer.OrdinalIgnoreCase))
            {
                return false;
            }

            var values = new RouteValueDictionary();
            if (!_matcher.TryMatch(path, values))
            {
                return false;
            }

            foreach (var (name, constraint) in _constraints)
            {
                if (!constraint.Match(httpContext, route: null, name, values, RouteDirection.IncomingRequest))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
