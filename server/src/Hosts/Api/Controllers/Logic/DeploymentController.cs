using System.Net;
using Blocks.Genesis;
using ReleaseDriver;
using Devops.DomainService.Deployment.Models.Request;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Identifier.DomainService.PlatformAdmin.Access;

namespace Api.Controllers.Logic
{
    /// <summary>
    /// Source-control integration behind the deployment feature, routed as
    /// <c>/api/Deployment/{action}</c>. Every action requires a bearer token and delegates straight to
    /// <see cref="IReleaseDriverService"/> (blocks-release's in-process driver, <c>SeliseBlocks.ReleaseDriver.OS</c> 4.0.5: the Api registers it once; the old logic host used 4.0.0's <c>IDeploymentDriverService</c>, the same members and response type), which talks to the connected provider.
    /// </summary>
    [ApiController]
    [Route("[controller]/[action]")]
    public class DeploymentController(IReleaseDriverService deploymentDriverService) : ControllerBase
    {
        /// <summary><c>GET</c> — whether this tenant has a working provider authorization.</summary>
        [HttpGet]
        [ProtectedEndPoint("blocks-release::auth::authorization-status")]
        public async Task<BaseApiResponse> IsAuthorized()
        {
            return await deploymentDriverService.IsAuthorizeAsync();
        }

        /// <summary><c>GET</c> — exchanges an OAuth callback <paramref name="code"/> for an access token and stores it.</summary>
        [HttpGet]
        [ProtectedEndPoint("blocks-release::auth::access-token")]
        public async Task<BaseApiResponse> AccessToken([FromQuery] string code)
        {
            return await deploymentDriverService.GetAccessTokenAsync(code);
        }

        /// <summary><c>POST</c> — revokes the stored authorization, leaving the connection record in place.</summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-release::auth::remove-authorization")]
        public async Task<BaseApiResponse> RemoveAuthorization()
        {
            return await deploymentDriverService.RemoveAuthorizationAsync();
        }

        /// <summary><c>DELETE</c> — removes the stored authorization outright.</summary>
        [HttpDelete]
        [ProtectedEndPoint("blocks-release::auth::delete-authorization")]
        public async Task<BaseApiResponse> DeleteAuthorization()
        {
            return await deploymentDriverService.DeleteAuthorizationAsync();
        }

        /// <summary><c>GET</c> — every repository the authorization can see.</summary>
        [RootTenantGuard]
        [HttpGet]
        [ProtectedEndPoint("blocks-release::build::repos-list")]
        public async Task<BaseApiResponse> GetReposList()
        {
            return await deploymentDriverService.GetReposListAsync();
        }

        /// <summary><c>GET</c> — the provider account the authorization belongs to.</summary>
        [HttpGet]
        [ProtectedEndPoint("blocks-release::github::user")]
        public async Task<BaseApiResponse> GetUser()
        {
            return await deploymentDriverService.GetUserAsync();
        }

        /// <summary><c>GET</c> — repository search, paged (1-based <paramref name="PageNumber"/>, default 30 per page).</summary>
        [HttpGet]
        [ProtectedEndPoint("blocks-release::github::repos")]
        public async Task<BaseApiResponse> GetRepos([FromQuery] string? Search, [FromQuery] int PageNumber = 1, [FromQuery] int PageSize = 30)
        {
            return await deploymentDriverService.SearchRepositoriesAsync(Search, PageNumber, PageSize);
        }

        /// <summary><c>GET</c> — the branches of one repository.</summary>
        [HttpGet]
        [ProtectedEndPoint("blocks-release::github::branches")]
        public async Task<BaseApiResponse> GetBranches([FromQuery] string repo)
        {
            return await deploymentDriverService.GetBranchesAsync(repo);
        }

        /// <summary><c>GET</c> — whether the expected branch exists on the given GitHub repository.</summary>
        [RootTenantGuard]
        [HttpGet]
        [ProtectedEndPoint("blocks-release::github::branch-exists")]
        public async Task<BaseApiResponse> GithubBranchExists([FromQuery] string repoId)
        {
            return await deploymentDriverService.GithubBranchExistsAsync(repoId);
        }

        /// <summary><c>POST</c> — points a repository at a different deployment domain.</summary>
        [RootTenantGuard]
        [HttpPost]
        [ProtectedEndPoint("blocks-release::build::repo-domain-update")]
        public async Task<BaseApiResponse> UpdateRepoDomain([FromBody] RepoDomainUpdateRequest request)
        {
            return await deploymentDriverService.UpdateRepoDomainAsync(request);
        }
    }
}
