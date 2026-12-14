using Blocks.DataTransfer.Internal;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Blocks.DataTransfer.Mvc;

/// <summary>The body of a request error: <c>{ "code": "&lt;CODE&gt;", "values": { … } }</c>.</summary>
public sealed class DataTransferError
{
    public string Code { get; set; } = string.Empty;

    public IReadOnlyDictionary<string, object?>? Values { get; set; }
}

/// <summary>
/// Answers a <see cref="DataTransferException"/> with its status and <see cref="DataTransferError"/> body, and Kestrel's
/// 413 (a body over the limit) as <c>413 FILE_TOO_LARGE</c>. Put it on the controllers or actions of a feature. Any
/// other exception goes to the host's normal handling. The body never holds item content, file content or a stack trace.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class DataTransferErrorFilterAttribute : Attribute, IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        switch (context.Exception)
        {
            case DataTransferException transfer:
                context.Result = Result(transfer.Status, transfer.Code, transfer.Values);
                context.ExceptionHandled = true;
                break;
            case BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge }:
                var tooLarge = Errors.FileTooLarge(DataTransferRequestSizeLimitAttribute.Limits(context.HttpContext).MaxImportFileBytes);
                context.Result = Result(tooLarge.Status, tooLarge.Code, tooLarge.Values);
                context.ExceptionHandled = true;
                break;
        }
    }

    private static JsonResult Result(int status, string code, IReadOnlyDictionary<string, object?>? values) =>
        new(new DataTransferError { Code = code, Values = values }, DataTransferJson.Options) { StatusCode = status };
}
