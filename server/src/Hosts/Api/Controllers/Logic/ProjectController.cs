using Api.Composition.Logic;
using Blocks.Genesis;
using Identifier.DomainService.Dtos;
using Identifier.DomainService.Projects;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    /// <summary>
    /// Logic's project reads, routed as <c>/api/Project/{action}</c>, answered by os's <c>Identifier.DomainService</c>.
    /// <c>Get</c> keeps logic's shape and its 200-with-<c>errors</c> answer for an unknown project
    /// (<see cref="LogicProjectGet"/>).
    /// </summary>
    [ApiController]
    [Route("[controller]/[action]")]
    public class ProjectController : ControllerBase
    {
        private readonly IProjectManagementService _projectManagementService;
        private readonly IProjectRepository _projectRepository;

        public ProjectController(IProjectManagementService projectManagementService, IProjectRepository projectRepository)
        {
            _projectManagementService = projectManagementService;
            _projectRepository = projectRepository;
        }

        /// <summary><c>GET</c> — the projects the caller can see, grouped.</summary>
        [HttpGet]
        [ProtectedEndPoint("blocks-os::project::projects")]
        public Task<List<GroupedProjectsDto>> Gets([FromQuery] GetProjectsRequest request)
            => _projectManagementService.GetAllAsync(request);

        /// <summary><c>GET</c> — the current project, in logic's shape.</summary>
        [HttpGet]
        [ProtectedEndPoint("blocks-os::project::projects")]
        public Task<LogicProjectResponse> Get()
            => LogicProjectGet.GetAsync(_projectRepository, _projectManagementService);
    }
}
