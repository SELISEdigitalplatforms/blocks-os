using System.Text;
using Blocks.Hosting.Routing;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;
using Swashbuckle.AspNetCore.SwaggerUI;

namespace Api.Composition;

/// <summary>
/// Swagger for the five areas (design §7.1): one UI, one OpenAPI document per area at
/// <c>/swagger/&lt;area&gt;/swagger.json</c>, next to Genesis's <c>/swagger/&lt;SwaggerOptions:Version&gt;/swagger.json</c>
/// (<c>v1</c>), which keeps every area so the URL the old hosts served still answers. Genesis's <c>UseSwagger</c> serves
/// every registered document at its own route, before authentication, as it served <c>v1</c> on the old hosts.
/// <para>
/// Operations are tagged <c>&lt;area&gt; / &lt;Controller&gt;</c> (two areas have controllers of the same name) and get an
/// operation id <c>&lt;area&gt;_&lt;Controller&gt;_&lt;Action&gt;</c>, unique across the Api: an overloaded action adds its
/// HTTP method, and if that still collides, its route.
/// </para>
/// </summary>
public static class AreaSwagger
{
    /// <summary>The per-area documents, the area tags and operation ids, and the UI's document list. After Genesis's <c>ConfigureApi</c>.</summary>
    public static IServiceCollection AddAreaSwaggerDocuments(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var title = configuration["SwaggerOptions:Title"] ?? "Blocks OS Latest";
        var version = configuration["SwaggerOptions:Version"] ?? "v1";

        services.AddSingleton<AreaOperationIds>();
        services.AddSingleton<IConfigureOptions<SwaggerGenOptions>>(sp => new ConfigureOptions<SwaggerGenOptions>(options =>
        {
            foreach (var area in DocumentOrder)
            {
                // Every document has the one product title; the UI's definition list names the area.
                options.SwaggerDoc(area, new OpenApiInfo { Title = title, Version = version });
            }

            // Area documents hold their area; any other document (Genesis's v1) keeps whatever it included before.
            var previous = options.SwaggerGeneratorOptions.DocInclusionPredicate;
            options.DocInclusionPredicate((document, api) =>
                Areas.All.Contains(document) ? string.Equals(AreaOf(api), document, StringComparison.OrdinalIgnoreCase) : previous(document, api));

            options.TagActionsBy(api => [Tag(api)]);

            var ids = sp.GetRequiredService<AreaOperationIds>();
            options.CustomOperationIds(ids.For);
        }));

        // Before Genesis's own UseSwaggerUI setup (which adds its v1 entry): Swashbuckle starts from these options. Relative
        // to the UI page, as Genesis's v1 entry (SwaggerOptions:EndpointUrl "v1/swagger.json") is.
        services.Configure<SwaggerUIOptions>(ui =>
        {
            foreach (var area in DocumentOrder)
            {
                ui.SwaggerEndpoint($"{area}/swagger.json", area);
            }
        });

        return services;
    }

    /// <summary>The documents in UI order: os first (the host's own area), then the others as they folded in.</summary>
    internal static IReadOnlyList<string> DocumentOrder { get; } = [Areas.Os, Areas.Data, Areas.Localization, Areas.Monitor, Areas.Logic];

    /// <summary>The action's area (from its controller's namespace), or null for an action outside the areas.</summary>
    internal static string? AreaOf(ApiDescription api) =>
        api.ActionDescriptor is ControllerActionDescriptor action ? AreaRouteConvention.AreaFromNamespace(action.ControllerTypeInfo.Namespace) : null;

    private static string Tag(ApiDescription api)
    {
        var controller = (api.ActionDescriptor as ControllerActionDescriptor)?.ControllerName ?? api.ActionDescriptor.RouteValues["controller"] ?? "Api";
        return AreaOf(api) is { } area ? $"{area} / {controller}" : controller;
    }

    /// <summary>Unique operation ids, computed once from every action ApiExplorer describes.</summary>
    internal sealed class AreaOperationIds(IApiDescriptionGroupCollectionProvider provider)
    {
        private readonly Lazy<Dictionary<string, string>> _ids = new(() => Compute(provider.ApiDescriptionGroups.Items.SelectMany(g => g.Items)));

        public string For(ApiDescription api) => _ids.Value.TryGetValue(Key(api), out var id) ? id : Base(api) + "_" + Sanitize(Key(api));

        internal static Dictionary<string, string> Compute(IEnumerable<ApiDescription> descriptions)
        {
            var all = descriptions.GroupBy(Key, StringComparer.Ordinal).Select(g => g.First()).ToList();
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var byBase in all.GroupBy(Base, StringComparer.Ordinal))
            {
                if (byBase.Count() == 1)
                {
                    result[Key(byBase.First())] = byBase.Key;
                    continue;
                }

                foreach (var byMethod in byBase.GroupBy(a => byBase.Key + "_" + Pascal(a.HttpMethod ?? "Any"), StringComparer.Ordinal))
                {
                    foreach (var api in byMethod)
                    {
                        result[Key(api)] = byMethod.Count() == 1 ? byMethod.Key : byMethod.Key + "_" + Sanitize(api.RelativePath ?? string.Empty);
                    }
                }
            }

            return result;
        }

        private static string Key(ApiDescription api) => $"{api.HttpMethod} {api.RelativePath}";

        private static string Base(ApiDescription api)
        {
            var controller = (api.ActionDescriptor as ControllerActionDescriptor)?.ControllerName ?? "Api";
            var action = (api.ActionDescriptor as ControllerActionDescriptor)?.ActionName ?? "Action";
            return AreaOf(api) is { } area ? $"{area}_{controller}_{action}" : $"{controller}_{action}";
        }

        private static string Pascal(string method) => method.Length == 0 ? method : char.ToUpperInvariant(method[0]) + method[1..].ToLowerInvariant();

        /// <summary>A route as identifier characters: <c>api/os/Item/{id}</c> becomes <c>api_os_Item_id</c>.</summary>
        private static string Sanitize(string value)
        {
            var builder = new StringBuilder(value.Length);
            foreach (var c in value)
            {
                if (char.IsAsciiLetterOrDigit(c))
                {
                    builder.Append(c);
                }
                else if (builder.Length > 0 && builder[^1] != '_')
                {
                    builder.Append('_');
                }
            }

            return builder.ToString().TrimEnd('_');
        }
    }
}
