using Blocks.Genesis;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Service;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    /// <summary>The package lockfile the next build installs from (<c>/api/logic/functionapp/settings/lockfile</c>). Never returns its content.</summary>
    [ApiController]
    [Route("functionapp/settings/lockfile")]
    public sealed class FunctionAppLockfileController(IFunctionAppLockfileService lockfiles) : ControllerBase
    {
        /// <summary>Whether a lockfile is stored for the next build, and its SHA-256.</summary>
        [HttpGet]
        [ProtectedEndPoint("blocks-logic::function::read")]
        public Task<FunctionAppLockfileView> Get()
            => lockfiles.GetAsync(TenantId(), HttpContext.RequestAborted);

        /// <summary>Sets the lockfile the next build installs from (compare-and-swap on the stored one's SHA-256).</summary>
        [HttpPut]
        [ProtectedEndPoint("blocks-logic::function::manage")]
        public Task<FunctionAppLockfileView> Set([FromBody] SetLockfileRequest request)
            => lockfiles.SetAsync(TenantId(), request.Lockfile, request.ExpectedSha256, BlocksContext.GetContext()?.UserId, HttpContext.RequestAborted);

        private static string TenantId() => BlocksContext.GetContext()?.TenantId ?? string.Empty;
    }
}
