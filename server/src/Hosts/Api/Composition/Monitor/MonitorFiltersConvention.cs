using Api.Composition.Os;
using Blocks.Hosting.Routing;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;

namespace Api.Composition.Monitor;

/// <summary>
/// monitor's one global MVC filter (old <c>Program.cs</c>: <c>options.Filters.Add&lt;DataValidationExceptionFilter&gt;()</c>),
/// on monitor's controllers only (<c>Api.Controllers.Monitor</c>). The old monitor filter was the same code as os's
/// (<see cref="DataValidationExceptionFilter"/>): a save refused by a system schema's validation rules answers 400.
/// </summary>
public sealed class MonitorFiltersConvention : IApplicationModelConvention
{
    public void Apply(ApplicationModel application)
    {
        ArgumentNullException.ThrowIfNull(application);
        foreach (var controller in application.Controllers)
        {
            if (AreaRouteConvention.AreaFromNamespace(controller.ControllerType.Namespace) == Areas.Monitor)
            {
                controller.Filters.Add(new TypeFilterAttribute(typeof(DataValidationExceptionFilter)));
            }
        }
    }
}
