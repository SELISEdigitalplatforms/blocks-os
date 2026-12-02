using Blocks.Genesis;
using Configuration.DomainService.DataGateway.RequestModel;
using Configuration.DomainService.DataGateway.ResponseModel;
using Configuration.DomainService.DataGateway.Services;
using DataGateway.DomainService.Gateway;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Os
{
    [ApiController]
    [Route("[controller]/[action]")]

    public class DataGatewayController : ControllerBase
    {
        private readonly IDataGatewayConfigurationService _dataGatewayConfigurationService;

        public DataGatewayController(IDataGatewayConfigurationService dataGatewayConfigurationService)
        {
            _dataGatewayConfigurationService = dataGatewayConfigurationService;
        }

        /// <summary>A refused save (invalid input, unknown ItemId) answers 400 with the errors; ItemId not found answers 404.</summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-os::datagateway::saveconfig")]
        public async Task<IActionResult> SaveConfig([FromBody] SaveDataGatewayConfigurationRequest request)
        {
            var response = await _dataGatewayConfigurationService.SaveDataGatewayConfigurationAsync(request);
            if (response.IsSuccess)
                return Ok(response);

            var notFound = response.Errors != null && response.Errors.TryGetValue("ItemId", out var itemError) && itemError == DataGatewayConfigurationService.NotFoundMessage;
            return StatusCode(notFound ? StatusCodes.Status404NotFound : StatusCodes.Status400BadRequest, response);
        }

        // One configuration per tenant (the root doc). GET creates the default one when missing and never returns
        // the connection string, only connectionType.
        [HttpGet]
        [ProtectedEndPoint("blocks-os::datagateway::getconfig")]
        public async Task<ActionResult<DataGatewayConfigurationResponse>> GetConfig()
        {
            var configuration = await _dataGatewayConfigurationService.GetDataGatewayConfigurationAsync();
            return configuration is null ? NotFound() : Ok(configuration);
        }

        /// <summary>
        /// Whether the tenant's current data source (Blocks or custom) can run all-or-nothing REST batches (data gateway
        /// batch spec §6.9): <c>available</c> (replica set or sharded), <c>not_available</c> (standalone), or
        /// <c>unknown</c> when the source cannot be reached. Read-only; the answer never carries exception or secret text.
        /// </summary>
        [HttpGet]
        [ProtectedEndPoint("blocks-os::datagateway::saveconfig")]
        public async Task<ActionResult<AtomicBatchAvailabilityResponse>> GetAtomicBatchAvailability(
            [FromServices] IGatewayTransactions transactions,
            [FromServices] ILogger<DataGatewayController> logger)
        {
            string availability;
            try
            {
                var support = await transactions.CheckAtomicSupportAsync(HttpContext?.RequestAborted ?? CancellationToken.None);
                availability = support == AtomicBatchSupport.Available
                    ? AtomicBatchAvailabilityResponse.Available
                    : AtomicBatchAvailabilityResponse.NotAvailable;
            }
            catch (Exception ex)
            {
                // Only the type: the driver's text can hold the connection string.
                logger.LogWarning("Atomic batch availability could not be checked: {ErrorType}", ex.GetType().Name);
                availability = AtomicBatchAvailabilityResponse.Unknown;
            }

            return Ok(new AtomicBatchAvailabilityResponse(availability));
        }
    }

    /// <summary>The availability call's body: <c>{ "availability": "available" | "not_available" | "unknown" }</c>.</summary>
    public sealed record AtomicBatchAvailabilityResponse(string Availability)
    {
        public const string Available = "available";
        public const string NotAvailable = "not_available";
        public const string Unknown = "unknown";
    }
}
