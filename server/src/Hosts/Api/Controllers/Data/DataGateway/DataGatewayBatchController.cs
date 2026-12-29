using System.Text.Json;
using DataGateway.Rest;
using DataGateway.Rest.Batch;
using DataGateway.Rest.Errors;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Data;

/// <summary>
/// <c>POST /api/data/gateway:batch</c> (public <c>{API base}/data/v4/gateway:batch</c>, data gateway batch spec §6.1):
/// 1 to 100 inserts, updates, upserts and deletes on the project's schemas in one request, all or nothing by default.
/// The controller only hands the body to <see cref="IGatewayBatchService"/> and writes what it answers: the batch body
/// as <c>application/json</c> (200, 207 or the batch's error status), or a problem. As the single routes, it has no
/// endpoint policy (the service decides per schema whether the caller must sign in), answers framework refusals in the
/// gateway's problem shape (<see cref="RestProblemFilterAttribute"/>) and caps the body at
/// <see cref="RestLimits.MaxRequestBodyBytes"/> (<see cref="RestRequestSizeLimitAttribute"/>).
/// </summary>
/// <remarks>
/// GraphQL answers at exactly <c>/api/data/gateway</c> and the REST routes under <c>/api/data/gateway/</c>; this
/// literal path is neither, so it reaches this controller only.
/// </remarks>
[ApiController]
[Route("gateway:batch")]
[RestRequestSizeLimit]
[RestProblemFilter]
[ProducesResponseType(typeof(GatewayBatchResponse), StatusCodes.Status400BadRequest)]
[ProducesResponseType(typeof(GatewayProblem), StatusCodes.Status401Unauthorized, RestActionResults.ProblemContentType)]
[ProducesResponseType(typeof(GatewayProblem), StatusCodes.Status405MethodNotAllowed, RestActionResults.ProblemContentType)]
[ProducesResponseType(typeof(GatewayProblem), StatusCodes.Status413PayloadTooLarge, RestActionResults.ProblemContentType)]
[ProducesResponseType(typeof(GatewayProblem), StatusCodes.Status415UnsupportedMediaType, RestActionResults.ProblemContentType)]
[ProducesResponseType(typeof(GatewayProblem), StatusCodes.Status429TooManyRequests, RestActionResults.ProblemContentType)]
public class DataGatewayBatchController(IGatewayBatchService service) : ControllerBase
{
    /// <summary>Runs the batch in the body; see <see cref="IGatewayBatchService"/>.</summary>
    [HttpPost]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(GatewayBatchResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(GatewayBatchResponse), StatusCodes.Status207MultiStatus)]
    public async Task<IActionResult> Run([FromBody] JsonElement body) =>
        RestActionResults.From(await service.RunAsync(HttpContext, body));
}
