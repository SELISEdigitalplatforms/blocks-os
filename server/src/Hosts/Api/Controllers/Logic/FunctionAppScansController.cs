using Blocks.Genesis;
using Functions.DomainService.TenantApp.Scans;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    /// <summary>
    /// Early security checks of the editor (<c>/api/logic/functionapp/scans/...</c>), warn only: packages before they are
    /// added, and the code check of a saved version. The deploy scan stays the gate.
    /// </summary>
    [ApiController]
    [Route("functionapp/scans")]
    public sealed class FunctionAppScansController(IFunctionAppPackageScanService packages, IFunctionAppCodeScanService code) : ControllerBase
    {
        private const string Read = "blocks-logic::function::read";

        /// <summary><c>{ packages: [{ name, version }] }</c> (1 to 50) → <c>{ status, results }</c>.</summary>
        [HttpPost("packages")]
        [ProtectedEndPoint(Read)]
        public Task<PackageScanAnswer> Packages([FromBody] PackageScanRequest request)
            => packages.ScanAsync(TenantId(), BlocksContext.GetContext()?.UserId, request.Packages, HttpContext.RequestAborted);

        [HttpGet("commits/{commitId}")]
        [ProtectedEndPoint(Read)]
        public Task<CodeScanView> Commit(string commitId) => code.GetAsync(TenantId(), commitId, HttpContext.RequestAborted);

        private static string TenantId() => BlocksContext.GetContext()?.TenantId ?? string.Empty;
    }
}
