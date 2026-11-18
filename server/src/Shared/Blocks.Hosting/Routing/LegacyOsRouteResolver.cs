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
/// <item>else, when logic and exactly one other non-os area serve it, that other area (<see cref="LogicYields"/>);</item>
/// <item>else os (no area, or more than one non-os area): unknown paths 404 under os, as before.</item>
/// </list>
/// A path whose first segment is an area name is an area path and is left alone, unless that area serves nothing there
/// for the method and the whole path is an old route of an area whose controller has the area's name (monitor's
/// <c>MonitorController</c>: <c>/api/Monitor/GetMonitorList</c> is <c>/api/monitor/Monitor/GetMonitorList</c>). Then it
/// goes to the one area that serves it; when several do, to the area the path names if it is one of them (logic's own
/// <c>MonitorController</c> has monitor's eight read routes at the same path), else by <see cref="LogicYields"/>; and it
/// stays put (404 as before) when none does or the tie stays.
/// <para>
/// Gateway paths. The public gateway sends <c>&lt;area&gt;/v4/&lt;rest&gt;</c> to <c>/api/&lt;area&gt;/&lt;rest&gt;</c>.
/// When it reached the old service through its host's ingress, that ingress sent some <c>/api/&lt;rest&gt;</c> to another
/// service (os host <c>/api/Key/*</c> to localization; the old data console's own-host os calls). The Api applies the old
/// hosts' default rule, the alias tool's rule for a path with no named backend, whichever host it was: an area path the
/// area serves for no method (area routes always win) goes to os when os serves <c>/api/&lt;rest&gt;</c> for the method,
/// else to the one other area that does (<see cref="LogicYields"/> settles logic and one other); a <c>&lt;rest&gt;</c>
/// that names an area resolves as the legacy os-host path would (monitor's old controller). The path loses the old
/// host's area segment: <c>/api/data/Log/GetLogs</c> becomes <c>/api/os/Log/GetLogs</c>. Nothing changes when no area,
/// or more than one, serves it (404 as before).
/// </para>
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
    /// The area a legacy path, or a gateway path to another service, goes to for <paramref name="method"/>; <c>null</c>
    /// when <paramref name="path"/> is neither (outside <c>/api/</c>, or an area path that stays put).
    /// <paramref name="httpContext"/> is handed to route constraints.
    /// </summary>
    public string? ResolveArea(string method, PathString path, HttpContext? httpContext = null) =>
        ResolveWithTail(method, path, httpContext, out _);

    /// <summary>
    /// <see cref="ResolveArea"/>, with the path to put after <c>/api/&lt;area&gt;</c>: the path after <c>/api</c> for a
    /// legacy path, the path after <c>/api/&lt;old host area&gt;</c> for a gateway path. Not named <c>Resolve</c>: the
    /// compatibility tool's GET write scan follows a call it cannot type to every method of that name in server/src, and a
    /// <c>Resolve</c> here became a false edge from localization's <c>Glossary/Get</c> into routing code
    /// (tools/CompatReplay/GetWriteScanner.cs, <c>NotFollowed</c>).
    /// </summary>
    private string? ResolveWithTail(string method, PathString path, HttpContext? httpContext, out PathString tail)
    {
        ArgumentException.ThrowIfNullOrEmpty(method);
        var table = CurrentTable();
        if (!TrySplit(path, out var first, out var rest))
        {
            tail = TrySplitAll(path, out _, out var all) ? all : PathString.Empty;
            return AreaNamedLegacyArea(table, method, path, httpContext)
                ?? GatewayCrossServiceArea(table, method, path, httpContext, out tail);
        }

        tail = rest;
        return LegacyArea(table, method, first, rest, httpContext);
    }

    /// <summary>The area a legacy os-host path <c>/api/&lt;first&gt;...</c> goes to (os when none or several others serve it).</summary>
    private static string LegacyArea(Table table, string method, string first, PathString rest, HttpContext? httpContext)
    {
        if (table.Matches(Areas.Os, method, first, rest, httpContext))
        {
            return Areas.Os;
        }

        var serving = _otherAreas.Where(area => table.Matches(area, method, first, rest, httpContext)).ToList();
        return serving.Count switch
        {
            0 => Areas.Os,
            1 => serving[0],
            _ => LogicYields(serving) ?? Areas.Os, // ambiguous
        };
    }

    /// <summary>
    /// For a gateway path <c>/api/&lt;area&gt;/&lt;rest&gt;</c> the area serves for no method: the area the old
    /// <c>&lt;area&gt;</c> host's ingress sent <c>/api/&lt;rest&gt;</c> to, with <paramref name="tail"/> =
    /// <c>/&lt;rest&gt;</c>; <c>null</c> when it stays put (see the class remarks).
    /// </summary>
    private string? GatewayCrossServiceArea(Table table, string method, PathString path, HttpContext? httpContext, out PathString tail)
    {
        tail = PathString.Empty;
        if (!TrySplitAll(path, out var first, out var rest) || !Areas.All.Contains(first))
        {
            return null;
        }

        var host = Areas.Normalize(first);
        var hostRest = new PathString(rest.Value![(first.Length + 1)..]);
        if (!TrySplitAll(_api.Add(hostRest), out var second, out _)
            || table.MatchesAnyMethod(host, second, hostRest, httpContext))
        {
            return null;
        }

        if (Areas.All.Contains(second))
        {
            // An old path that names an area (monitor's /api/Monitor/GetMonitorList) resolves as the legacy os-host path;
            // when the named area serves it (/api/os/data/gateway) it stays put.
            var named = AreaNamedLegacyArea(table, method, _api.Add(hostRest), httpContext);
            tail = named is null || named == host ? PathString.Empty : hostRest;
            return named == host ? null : named;
        }

        var target = table.Matches(Areas.Os, method, second, hostRest, httpContext)
            ? Areas.Os
            : _otherAreas.Where(area => area != host && table.Matches(area, method, second, hostRest, httpContext)).ToList() switch
            {
                [] => null,
                [var single] => single,
                var several => LogicYields(several),
            };
        if (target is null || target == host)
        {
            return null;
        }

        tail = hostRest;
        return target;
    }

    /// <summary>
    /// The tie-break between logic and one other non-os area that serve the same legacy path: the other area. logic's
    /// copies of other areas' routes (<c>Health/*</c>, <c>Language/Gets</c>, <c>Monitor/*</c>) are facades over that
    /// area's services through the in-process drivers; the old consoles called the owning area for them (monitor's
    /// console through <c>BLOCKS_MONITOR_BASE_URL</c>), and these legacy paths resolved to the owning area before logic
    /// folded in. Old logic-host callers keep reaching logic's copy through the logic host's alias
    /// (<c>/api/logic/...</c>). <c>null</c> when logic is not one of them or more than one other area remains.
    /// </summary>
    private static string? LogicYields(IReadOnlyList<string> serving)
    {
        if (!serving.Contains(Areas.Logic))
        {
            return null;
        }

        var others = serving.Where(area => area != Areas.Logic).ToList();
        return others.Count == 1 ? others[0] : null;
    }

    /// <summary>
    /// Every area with an endpoint matching the legacy path for <paramref name="method"/> (os first, then data, logic,
    /// localization, monitor); empty when none does or <paramref name="path"/> is not a legacy path. For diagnostics and
    /// tests; <see cref="ResolveArea"/> decides.
    /// </summary>
    public IReadOnlyList<string> AreasServing(string method, PathString path, HttpContext? httpContext = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(method);
        var table = CurrentTable();
        if (!TrySplit(path, out var first, out var rest))
        {
            return AreaNamedServing(table, method, path, httpContext, out _) ?? [];
        }

        return [.. _allAreas.Where(area => table.Matches(area, method, first, rest, httpContext))];
    }

    /// <summary>
    /// Whether <paramref name="area"/> has an endpoint at <c>/api/&lt;area&gt;&lt;rest&gt;</c> for
    /// <paramref name="method"/> (<c>null</c>: any method). For diagnostics and tests.
    /// </summary>
    public bool AreaServes(string area, string? method, PathString rest, HttpContext? httpContext = null)
    {
        var name = Areas.Normalize(area);
        return TrySplitAll(_api.Add(rest), out var first, out _) && CurrentTable().Matches(name, method, first, rest, httpContext);
    }

    /// <summary>
    /// For <c>/api/&lt;area name&gt;/...</c>: the area the whole path goes to when it is read as an old route
    /// (<c>/api/&lt;area&gt;/&lt;area name&gt;/...</c>), because the named area itself serves nothing at the area path for
    /// <paramref name="method"/>: the one area serving it, or among several the area the path names (monitor's
    /// <c>/api/Monitor/GetMonitorList</c> over logic's copy), else <see cref="LogicYields"/>. <c>null</c> otherwise (an
    /// ordinary area path, or a tie: the path is left as it is).
    /// </summary>
    private static string? AreaNamedLegacyArea(Table table, string method, PathString path, HttpContext? httpContext)
    {
        var serving = AreaNamedServing(table, method, path, httpContext, out var named);
        return serving?.Count switch
        {
            null or 0 => null,
            1 => serving[0],
            _ => serving.Contains(named!) ? named : LogicYields(serving),
        };
    }

    /// <summary>
    /// For <c>/api/&lt;area name&gt;/...</c> that the named area does not serve at the area path: every area serving the
    /// whole path as an old route. <c>null</c> when the path is not of that form or the named area serves it.
    /// </summary>
    private static List<string>? AreaNamedServing(Table table, string method, PathString path, HttpContext? httpContext, out string? named)
    {
        named = null;
        if (!TrySplitAll(path, out var first, out var rest) || !Areas.All.Contains(first))
        {
            return null;
        }

        // The area path itself: /api/<area>/<second>/...
        named = Areas.Normalize(first);
        var areaRest = new PathString(rest.Value![(first.Length + 1)..]);
        if (areaRest.HasValue && areaRest.Value!.Length > 1)
        {
            var value = areaRest.Value!;
            var end = value.IndexOf('/', 1);
            var second = end < 0 ? value[1..] : value[1..end];
            if (second.Length != 0 && table.Matches(named, method, second, areaRest, httpContext))
            {
                return null;
            }
        }

        // Only a literal segment equal to the area name counts: a parameter route such as
        // api/<area>/{tenant}/Reports would otherwise read the area name as its parameter and claim the path.
        return [.. _allAreas.Where(area => table.MatchesLiteral(area, method, first, rest, httpContext))];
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

        var area = ResolveWithTail(method, request.Path, context, out var tail);
        if (area is null)
        {
            return false;
        }

        rewritten = _api.Add("/" + area).Add(tail);
        return true;
    }

    /// <summary><c>/api/&lt;first&gt;[/...]</c> with <c>first</c> not an area: <paramref name="rest"/> is the path after <c>/api</c>.</summary>
    private static bool TrySplit(PathString path, out string first, out PathString rest) =>
        TrySplitAll(path, out first, out rest) && !Areas.All.Contains(first);

    /// <summary><c>/api/&lt;first&gt;[/...]</c>, whatever <c>first</c> is: <paramref name="rest"/> is the path after <c>/api</c>.</summary>
    private static bool TrySplitAll(PathString path, out string first, out PathString rest)
    {
        first = string.Empty;
        if (!path.StartsWithSegments(_api, StringComparison.OrdinalIgnoreCase, out rest) || !rest.HasValue)
        {
            return false;
        }

        var value = rest.Value!;
        var end = value.IndexOf('/', 1);
        first = end < 0 ? value[1..] : value[1..end];
        return first.Length != 0;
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

        public bool Matches(string area, string? method, string first, PathString rest, HttpContext? httpContext)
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

        /// <summary><see cref="Matches"/> for any HTTP method: the area has an endpoint at the path.</summary>
        public bool MatchesAnyMethod(string area, string first, PathString rest, HttpContext? httpContext) =>
            Matches(area, method: null, first, rest, httpContext);

        public bool MatchesLiteral(string area, string method, string first, PathString rest, HttpContext? httpContext)
        {
            if (!_byLiteral.TryGetValue(area, out var byLiteral) || !byLiteral.TryGetValue(first, out var literal))
            {
                return false;
            }

            var path = _api.Add("/" + area).Add(rest);
            return literal.Exists(c => c.Matches(method, path, httpContext));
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

        /// <summary>Whether the endpoint takes <paramref name="path"/> for <paramref name="method"/> (null: any method).</summary>
        public bool Matches(string? method, PathString path, HttpContext? httpContext)
        {
            if (method is not null && _methods is not null && !_methods.Contains(method, StringComparer.OrdinalIgnoreCase))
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
