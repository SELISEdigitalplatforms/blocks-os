using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Blocks.DataTransfer.Mvc;

/// <summary>
/// Caps the request body at <c>DataTransfer:MaxImportFileBytes</c> (a resource filter, because the limit comes from
/// configuration). <see cref="Multipart"/> adds 64 KiB for multipart framing on a file read endpoint, so a file exactly
/// at the limit is accepted; <see cref="IDataTransferHelper.ReadUploadAsync"/> then checks the file exactly. A body
/// over the limit fails the read with Kestrel's 413, which <see cref="DataTransferErrorFilterAttribute"/> answers.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class DataTransferRequestSizeLimitAttribute : Attribute, IResourceFilter
{
    public const long MultipartAllowanceBytes = 64 * 1024;

    public bool Multipart { get; set; }

    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        // Kestrel makes the limit read-only once the body has started to be read; there is nothing to set then.
        var feature = context.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature is { IsReadOnly: false })
        {
            feature.MaxRequestBodySize = Limits(context.HttpContext).MaxImportFileBytes + (Multipart ? MultipartAllowanceBytes : 0);
        }
    }

    public void OnResourceExecuted(ResourceExecutedContext context)
    {
    }

    internal static DataTransferOptions Limits(HttpContext http) =>
        http.RequestServices?.GetService<IOptions<DataTransferOptions>>()?.Value ?? new DataTransferOptions();
}
