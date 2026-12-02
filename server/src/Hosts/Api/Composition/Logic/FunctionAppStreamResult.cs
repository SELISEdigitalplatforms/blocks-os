using Functions.DomainService.TenantApp.Service;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Api.Composition.Logic;

/// <summary>
/// Relays an SSE stream of the blocks-functions service to the caller as it comes (deploy events, live view). Ends
/// when the service ends the stream or the caller goes away; the service connection is closed either way.
/// </summary>
public sealed class FunctionAppStreamResult(FunctionsServiceStream stream) : IActionResult
{
    public async Task ExecuteResultAsync(ActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        await using (stream)
        {
            var response = context.HttpContext.Response;
            response.StatusCode = StatusCodes.Status200OK;
            response.ContentType = "text/event-stream";
            response.Headers.CacheControl = "no-cache";
            response.Headers["X-Accel-Buffering"] = "no";
            var aborted = context.HttpContext.RequestAborted;
            var buffer = new byte[8192];
            try
            {
                var read = await stream.Body.ReadAsync(buffer, aborted);
                while (read > 0)
                {
                    await response.Body.WriteAsync(buffer.AsMemory(0, read), aborted);
                    await response.Body.FlushAsync(aborted);
                    read = await stream.Body.ReadAsync(buffer, aborted);
                }
            }
            catch (OperationCanceledException) when (aborted.IsCancellationRequested)
            {
                // The caller left; nothing to answer.
            }
        }
    }
}
