using Api.Composition.Logic;
using Blocks.Genesis;
using Identifier.DomainService.People;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    /// <summary>Logic's people search, routed as <c>/api/People/{action}</c>, answered in logic's shape by <see cref="LogicPeopleReader"/>.</summary>
    [ApiController]
    [Route("[controller]/[action]")]
    public class PeopleController : ControllerBase
    {
        private readonly LogicPeopleReader _people;

        public PeopleController(LogicPeopleReader people)
        {
            _people = people;
        }

        /// <summary><c>POST</c> — the tenant's people matching the request, paged.</summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-os::people::gets")]
        public Task<GetPeoplesResponse> Gets([FromBody] GetPeoplesRequest command)
            => _people.GetsAsync(command);
    }
}
