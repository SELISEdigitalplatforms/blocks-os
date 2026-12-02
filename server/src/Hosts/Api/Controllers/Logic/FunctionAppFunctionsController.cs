using Blocks.Genesis;
using Functions.DomainService.TenantApp.Catalog;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    /// <summary>
    /// The deployed functions (<c>/api/logic/functionapp/functions</c>) with visibility, access rules and routes, for the
    /// workflow "function" step's picker and warnings. Read from the live commit's settings.
    /// </summary>
    [ApiController]
    [Route("functionapp/functions")]
    public sealed class FunctionAppFunctionsController(IDeployedFunctionCatalog catalog) : ControllerBase
    {
        [HttpGet]
        [ProtectedEndPoint("blocks-logic::function::read")]
        public Task<DeployedFunctionsView> List()
            => catalog.ListAsync(BlocksContext.GetContext()?.TenantId ?? string.Empty, HttpContext.RequestAborted);
    }
}
