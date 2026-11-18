using Api.Composition.Data;
using Blocks.Genesis;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Responses;
using DataGateway.DomainService.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Data
{
    /// <summary>
    /// Exposes GraphQL request history (query/mutation traces) for the current tenant, read from
    /// the trace store that <c>Blocks.Genesis.MongoDBTraceExporter</c> writes to.
    /// </summary>
    [Route("graph-log")]
    [ApiController]
    public class GraphLogController : ControllerBase
    {
        private readonly IGraphLogHistoryService _graphLogHistoryService;
        private readonly IDataGatewayConfigurationService _configurationService;

        public GraphLogController(
            IGraphLogHistoryService graphLogHistoryService,
            IDataGatewayConfigurationService configurationService)
        {
            _graphLogHistoryService = graphLogHistoryService;
            _configurationService = configurationService;
        }

        /// <summary>
        /// Retrieves a paginated, most-recent-first list of GraphQL request history for the
        /// current tenant. Supports filtering by SchemaName (GraphQL field name), EntityName,
        /// OperationType ("query"/"mutation"), Outcome ("allowed"/"denied"/"error"), exact
        /// HTTP StatusCode, failure reason, Transport ("rest"/"graphql"; 400 for any other value),
        /// sorting, and a From/To timestamp range.
        /// </summary>
        [HttpGet("history")]
        [ProtectedEndPoint("blocks-data::graph-log::history")]
        [ValidateRequest]
        [ProducesResponseType(typeof(ServiceResponse<PaginationResponse<GraphLogHistoryItemResponse>>), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        public async Task<IActionResult> GetHistory([FromQuery] GetGraphLogHistoryRequest request)
        {
            var history = await _graphLogHistoryService.GetHistoryAsync(request);

            return Ok(new ServiceResponse<PaginationResponse<GraphLogHistoryItemResponse>>().SetSuccess(history));
        }

        /// <summary>
        /// Retrieves aggregated GraphQL request analytics for the current tenant: a requests-over-time
        /// series (success vs. failed, bucketed daily or weekly) and per-field call/error stats.
        /// </summary>
        [HttpGet("analytics")]
        [ProtectedEndPoint("blocks-data::graph-log::analytics")]
        [ValidateRequest]
        [ProducesResponseType(typeof(ServiceResponse<GraphLogAnalyticsResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ServiceResponse<GraphLogAnalyticsResponse>), StatusCodes.Status403Forbidden)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        public async Task<IActionResult> GetAnalytics([FromQuery] GetGraphLogAnalyticsRequest request)
        {
            if (!await _configurationService.CanAccessAnalyticsAsync())
            {
                var response = new ServiceResponse<GraphLogAnalyticsResponse>()
                    .SetErrorMessage("Analytics is not available for this project. Access is disabled, expired, or does not have a valid access period.")
                    .SetHttpStatusCode(StatusCodes.Status403Forbidden);
                return StatusCode(response.HttpStatusCode, response);
            }

            var analytics = await _graphLogHistoryService.GetAnalyticsAsync(request);

            return Ok(new ServiceResponse<GraphLogAnalyticsResponse>().SetSuccess(analytics));
        }
    }
}
