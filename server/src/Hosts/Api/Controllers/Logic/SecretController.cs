using Blocks.Genesis;
using Api.Composition.Logic;
using Identifier.DomainService.PlatformAdmin.Access;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    /// <summary>
    /// Cross-module read-only API over the caller-tenant's <b>platform</b> secrets, routed as
    /// <c>/api/Secret/{action}</c>. It is deliberately module-agnostic: Proxy's <c>{{$VAR.name}}</c> picker,
    /// Workflow, and any later module share this one endpoint instead of each shipping its own wrapper.
    /// </summary>
    /// <remarks>
    /// <c>SeliseBlocks.Secrets.OS</c> is an in-process library with no HTTP surface of its own, so this is the
    /// only route the console has onto <c>ISecretService</c>. A secret VALUE is never returned here &mdash; it
    /// is resolved server-side at execution time by the owning module and never reaches a client.
    /// <para>
    /// Names and ids only, but of the root tenant's own secrets too: so the same root tenant guard as os Secrets
    /// (<see cref="RootTenantGuardAttribute"/>) applies.
    /// </para>
    /// </remarks>
    [ApiController]
    [Route("[controller]/[action]")]
    [RootTenantGuard]
    public sealed class SecretController : ControllerBase
    {
        private readonly ILogicSecretCatalog _secretCatalog;

        /// <summary>Takes the secret catalog (internal to <c>Blocks.Secrets</c> since Task 18, reached through <see cref="ILogicSecretCatalog"/>).</summary>
        public SecretController(ILogicSecretCatalog secretCatalog)
        {
            _secretCatalog = secretCatalog;
        }

        /// <summary>
        /// The tenant's platform secrets: <c>id</c> / <c>name</c> / <c>tags</c> only, never a value and never
        /// the Blocks Secrets type. Optionally narrowed by <c>name</c>, <c>tag</c> and <c>search</c>. The
        /// tenant and caller identity come from the ambient <c>BlocksContext</c> (this is an
        /// <c>[Authorize]</c> route).
        /// </summary>
        [HttpGet]
        [ProtectedEndPoint("blocks-os::secret::gets")]
        public async Task<IActionResult> GetAll([FromQuery] LogicGetSecretsRequest request)
        {
            var result = await _secretCatalog.GetAllAsync(request, HttpContext.RequestAborted);
            return Ok(result);
        }
    }
}
