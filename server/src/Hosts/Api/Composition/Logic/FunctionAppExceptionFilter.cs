using System.Globalization;
using Functions.DomainService.TenantApp;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Api.Composition.Logic;

/// <summary>
/// Maps <see cref="FunctionAppException"/> to its status with the body <c>{ code, message }</c> (the runtime contract's
/// error shape, used by every Function App endpoint). 429 and 503 carry <c>Retry-After</c>.
/// </summary>
public sealed class FunctionAppExceptionFilter : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Exception is not FunctionAppException refusal) return;

        if (refusal.StatusCode is StatusCodes.Status429TooManyRequests or StatusCodes.Status503ServiceUnavailable)
        {
            context.HttpContext.Response.Headers.RetryAfter = 5.ToString(CultureInfo.InvariantCulture);
        }
        context.Result = new ObjectResult(new { code = refusal.Code, message = refusal.Message }) { StatusCode = refusal.StatusCode };
        context.ExceptionHandled = true;
    }
}
