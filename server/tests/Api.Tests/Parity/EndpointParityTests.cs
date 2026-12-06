using System.Net;
using System.Text.Json;
using Blocks.Hosting.Routing;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests.Parity;

/// <summary>
/// No endpoint removed (Global Constraints): every (method, route) of an area's cut-off snapshot
/// (<c>Parity/snapshot/&lt;area&gt;.json</c>, Task 2) is served at <c>api/&lt;area&gt;/&lt;route&gt;</c> with the same
/// anonymous flag. One row per area; rows are added as areas fold in.
/// <para>
/// Templates are compared case-insensitively: the snapshot is camelCase-normalised and ASP.NET routing matches
/// literals case-insensitively anyway. Anonymous means what a client sees and what the snapshot tool recorded:
/// <c>[AllowAnonymous]</c>, or no <c>IAuthorizeData</c> at all (Genesis treats both as public).
/// </para>
/// <para>
/// <b>Host-level entries</b> (<c>ping</c>, <c>health/*</c>, <c>csp-report</c>, Swagger, SES) are not under
/// <c>api/&lt;area&gt;/</c>. Rule: they are served once, by the host, at their old path (Genesis maps <c>/ping</c>,
/// <c>/health/live</c>, <c>/health/ready</c> and Swagger as middleware, not endpoints); the test requests each and
/// expects neither 404 nor a server error. Exceptions, when their areas fold in: SES at <c>logic/SesEvents/Receive</c> and
/// monitor's <c>health/databases</c> at <c>api/monitor/health/databases</c> (design §7.1), checked as endpoints.
/// </para>
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class EndpointParityTests(ApiFactory api)
{
    private static readonly HashSet<string> HostLevelTemplates = new(StringComparer.OrdinalIgnoreCase)
    {
        "ping", "health/live", "health/ready", "swagger", "swagger/index.html", "swagger/v1/swagger.json", "csp-report",
    };

    public sealed record SnapshotEntry(string Area, string Method, string Template, bool Anonymous, string Source);

    /// <param name="AnyMethodByDesign">GraphQL and the SignalR hub: endpoints with no method metadata that take every method the snapshot lists.</param>
    private sealed record LiveEndpoint(string Area, string Method, string Template, bool Anonymous, bool AnyMethodByDesign);

    [Theory]
    [InlineData(Areas.Os)]
    [InlineData(Areas.Localization)]
    [InlineData(Areas.Data)]
    [InlineData(Areas.Monitor)]
    [InlineData(Areas.Logic)]
    public async Task Area_matches_snapshot(string area)
    {
        var snapshot = ReadSnapshot(area);
        snapshot.Should().NotBeEmpty();
        var live = LiveEndpoints();

        var missing = new List<string>();
        var wrongFlag = new List<string>();
        foreach (var entry in snapshot.Where(e => !HostLevelTemplates.Contains(e.Template)))
        {
            var expected = ExpectedTemplate(area, entry.Template);
            var match = live.FirstOrDefault(l =>
                (l.Method.Equals(entry.Method, StringComparison.OrdinalIgnoreCase) || (l.AnyMethodByDesign && l.Method == "*"))
                && l.Template.Equals(expected, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                missing.Add($"{entry.Method} {expected}");
            }
            else if (match.Anonymous != entry.Anonymous)
            {
                wrongFlag.Add($"{entry.Method} {expected}: anonymous {match.Anonymous}, snapshot {entry.Anonymous}");
            }
        }

        missing.Should().BeEmpty("every snapshot endpoint must be served under api/{0}/", area);
        wrongFlag.Should().BeEmpty();

        // Nothing in the area that the snapshot does not know (a new route here would be a design change).
        var expectedAll = snapshot.Select(e => (e.Method.ToUpperInvariant(), ExpectedTemplate(area, e.Template).ToUpperInvariant())).ToHashSet();
        live.Where(l => l.Area == area)
            .Select(l => $"{l.Method} {l.Template}")
            .Where(l => !expectedAll.Contains((l.Split(' ')[0].ToUpperInvariant(), l.Split(' ', 2)[1].ToUpperInvariant())))
            .Should().BeEmpty("the {0} area serves only its snapshot's endpoints", area);

        // Host-level entries: served once, at the old path.
        using var client = api.CreateTenantClient();
        foreach (var entry in snapshot.Where(e => HostLevelTemplates.Contains(e.Template)))
        {
            using var request = new HttpRequestMessage(new HttpMethod(entry.Method), "/" + entry.Template);
            using var response = await client.SendAsync(request);
            response.StatusCode.Should().NotBe(HttpStatusCode.NotFound, "{0} /{1} is served at host level", entry.Method, entry.Template);
            ((int)response.StatusCode).Should().BeLessThan(500, "{0} /{1} works", entry.Method, entry.Template);
        }
    }

    /// <summary>
    /// Nothing lost or added in total: the Api serves as many (method, route) pairs as the five snapshots list together,
    /// less the documented, intended merges (<see cref="DocumentedMerges"/>). Each area's pairs are counted where they
    /// are served: under <c>api/&lt;area&gt;/</c>, or at a moved host-level path. GraphQL and the hub take every method,
    /// so they count once per method their snapshot lists.
    /// </summary>
    [Fact]
    public void Total_endpoints_equal_the_sum_of_the_snapshots_less_documented_merges()
    {
        var snapshots = Areas.All.ToDictionary(a => a, ReadSnapshot, StringComparer.OrdinalIgnoreCase);
        var sum = snapshots.Values.Sum(s => s.Count);
        var live = LiveEndpoints();

        var served = new HashSet<(string Method, string Template)>();
        foreach (var (area, snapshot) in snapshots)
        {
            foreach (var entry in snapshot.Where(e => !HostLevelTemplates.Contains(e.Template)))
            {
                var expected = ExpectedTemplate(area, entry.Template);
                if (live.Any(l => l.Template.Equals(expected, StringComparison.OrdinalIgnoreCase)
                        && (l.Method.Equals(entry.Method, StringComparison.OrdinalIgnoreCase) || (l.AnyMethodByDesign && l.Method == "*"))))
                {
                    served.Add((entry.Method.ToUpperInvariant(), expected.ToUpperInvariant()));
                }
            }
        }

        // Live pairs that belong to an area: everything routed under api/<area>/, plus the moved host-level paths.
        var movedTargets = MovedHostLevel.Values.Select(v => v.ToUpperInvariant()).ToHashSet();
        var liveAreaCount = live
            .Where(l => movedTargets.Contains(l.Template.ToUpperInvariant())
                || Areas.All.Any(a => l.Template.StartsWith($"api/{a}/", StringComparison.OrdinalIgnoreCase)))
            .SelectMany(l => l.AnyMethodByDesign && l.Method == "*"
                ? snapshots.SelectMany(s => s.Value.Where(e => ExpectedTemplate(s.Key, e.Template).Equals(l.Template, StringComparison.OrdinalIgnoreCase))
                    .Select(e => (e.Method.ToUpperInvariant(), l.Template.ToUpperInvariant())))
                : [(l.Method.ToUpperInvariant(), l.Template.ToUpperInvariant())])
            .Distinct()
            .Count();
        liveAreaCount.Should().BePositive();

        // Host-level pairs, served once by the host whichever snapshots list them.
        var hostLevel = snapshots.Values.SelectMany(s => s).Where(e => HostLevelTemplates.Contains(e.Template))
            .Select(e => (e.Method.ToUpperInvariant(), e.Template.ToLowerInvariant())).Distinct().Count();

        (liveAreaCount + hostLevel).Should().Be(sum - DocumentedMerges(snapshots), "live total = sum of the snapshots less the documented merges");
        liveAreaCount.Should().Be(served.Count, "every live area pair is a snapshot pair");
    }

    /// <summary>
    /// The documented, intended merges (design §7.1, the host-level rule in this class's summary): a host-level entry
    /// (<c>ping</c>, <c>health/live</c>, <c>health/ready</c>, the three Swagger paths, <c>csp-report</c>) is served once
    /// by the host however many snapshots list it. At the cut-off the six shared ones are in all five snapshots and
    /// <c>csp-report</c> only in logic's: 6 x 5 - 6 = 24 entries merged. No area endpoint is merged.
    /// </summary>
    private static int DocumentedMerges(IReadOnlyDictionary<string, List<SnapshotEntry>> snapshots)
    {
        var hostLevel = snapshots.Values.SelectMany(s => s).Where(e => HostLevelTemplates.Contains(e.Template)).ToList();
        var merged = hostLevel.Count - hostLevel.Select(e => (e.Method.ToUpperInvariant(), e.Template.ToLowerInvariant())).Distinct().Count();
        merged.Should().Be(24, "six host-level routes are listed by all five snapshots");
        return merged;
    }

    [Fact]
    public void No_duplicate_method_and_template()
    {
        LiveEndpoints()
            .GroupBy(l => (l.Method.ToUpperInvariant(), l.Template.ToUpperInvariant()))
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key.Item1} {g.Key.Item2}")
            .Should().BeEmpty();
    }

    /// <summary>Host-level entries that moved under their area (design §7.1), checked as endpoints.</summary>
    private static readonly Dictionary<(string Area, string Template), string> MovedHostLevel = new()
    {
        [(Areas.Monitor, "health/databases")] = "api/monitor/health/databases",
        // MailBoxSyncService's SES receiver: outside /api, under the area name (SNS sends no tenant).
        [(Areas.Logic, "sesevents/receive")] = "logic/SesEvents/Receive",
        // The Tenant Function App's pod and service calls: outside /api, no tenant key (docs/function-app.md).
        [(Areas.Logic, "fn/runtime/bootstrap")] = "fn/runtime/bootstrap",
        [(Areas.Logic, "fn/runtime/session/refresh")] = "fn/runtime/session/refresh",
        [(Areas.Logic, "fn/runtime/secrets/{name}")] = "fn/runtime/secrets/{name}",
        [(Areas.Logic, "fn/runtime/monitor/batch")] = "fn/runtime/monitor/batch",
        [(Areas.Logic, "fn/monitor/service-batches")] = "fn/monitor/service-batches",
        [(Areas.Logic, "fn/service/deploys/callback")] = "fn/service/deploys/callback",
        [(Areas.Logic, "fn/service/runtime/snapshot")] = "fn/service/runtime/snapshot",
        [(Areas.Logic, "fn/service/runtime/monitor")] = "fn/service/runtime/monitor",
        [(Areas.Logic, "fn/service/runtime/run-grants/token")] = "fn/service/runtime/run-grants/token",
        [(Areas.Logic, "fn/service/runtime/run-grants/release")] = "fn/service/runtime/run-grants/release",
        [(Areas.Logic, "fn/.well-known/jwks.json")] = "fn/.well-known/jwks.json",
    };

    /// <summary>
    /// Authorization data that lets every caller through: logic's <c>[NotifierOptionalToken]</c> (a policy that always
    /// succeeds; <c>Notifier/Notify</c> checks the sender itself), which the snapshot recorded as anonymous.
    /// </summary>
    private static bool IsAdmittingEveryone(IAuthorizeData data) =>
        data.Policy == Api.Composition.Logic.NotifierOptionalTokenAttribute.PolicyName && data.Roles is null && data.AuthenticationSchemes is null;

    private static string ExpectedTemplate(string area, string template) =>
        MovedHostLevel.TryGetValue((area, template.ToLowerInvariant()), out var moved) ? moved
        : template.StartsWith("api/", StringComparison.OrdinalIgnoreCase) ? $"api/{area}/{template[4..]}" : template;

    private static List<SnapshotEntry> ReadSnapshot(string area)
    {
        var json = File.ReadAllText(RepoPaths.Output("Parity", "snapshot", area + ".json"));
        return JsonSerializer.Deserialize<List<SnapshotEntry>>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    private List<LiveEndpoint> LiveEndpoints()
    {
        var sources = api.Services.GetServices<EndpointDataSource>();
        var result = new List<LiveEndpoint>();
        foreach (var endpoint in sources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>())
        {
            var action = endpoint.Metadata.GetMetadata<ControllerActionDescriptor>();
            var area = action is null ? null : AreaRouteConvention.AreaFromNamespace(action.ControllerTypeInfo.Namespace);
            var anonymous = endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null
                || endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().All(IsAdmittingEveryone);
            var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["*"];
            foreach (var method in methods)
            {
                result.Add(new LiveEndpoint(area ?? string.Empty, method, endpoint.RoutePattern.RawText!.Trim('/'), anonymous,
                    endpoint.DisplayName is "GraphQL" or "Controller/notificationHub"));
            }
        }

        return result;
    }
}
