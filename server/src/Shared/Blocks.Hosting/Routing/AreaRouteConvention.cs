using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.Extensions.DependencyInjection;

namespace Blocks.Hosting.Routing;

/// <summary>
/// Puts every controller of an area under <c>&lt;area&gt;/</c> (design §7.1). The area is the namespace
/// segment after <c>Api.Controllers.</c> (<c>Api.Controllers.Os</c> → <c>os</c>).
/// <list type="bullet">
/// <item>A controller-level template <c>X</c> (or <c>api/X</c>) becomes <c>&lt;area&gt;/X</c>; Genesis's
/// <c>ApiRoutePrefixConvention</c>, which runs after this one, then makes it <c>api/&lt;area&gt;/X</c>.</item>
/// <item>An absolute action template <c>~/api/Y</c> becomes <c>~/api/&lt;area&gt;/Y</c>.</item>
/// <item>Any other absolute template (e.g. <c>~/logic/SesEvents/Receive</c>) is left alone.</item>
/// </list>
/// Controllers outside an <c>Api.Controllers.&lt;Area&gt;</c> namespace are not touched. Register with
/// <see cref="AreaRouteServiceCollectionExtensions.AddAreaRouteConvention"/>, which keeps it ahead of Genesis.
/// </summary>
public sealed class AreaRouteConvention : IApplicationModelConvention
{
    public void Apply(ApplicationModel application)
    {
        ArgumentNullException.ThrowIfNull(application);

        foreach (var controller in application.Controllers)
        {
            var area = AreaFromNamespace(controller.ControllerType.Namespace);
            if (area is null)
            {
                continue;
            }

            foreach (var selector in controller.Selectors)
            {
                if (selector.AttributeRouteModel is { } route && !route.IsAbsoluteTemplate)
                {
                    route.Template = ControllerTemplate(area, route.Template);
                }
            }

            foreach (var action in controller.Actions)
            {
                foreach (var selector in action.Selectors)
                {
                    if (selector.AttributeRouteModel is { } route && route.IsAbsoluteTemplate)
                    {
                        route.Template = AbsoluteActionTemplate(area, route.Template!);
                    }
                }
            }
        }
    }

    /// <summary>
    /// The area of a controller namespace: the segment after <c>Api.Controllers</c>, lower case; <c>null</c>
    /// when the namespace does not contain <c>Api.Controllers</c>. A segment that is not an area, or no segment
    /// (a controller directly in <c>...Api.Controllers</c>), fails, so a misplaced controller cannot silently end up
    /// outside <c>/api/&lt;area&gt;</c> (where the legacy os rewrite would make it unreachable).
    /// </summary>
    public static string? AreaFromNamespace(string? controllerNamespace)
    {
        if (string.IsNullOrEmpty(controllerNamespace))
        {
            return null;
        }

        var segments = controllerNamespace.Split('.');
        for (var i = 0; i + 1 < segments.Length; i++)
        {
            if (segments[i] == "Api" && segments[i + 1] == "Controllers")
            {
                if (i + 2 == segments.Length)
                {
                    throw new InvalidOperationException(
                        $"Controller namespace '{controllerNamespace}' names no area; put the controller in "
                        + $"'{controllerNamespace}.<Area>', one of: {string.Join(", ", Areas.All)}.");
                }

                var segment = segments[i + 2];
                if (!Areas.All.Contains(segment))
                {
                    throw new InvalidOperationException(
                        $"Controller namespace '{controllerNamespace}' names area '{segment}', which is not one of: {string.Join(", ", Areas.All)}.");
                }

                return segment.ToLowerInvariant();
            }
        }

        return null;
    }

    private static string ControllerTemplate(string area, string? template)
    {
        var trimmed = (template ?? string.Empty).Trim('/');
        if (trimmed.Equals("api", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = string.Empty;
        }
        else if (trimmed.StartsWith("api/", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[4..];
        }

        return trimmed.Length == 0 ? area : $"{area}/{trimmed}";
    }

    private static string AbsoluteActionTemplate(string area, string template)
    {
        foreach (var prefix in new[] { "~/api/", "/api/" })
        {
            if (template.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return $"{prefix}{area}/{template[prefix.Length..]}";
            }
        }

        return template;
    }
}

public static class AreaRouteServiceCollectionExtensions
{
    /// <summary>
    /// Adds <see cref="AreaRouteConvention"/> as the first MVC convention. It is inserted in a
    /// <c>PostConfigure</c>, after every <c>Configure&lt;MvcOptions&gt;</c> (Genesis's <c>ConfigureApi</c>
    /// inserts its <c>api/</c> prefix convention at index 0 there), so it always runs before Genesis's,
    /// whichever is called first.
    /// </summary>
    public static IServiceCollection AddAreaRouteConvention(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.PostConfigure<MvcOptions>(options =>
        {
            if (!options.Conventions.OfType<AreaRouteConvention>().Any())
            {
                options.Conventions.Insert(0, new AreaRouteConvention());
            }
        });
        return services;
    }
}
