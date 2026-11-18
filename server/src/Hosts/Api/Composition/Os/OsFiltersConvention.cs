using Blocks.Hosting.Routing;
using Blocks.Secrets;
using Identifier.DomainService.Access;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;

namespace Api.Composition.Os;

/// <summary>
/// os's MVC filters (design §7.4: Secret, DataValidation, OrganizationAccessDenied, ProjectPolicy), which the old os
/// host added globally, on os's controllers only (<c>Api.Controllers.Os</c>), in the old order. Added as
/// <see cref="TypeFilterAttribute"/>s, as <c>MvcOptions.Filters.Add&lt;T&gt;()</c> did.
/// </summary>
public sealed class OsFiltersConvention : IApplicationModelConvention
{
    /// <summary>The filters, in the order the old os host registered them.</summary>
    public static IReadOnlyList<Type> FilterTypes { get; } =
    [
        // Secret-domain exceptions to status codes.
        typeof(SecretExceptionFilter),
        // A system schema's validation rules refusing a save: 400 with the failed properties.
        typeof(DataValidationExceptionFilter),
        // A token confined to its own organization reaching for another organization's records: 403.
        typeof(OrganizationAccessDeniedExceptionFilter),
        // Project access grants; an action filter, so it runs after [Authorize]/[ProtectedEndPoint].
        typeof(ProjectPolicyFilter),
    ];

    public void Apply(ApplicationModel application)
    {
        ArgumentNullException.ThrowIfNull(application);
        foreach (var controller in application.Controllers)
        {
            if (AreaRouteConvention.AreaFromNamespace(controller.ControllerType.Namespace) != Areas.Os)
            {
                continue;
            }

            foreach (var type in FilterTypes)
            {
                controller.Filters.Add(new TypeFilterAttribute(type));
            }
        }
    }
}
