using Blocks.Genesis;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Workspace;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    /// <summary>Many working-copy changes at once (<c>/api/logic/functionapp/workspace/changes</c>).</summary>
    [ApiController]
    [Route("functionapp/workspace")]
    public sealed class FunctionAppChangesController(IWorkspaceBatchService batches) : ControllerBase
    {
        /// <summary>All ops or none, one version bump: <c>{ version, findings }</c>.</summary>
        [HttpPost("changes")]
        [ProtectedEndPoint("blocks-logic::function::manage")]
        [RequestSizeLimit(4 * 1024 * 1024)]
        public Task<WorkspaceChangesResult> Changes([FromBody] ApplyWorkspaceChangesRequest request)
            => batches.ApplyAsync(BlocksContext.GetContext()?.TenantId ?? string.Empty, BlocksContext.GetContext()?.UserId ?? string.Empty,
                request.ExpectedVersion, request.Ops, HttpContext.RequestAborted);
    }

    /// <summary>Bringing the head into the working copy and the conflict sides (<c>/api/logic/functionapp/workspace/...</c>).</summary>
    [ApiController]
    [Route("functionapp/workspace")]
    public sealed class FunctionAppDraftController(IWorkspaceSyncService sync) : ControllerBase
    {
        private const string Read = "blocks-logic::function::read";
        private const string Manage = "blocks-logic::function::manage";

        /// <summary>Merges the head into the working copy without committing: <c>{ version, conflicts }</c>.</summary>
        [HttpPost("update")]
        [ProtectedEndPoint(Manage)]
        public Task<WorkspaceUpdateResult> Update([FromBody] UpdateWorkspaceRequest request)
            => sync.UpdateAsync(TenantId(), UserId(), request.ExpectedVersion, HttpContext.RequestAborted);

        [HttpGet("conflicts")]
        [ProtectedEndPoint(Read)]
        public Task<WorkspaceConflictView> Conflict([FromQuery] string path)
            => sync.GetConflictAsync(TenantId(), UserId(), path, HttpContext.RequestAborted);

        private static string TenantId() => BlocksContext.GetContext()?.TenantId ?? string.Empty;
        private static string UserId() => BlocksContext.GetContext()?.UserId ?? string.Empty;
    }
}
