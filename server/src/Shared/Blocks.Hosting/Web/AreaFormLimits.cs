using Blocks.Hosting.Routing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Blocks.Hosting.Web;

/// <summary>
/// Per-area form limits (design §7.4). Each old host set them globally with <c>Configure&lt;FormOptions&gt;</c>
/// (os, data, localization, monitor 15 MB; logic 50 MiB, value 5 MiB); one host needs them per area.
/// </summary>
public static class AreaFormLimits
{
    /// <summary>
    /// On <c>/api/&lt;area&gt;/**</c>, gives the request a form feature with the area's limits before anything reads
    /// the form, so Genesis's early read (tenant resolution, before authentication) obeys them. Call it after
    /// <c>UseRouting</c> and before authentication (Genesis's <c>beforeAuthentication</c> hook): an endpoint's own
    /// <see cref="RequestFormLimitsAttribute"/> (e.g. data's 101 MB upload) is used instead of the area limits.
    /// A multipart body whose declared length is over the multipart limit is read here; if a part is over the
    /// limit the answer is 413 and the action never runs.
    /// </summary>
    public static IApplicationBuilder UseAreaFormLimits(this IApplicationBuilder app, string area, long multipartBytes, int? valueBytes)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(multipartBytes);
        if (valueBytes is not null) ArgumentOutOfRangeException.ThrowIfNegativeOrZero(valueBytes.Value);

        var areaPath = new PathString("/api/" + Areas.Normalize(area));
        var global = app.ApplicationServices.GetService<IOptions<FormOptions>>()?.Value ?? new FormOptions();
        var areaOptions = Copy(global);
        areaOptions.MultipartBodyLengthLimit = multipartBytes;
        if (valueBytes is not null) areaOptions.ValueLengthLimit = valueBytes.Value;

        return app.UseWhen(
            context => context.Request.Path.StartsWithSegments(areaPath, StringComparison.OrdinalIgnoreCase),
            branch => branch.Use(next => context => ApplyAsync(context, next, areaOptions)));
    }

    private static async Task ApplyAsync(HttpContext context, RequestDelegate next, FormOptions areaOptions)
    {
        var options = context.GetEndpoint()?.Metadata.GetMetadata<RequestFormLimitsAttribute>() is { } actionLimits
            ? FromAttribute(actionLimits)
            : areaOptions;

        var features = context.Features;
        if (features.Get<IFormFeature>()?.Form is null)
        {
            // The form has not been read yet, so the limits can still be set (as RequestFormLimitsFilter does).
            features.Set<IFormFeature>(new FormFeature(context.Request, options));
        }

        if (context.Request.HasFormContentType
            && context.Request.ContentLength is { } declared
            && declared > options.MultipartBodyLengthLimit)
        {
            try
            {
                await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false);
            }
            catch (InvalidDataException)
            {
                // A part is over the limit (or the oversized body is malformed): refuse before the action.
                context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                return;
            }
            catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                return;
            }
            catch (IOException)
            {
                // Not a size failure (aborted or truncated body): left to the later readers, as before.
            }
        }

        await next(context).ConfigureAwait(false);
    }

    private static FormOptions FromAttribute(RequestFormLimitsAttribute a) => new()
    {
        BufferBody = a.BufferBody,
        MemoryBufferThreshold = a.MemoryBufferThreshold,
        BufferBodyLengthLimit = a.BufferBodyLengthLimit,
        ValueCountLimit = a.ValueCountLimit,
        KeyLengthLimit = a.KeyLengthLimit,
        ValueLengthLimit = a.ValueLengthLimit,
        MultipartBoundaryLengthLimit = a.MultipartBoundaryLengthLimit,
        MultipartHeadersCountLimit = a.MultipartHeadersCountLimit,
        MultipartHeadersLengthLimit = a.MultipartHeadersLengthLimit,
        MultipartBodyLengthLimit = a.MultipartBodyLengthLimit,
    };

    private static FormOptions Copy(FormOptions o) => new()
    {
        BufferBody = o.BufferBody,
        MemoryBufferThreshold = o.MemoryBufferThreshold,
        BufferBodyLengthLimit = o.BufferBodyLengthLimit,
        ValueCountLimit = o.ValueCountLimit,
        KeyLengthLimit = o.KeyLengthLimit,
        ValueLengthLimit = o.ValueLengthLimit,
        MultipartBoundaryLengthLimit = o.MultipartBoundaryLengthLimit,
        MultipartHeadersCountLimit = o.MultipartHeadersCountLimit,
        MultipartHeadersLengthLimit = o.MultipartHeadersLengthLimit,
        MultipartBodyLengthLimit = o.MultipartBodyLengthLimit,
    };
}
