using Functions.DomainService.TenantApp.Tenants;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Proxy.DomainService.Access;

namespace Api.Composition.Logic;

/// <summary>
/// Keeps the old <c>/api/fn/*</c> route for tenants on the old runner. For a tenant on <c>pods</c> the cluster Gateway
/// serves <c>/api/fn/*</c>; a call that still reaches OS gets 404 FUNCTION_INVOKE_NOT_HERE instead of running the old copy.
/// Tenants that cannot be resolved go on to the action, which answers as before.
/// </summary>
public sealed class OldRuntimeOnlyFilter(IEndpointAccessAuthorizer access, IFunctionRuntimeModeService mode) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var tenantId = await access.ResolveTenantIdAsync(context.HttpContext.Request);
        if (!string.IsNullOrEmpty(tenantId) && await mode.IsPodsAsync(tenantId, context.HttpContext.RequestAborted))
        {
            context.Result = new ObjectResult(new
            {
                code = "FUNCTION_INVOKE_NOT_HERE",
                message = "This project's functions run on the function app; call them through the function app gateway.",
                instance = LogicPaths.ForCaller(context.HttpContext.Request.Path.Value ?? string.Empty),
            }) { StatusCode = StatusCodes.Status404NotFound };
            return;
        }
        await next();
    }
}
