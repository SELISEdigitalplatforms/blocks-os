using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace DataGateway.Rest.Batch;

/// <summary>
/// <c>POST /api/data/gateway:batch</c> below the controller (data gateway batch spec §6): checks the batch, runs its
/// operations in order, all or nothing or each on its own, and answers with a <see cref="RestResult"/>: a
/// <see cref="GatewayBatchResponse"/>, or the gateway problem for a request refused before the batch is read (no
/// <c>x-blocks-key</c>, no tenant). It does not throw for a failed request, and leaves one request-log entry.
/// </summary>
public interface IGatewayBatchService
{
    Task<RestResult> RunAsync(HttpContext http, JsonElement body);
}
