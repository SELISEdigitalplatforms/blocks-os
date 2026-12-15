using Blocks.Genesis;
using Functions.DomainService.TenantApp.Packages;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    /// <summary>npm search for the project-wide package list (<c>/api/logic/functionapp/packages/...</c>).</summary>
    [ApiController]
    [Route("functionapp/packages")]
    public sealed class FunctionAppPackagesController(INpmPackageService packages) : ControllerBase
    {
        private const string Read = "blocks-logic::function::read";

        [HttpGet("search")]
        [ProtectedEndPoint(Read)]
        public Task<IReadOnlyList<NpmPackageHit>> Search([FromQuery] string q, [FromQuery] int size = 20)
            => packages.SearchAsync(q, size, HttpContext.RequestAborted);

        [HttpGet("versions")]
        [ProtectedEndPoint(Read)]
        public Task<NpmPackageVersions> Versions([FromQuery] string name) => packages.GetVersionsAsync(name, HttpContext.RequestAborted);
    }
}
