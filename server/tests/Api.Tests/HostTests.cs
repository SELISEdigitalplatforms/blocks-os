using System.Net;
using Api.Composition;
using Api.Composition.Logic;
using Api.Composition.Os;
using Blocks.Genesis;
using Blocks.Hosting.Routing;
using Blocks.Secrets;
using FluentAssertions;
using Identifier.DomainService.Access;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Api.Tests;

/// <summary>
/// Host tests of the one Api (design §11, plan Task 26): it binds no consumer queue; Genesis's tenant validation covers
/// every controller, the SignalR hub and GraphQL; each area's filters and middleware run on that area only.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class HostTests(ApiFactory api)
{
    // ---- the Api binds no consumer queues ----

    /// <summary>
    /// Design §7.3: the Api declares its areas' queues (send side) but consumes none. Genesis consumes through a
    /// <c>RabbitMessageWorker</c> or <c>AzureMessageWorker</c> hosted service that dispatches to <c>IConsumer&lt;T&gt;</c>
    /// registrations (what <c>ApplicationConfigurations.ConfigureWorker</c> adds in the workers). The Api has neither,
    /// as registered by Program and as running.
    /// </summary>
    [Fact]
    public void Api_binds_no_consumer_queues()
    {
        static bool IsMessageWorker(Type? type) =>
            type is not null && (type.Name is "RabbitMessageWorker" or "AzureMessageWorker" || type.Name.EndsWith("MessageWorker", StringComparison.Ordinal));

        static bool IsConsumer(Type type) =>
            type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IConsumer<>);

        var descriptors = api.ServiceDescriptors;
        descriptors.Should().NotBeEmpty();
        descriptors.Where(d => IsConsumer(d.ServiceType)).Select(d => d.ServiceType.ToString())
            .Should().BeEmpty("the Api registers no message consumer");
        descriptors.Where(d => d.ServiceType == typeof(IHostedService) && IsMessageWorker(d.ImplementationType))
            .Select(d => d.ImplementationType!.FullName)
            .Should().BeEmpty("the Api starts no message worker");

        api.Services.GetServices<IHostedService>().Select(s => s.GetType())
            .Where(IsMessageWorker).Should().BeEmpty("no message worker runs in the Api");
        api.Services.GetServices<IHostedService>().Select(s => s.GetType())
            .Where(t => t.GetInterfaces().Any(IsConsumer)).Should().BeEmpty();
    }

    // ---- tenant validation covers every controller, the hub and GraphQL ----

    /// <summary>
    /// The Genesis tenant validation answers on a host no tenant owns, without <c>x-blocks-key</c> (its messages:
    /// <c>Not_Found: Application_Not_Found</c>, <c>BadRequest: Missing_Tenant_Key_Or_Id</c>).
    /// </summary>
    private static readonly string[] TenantValidationMessages = ["Application_Not_Found", "Missing_Tenant_Key_Or_Id"];

    /// <summary>
    /// Endpoints that are outside tenant validation by design (each is anonymous and needs no tenant), with the reason.
    /// </summary>
    private static readonly Dictionary<string, string> OutsideTenantValidation = new(StringComparer.OrdinalIgnoreCase)
    {
        ["logic/SesEvents/Receive"] = "SNS sends no tenant: SES stays outside /api (design §7.1)",
        ["api/monitor/health/databases"] = "short-circuited before Genesis, as the old monitor branch (design §7.1)",
        ["fn/runtime/bootstrap"] = FunctionAppOwnToken,
        ["fn/runtime/session/refresh"] = FunctionAppOwnToken,
        ["fn/runtime/secrets/{name}"] = FunctionAppOwnToken,
        ["fn/runtime/monitor/batch"] = FunctionAppOwnToken,
        ["fn/monitor/service-batches"] = FunctionAppOwnToken,
        ["fn/service/deploys/callback"] = FunctionAppOwnToken,
        ["fn/service/runtime/snapshot"] = FunctionAppOwnToken,
        ["fn/service/runtime/monitor"] = FunctionAppOwnToken,
        ["fn/service/runtime/run-grants/token"] = FunctionAppOwnToken,
        ["fn/service/runtime/run-grants/release"] = FunctionAppOwnToken,
        ["fn/.well-known/jwks.json"] = FunctionAppOwnToken,
    };

    /// <summary>Function App pods and the blocks-functions service send no tenant key: the tenant comes from their own token.</summary>
    private const string FunctionAppOwnToken = "pods / functions service: tenant from the caller's own token, outside /api (docs/function-app.md)";

    /// <summary>
    /// Every routed endpoint of the Api (each controller action, the hub and GraphQL), called on a host no tenant owns
    /// with no key, is refused by tenant validation before it runs; only <see cref="OutsideTenantValidation"/> is not.
    /// </summary>
    [Fact]
    public async Task Tenant_validation_covers_every_controller_the_hub_and_GraphQL()
    {
        var endpoints = api.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>().ToList();
        var controllers = endpoints.Count(e => e.Metadata.GetMetadata<ControllerActionDescriptor>() is not null);
        controllers.Should().BeGreaterThan(400, "every controller action is listed");
        endpoints.Should().Contain(e => e.DisplayName == "GraphQL");
        endpoints.Should().Contain(e => e.RoutePattern.RawText!.StartsWith(LogicArea.NotificationHubPath.TrimStart('/'), StringComparison.OrdinalIgnoreCase)
            || e.RoutePattern.RawText!.StartsWith(LogicArea.NotificationHubPath, StringComparison.OrdinalIgnoreCase));

        using var client = api.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("http://no-tenant.test"),
            AllowAutoRedirect = false,
        });

        var notCovered = new List<string>();
        var checkedCount = 0;
        foreach (var endpoint in endpoints)
        {
            var template = endpoint.RoutePattern.RawText!.Trim('/');
            if (OutsideTenantValidation.ContainsKey(template))
            {
                continue;
            }

            var methods = endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.IHttpMethodMetadata>()?.HttpMethods is { Count: > 0 } m
                ? m
                : ["POST"];
            var method = methods.Contains("GET") ? "GET" : methods[0];
            var path = "/" + Fill(endpoint.RoutePattern);
            using var request = new HttpRequestMessage(new HttpMethod(method), path);
            using var response = await client.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            checkedCount++;
            if (!TenantValidationMessages.Any(message => body.Contains(message, StringComparison.Ordinal)))
            {
                notCovered.Add($"{endpoint.DisplayName}: {method} {path} -> {(int)response.StatusCode} {Truncate(body)}");
            }
        }

        // Every controller action but the exempt ones, plus the hub and GraphQL.
        checkedCount.Should().BeGreaterThan(controllers - OutsideTenantValidation.Count);
        notCovered.Should().BeEmpty("tenant validation must refuse a request for no tenant before the endpoint runs");

        // And the exempt ones are exempt by design, not by accident: they exist and are anonymous.
        foreach (var template in OutsideTenantValidation.Keys)
        {
            endpoints.Should().Contain(e => e.RoutePattern.RawText!.Trim('/').Equals(template, StringComparison.OrdinalIgnoreCase), template);
        }
    }

    /// <summary>A concrete path for a route pattern: each parameter gets a value its constraints accept.</summary>
    private static string Fill(RoutePattern pattern) => string.Join('/', pattern.PathSegments.Select(segment =>
        string.Concat(segment.Parts.Select(part => part switch
        {
            RoutePatternLiteralPart literal => literal.Content,
            RoutePatternSeparatorPart separator => separator.Content,
            RoutePatternParameterPart parameter => ParameterValue(pattern, parameter),
            _ => "x",
        }))));

    private static string ParameterValue(RoutePattern pattern, RoutePatternParameterPart parameter)
    {
        var constraints = pattern.ParameterPolicies.TryGetValue(parameter.Name, out var policies)
            ? policies.Select(p => p.Content ?? string.Empty).ToList()
            : [];
        if (constraints.Any(c => c.StartsWith("int", StringComparison.Ordinal) || c.StartsWith("long", StringComparison.Ordinal)))
        {
            return "1";
        }

        if (constraints.Any(c => c.StartsWith("guid", StringComparison.Ordinal)))
        {
            return Guid.NewGuid().ToString();
        }

        return "x1";
    }

    private static string Truncate(string body) => body.Length <= 160 ? body : body[..160];

    // ---- each area's filters run on that area only ----

    /// <summary>The filters each old host added to all its controllers (design §7.4, "Exception filters").</summary>
    private static readonly Dictionary<string, Type[]> AreaFilters = new(StringComparer.OrdinalIgnoreCase)
    {
        [Areas.Os] = [typeof(SecretExceptionFilter), typeof(DataValidationExceptionFilter), typeof(OrganizationAccessDeniedExceptionFilter), typeof(ProjectPolicyFilter)],
        [Areas.Data] = [],
        [Areas.Logic] = [typeof(SecretExceptionFilter), typeof(FunctionAppExceptionFilter), typeof(DataValidationExceptionFilter)],
        [Areas.Localization] = [],
        [Areas.Monitor] = [typeof(DataValidationExceptionFilter)],
    };

    [Fact]
    public void Each_area_carries_its_own_filters_and_no_other_areas()
    {
        var areaFilterTypes = AreaFilters.Values.SelectMany(t => t).ToHashSet();
        var mvc = api.Services.GetRequiredService<IOptions<MvcOptions>>().Value;
        mvc.Filters.Select(FilterType).Where(t => t is not null && areaFilterTypes.Contains(t))
            .Should().BeEmpty("no area filter is global");

        var actions = api.Services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items
            .OfType<ControllerActionDescriptor>().ToList();
        var wrong = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var action in actions)
        {
            var area = AreaRouteConvention.AreaFromNamespace(action.ControllerTypeInfo.Namespace);
            if (area is null)
            {
                wrong.Add($"{action.DisplayName}: no area");
                continue;
            }

            seen.Add(area);
            var carried = action.FilterDescriptors.Select(d => FilterType(d.Filter)).Where(t => t is not null && areaFilterTypes.Contains(t)).ToList();
            var expected = AreaFilters[area];
            if (!carried.ToHashSet().SetEquals(expected) || carried.Count != expected.Length)
            {
                wrong.Add($"{action.DisplayName} ({area}): {string.Join(", ", carried.Select(t => t!.Name))}");
            }
        }

        seen.Should().BeEquivalentTo(Areas.All, "every area has controllers");
        wrong.Should().BeEmpty("each action carries exactly its area's filters, once");
    }

    private static Type? FilterType(Microsoft.AspNetCore.Mvc.Filters.IFilterMetadata filter) => filter switch
    {
        TypeFilterAttribute t => t.ImplementationType,
        ServiceFilterAttribute s => s.ServiceType,
        _ => filter.GetType(),
    };

    // ---- each area's middleware runs on that area only ----

    /// <summary>
    /// The response headers each area's middleware sets (design §7.4), seen on an unknown path of each area (the router
    /// answers 404, so only middleware writes headers): os overwrites with <c>Referrer-Policy: no-referrer</c> and
    /// <c>no-store</c>; data, localization and monitor set <c>strict-origin-when-cross-origin</c>, <c>X-Frame-Options</c>
    /// and their own <c>Cache-Control</c>; logic sets nosniff and HSTS only (no frame, referrer or cache header). A header
    /// of another area's policy on a path is a middleware running outside its area.
    /// </summary>
    [Theory]
    [InlineData(Areas.Os, "no-referrer", "DENY")]
    [InlineData(Areas.Data, "strict-origin-when-cross-origin", "DENY")]
    [InlineData(Areas.Localization, "strict-origin-when-cross-origin", "DENY")]
    [InlineData(Areas.Monitor, "strict-origin-when-cross-origin", "DENY")]
    [InlineData(Areas.Logic, null, null)]
    public async Task Each_area_header_middleware_runs_on_its_area_only(string area, string? referrerPolicy, string? frameOptions)
    {
        using var client = api.CreateTenantClient();
        using var response = await client.GetAsync($"/api/{area}/NoSuchController/NoSuchAction");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        Header(response, "Referrer-Policy").Should().Be(referrerPolicy);
        Header(response, "X-Frame-Options").Should().Be(frameOptions);
        Header(response, "X-Content-Type-Options").Should().Be("nosniff");
        // Cache-Control: os overwrites with no-store; data, localization and monitor set theirs only if absent; logic sets none.
        var cacheControl = Header(response, "Cache-Control");
        switch (area)
        {
            case Areas.Os:
                cacheControl.Should().Contain("no-store");
                break;
            case Areas.Logic:
                cacheControl.Should().BeNull("logic's middleware sets nosniff and HSTS only");
                break;
            default:
                cacheControl.Should().Be("no-store, no-cache, must-revalidate, max-age=0", "the set-if-absent policy of data, localization and monitor");
                break;
        }
    }

    /// <summary>
    /// data's <c>RestUnsupportedMediaTypeMiddleware</c> gives an unanswered REST gateway path a problem body on data's
    /// paths only; the same path under another area is the router's plain 404.
    /// </summary>
    [Fact]
    public async Task Data_problem_bodies_are_on_the_data_area_only()
    {
        using var client = api.CreateTenantClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ApiFactory.TestToken());

        using var data = await client.SendAsync(new HttpRequestMessage(HttpMethod.Put, "/api/data/gateway/NoSuchEntity"));
        data.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");

        foreach (var other in new[] { Areas.Os, Areas.Logic, Areas.Localization, Areas.Monitor })
        {
            using var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Put, $"/api/{other}/gateway/NoSuchEntity"));
            response.Content.Headers.ContentType?.MediaType.Should().NotBe("application/problem+json", other);
        }
    }

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.NonValidated.TryGetValues(name, out var values) ? values.ToString()
        : response.Content.Headers.NonValidated.TryGetValues(name, out var content) ? content.ToString() : null;
}
