using Api.Composition.Logic;
using Blocks.Genesis;
using Identifier.DomainService.ManagedService;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    /// <summary>Logic's managed-service list, routed as <c>/api/Service/{action}</c>, answered in logic's shape by <see cref="LogicServiceReader"/>.</summary>
    [ApiController]
    [Route("[controller]/[action]")]
    public class ServiceController : ControllerBase
    {
        private readonly LogicServiceReader _services;

        public ServiceController(LogicServiceReader services)
        {
            _services = services;
        }

        /// <summary><c>POST</c> — the tenant's services, as logic answered them.</summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-os::service::gets")]
        public Task<GetAllServiceResponse> GetAll([FromBody] GetAllServiceRequest request)
            => _services.GetAllAsync(request);
    }
}
