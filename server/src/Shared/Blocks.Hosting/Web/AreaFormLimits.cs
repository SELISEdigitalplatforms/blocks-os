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
    /// the form; an endpoint's own <see cref="RequestFormLimitsAttribute"/> (e.g. data's 101 MB upload) is used
    /// instead of the area limits. Nothing is read here: an over-limit form fails where it failed on the old hosts
    /// (Genesis swallows its own read failure; MVC's form value provider turns it into a model error, so an
    /// <c>[ApiController]</c> action answers 400 ValidationProblemDetails before it runs).
    /// <para>
    /// <b>Where to call it (Api <c>Program.cs</c>):</b> after an explicit <c>app.UseRouting()</c> (it needs the
    /// endpoint for its metadata) and before <c>ApplicationConfigurations.ConfigureMiddleware(app)</c>:
    /// <code>
    /// app.UseRouting();
    /// app.UseAreaFormLimits(Areas.Os, 15 * 1024 * 1024, null); // ... one per area
    /// ApplicationConfigurations.ConfigureMiddleware(app);
    /// </code>
    /// Not in Genesis's <c>beforeAuthentication</c> hook: Genesis's <c>ConfigureApiBranchMiddleware</c> runs
    /// <c>TenantValidationMiddleware</c> before that hook, and it reads the form (<c>TenantContextHelper</c>) for
    /// every <c>/api</c> controller request without a tenant header or query value. Genesis's own
    /// <c>UseRouting()</c> later skips matching because the endpoint is already set. The early routing sees the path
    /// before Genesis's <c>UsePathBase</c>, so the Api must not set a Swagger <c>PathBase</c>.
    /// </para>
    /// <para>
    /// A request whose form feature already exists when this runs means it was placed after something that reads
    /// the form; it throws rather than silently applying the wrong limits.
    /// </para>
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
            branch => branch.Use(next => context =>
            {
                Apply(context, areaOptions);
                return next(context);
            }));
    }

    private static void Apply(HttpContext context, FormOptions areaOptions)
    {
        var options = context.GetEndpoint()?.Metadata.GetMetadata<RequestFormLimitsAttribute>() is { } actionLimits
            ? FromAttribute(actionLimits)
            : areaOptions;

        var features = context.Features;
        if (features.Get<IFormFeature>() is not null)
        {
            // HttpRequest creates the feature on the first form access, so something has read (or tried to
            // read) the form with other limits already; a new feature now would sit over a consumed body.
            throw new InvalidOperationException(
                "UseAreaFormLimits ran after the form was read. Call it right after app.UseRouting() and before "
                + "ApplicationConfigurations.ConfigureMiddleware(app), ahead of Genesis's TenantValidationMiddleware.");
        }

        features.Set<IFormFeature>(new AreaFormFeature(context.Request, options));
    }

    /// <summary>
    /// The area's form feature. Once a read has failed (over a limit), it keeps failing the same way and reports a form
    /// as present, so MVC's <c>RequestFormLimitsFilter</c> (which sets a fresh feature when no form has been read yet)
    /// does not put a new reader over the half-read body: the action's own limit then answers 400, as without the
    /// earlier read, instead of a file that binds as missing.
    /// </summary>
    private sealed class AreaFormFeature(HttpRequest request, FormOptions options) : IFormFeature
    {
        private readonly FormFeature _inner = new(request, options);
        private System.Runtime.ExceptionServices.ExceptionDispatchInfo? _failure;

        public bool HasFormContentType => _inner.HasFormContentType;

        public IFormCollection? Form
        {
            get => _failure is null ? _inner.Form : FormCollection.Empty;
            set => _inner.Form = value;
        }

        public IFormCollection ReadForm()
        {
            _failure?.Throw();
            try
            {
                return _inner.ReadForm();
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                _failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
                throw;
            }
        }

        public async Task<IFormCollection> ReadFormAsync(CancellationToken cancellationToken)
        {
            _failure?.Throw();
            try
            {
                return await _inner.ReadFormAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                _failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
                throw;
            }
        }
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
