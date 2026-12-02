using Api.Composition.Os;
using Blocks.Hosting.Routing;
using Blocks.Secrets;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;

namespace Api.Composition.Logic;

/// <summary>
/// logic's MVC filters (design §7.4: Secret, Function, DataValidation), which the old logic host added globally, on
/// logic's controllers only (<c>Api.Controllers.Logic</c>), in the old order. The old logic
/// <c>DataValidationExceptionFilter</c> was the same code as os's (<see cref="DataValidationExceptionFilter"/>).
/// </summary>
public sealed class LogicFiltersConvention : IApplicationModelConvention
{
    /// <summary>The filters, in the order the old logic host registered them.</summary>
    public static IReadOnlyList<Type> FilterTypes { get; } =
    [
        // The Secrets SDK's exceptions to the status codes its README documents (functions and proxies touch secrets).
        typeof(SecretExceptionFilter),
        // The function domain's exceptions on the management surface (the public /api/fn route maps its own).
        typeof(FunctionExceptionFilter),
        // The Tenant Function App's refusals: their status with { code, message }.
        typeof(FunctionAppExceptionFilter),
        // A system schema's validation rules refusing a save (workflows, functions, proxies, schedules): 400.
        typeof(DataValidationExceptionFilter),
    ];

    public void Apply(ApplicationModel application)
    {
        ArgumentNullException.ThrowIfNull(application);
        foreach (var controller in application.Controllers)
        {
            if (AreaRouteConvention.AreaFromNamespace(controller.ControllerType.Namespace) != Areas.Logic)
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
