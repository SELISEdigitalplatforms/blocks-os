using Api.Controllers.Os;
using Blocks.Genesis;
using Configuration.DomainService.Captcha.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Api.Composition.Os;

/// <summary>
/// A captcha save or delete refused because API Verification rules need captcha (spec §6.5):
/// <c>409 { "isSuccess": false, "errors": { "code": "captcha_required_by_api_rules", "count": "3" } }</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class CaptchaRequiredByApiRulesFilterAttribute : Attribute, IExceptionFilter
{
    public const string CountKey = "count";

    public void OnException(ExceptionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Exception is not CaptchaRequiredByApiRulesException exception)
            return;

        context.Result = new ObjectResult(new BaseResponse
        {
            IsSuccess = false,
            Errors = new Dictionary<string, string>
            {
                [ServiceOutcomeResults.ErrorCodeKey] = CaptchaRequiredByApiRulesException.Code,
                [CountKey] = exception.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            },
        })
        {
            StatusCode = StatusCodes.Status409Conflict,
        };
        context.ExceptionHandled = true;
    }
}
