using Api.Composition.Logic;
using Blocks.Genesis;
using Identifier.DomainService.Projects;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    /// <summary>
    /// Logic's project reads, routed as <c>/api/Project/{action}</c>, answered in logic's shapes by
    /// <see cref="LogicProjectReader"/> (logic's Identifier reads; os's services answer differently). <c>Get</c> answers
    /// 200 with an <c>errors</c> entry for an unknown project, as before.
    /// </summary>
    [ApiController]
    [Route("[controller]/[action]")]
    public class ProjectController : ControllerBase
    {
        private readonly LogicProjectReader _projects;

        public ProjectController(LogicProjectReader projects)
        {
            _projects = projects;
        }

        /// <summary><c>GET</c> — the projects the caller can see, grouped.</summary>
        [HttpGet]
        [ProtectedEndPoint("blocks-os::project::projects")]
        public Task<List<LogicGroupedProjects>> Gets([FromQuery] GetProjectsRequest request)
            => _projects.GetsAsync(request);

        /// <summary><c>GET</c> — the current project.</summary>
        [HttpGet]
        [ProtectedEndPoint("blocks-os::project::projects")]
        public Task<LogicProjectResponse> Get()
            => _projects.GetAsync();
    }
}
