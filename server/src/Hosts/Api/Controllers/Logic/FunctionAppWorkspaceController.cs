using Blocks.Genesis;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Workspace;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    /// <summary>The tenant workspace of the Function App (<c>/api/logic/functionapp/workspace/...</c>): working copy, files, diff, restore.</summary>
    [ApiController]
    [Route("functionapp/workspace")]
    public sealed class FunctionAppWorkspaceController(IWorkspaceService workspace) : ControllerBase
    {
        private const string Read = "blocks-logic::function::read";
        private const string Manage = "blocks-logic::function::manage";

        [HttpGet]
        [ProtectedEndPoint(Read)]
        public Task<WorkingCopyView> Get() => workspace.GetWorkingCopyAsync(TenantId(), UserId(), HttpContext.RequestAborted);

        [HttpGet("file")]
        [ProtectedEndPoint(Read)]
        public Task<WorkspaceFileContent> GetFile([FromQuery] string path, [FromQuery] string? commitId)
            => workspace.GetFileAsync(TenantId(), UserId(), path, commitId, HttpContext.RequestAborted);

        [HttpPut("file")]
        [ProtectedEndPoint(Manage)]
        [RequestSizeLimit(2 * 1024 * 1024)]
        public Task<WorkspaceSaveResult> SaveFile([FromBody] SaveWorkspaceFileRequest request)
            => workspace.SaveFileAsync(TenantId(), UserId(), request.Path, request.Content, request.ExpectedVersion, HttpContext.RequestAborted);

        [HttpDelete("file")]
        [ProtectedEndPoint(Manage)]
        public async Task<object> DeleteFile([FromQuery] string path, [FromQuery] long expectedVersion)
            => new { version = await workspace.DeleteFileAsync(TenantId(), UserId(), path, expectedVersion, HttpContext.RequestAborted) };

        [HttpPost("discard")]
        [ProtectedEndPoint(Manage)]
        public async Task<IActionResult> Discard()
        {
            await workspace.DiscardAsync(TenantId(), UserId(), HttpContext.RequestAborted);
            return NoContent();
        }

        [HttpGet("diff")]
        [ProtectedEndPoint(Read)]
        public Task<IReadOnlyList<WorkspaceDiffEntry>> Diff([FromQuery] string? from, [FromQuery] string? to)
            => workspace.DiffAsync(TenantId(), UserId(), from, to, HttpContext.RequestAborted);

        [HttpPost("restore")]
        [ProtectedEndPoint(Manage)]
        public async Task<object> Restore([FromBody] RestoreWorkspaceRequest request)
            => new { version = await workspace.RestoreAsync(TenantId(), UserId(), request.CommitId, request.Path, request.ExpectedVersion, HttpContext.RequestAborted) };

        private static string TenantId() => BlocksContext.GetContext()?.TenantId ?? string.Empty;
        private static string UserId() => BlocksContext.GetContext()?.UserId ?? string.Empty;
    }

    /// <summary>Commits and history of the workspace (same path prefix).</summary>
    [ApiController]
    [Route("functionapp/workspace")]
    public sealed class FunctionAppCommitsController(IWorkspaceCommitService commits) : ControllerBase
    {
        private const string Read = "blocks-logic::function::read";
        private const string Manage = "blocks-logic::function::manage";

        /// <summary>200 with the commit, or 409 with the conflicts the merge left in the working copy.</summary>
        [HttpPost("commit")]
        [ProtectedEndPoint(Manage)]
        public async Task<IActionResult> Commit([FromBody] CommitWorkspaceRequest request)
        {
            var result = await commits.CommitAsync(TenantId(), UserId(), BlocksContext.GetContext()?.Email, request.Message, request.ExpectedVersion, HttpContext.RequestAborted);
            return result.Committed ? Ok(result) : Conflict(result);
        }

        [HttpGet("history")]
        [ProtectedEndPoint(Read)]
        public async Task<object> History([FromQuery] int page = 0, [FromQuery] int size = 20, [FromQuery] string? path = null)
        {
            var (items, total) = await commits.GetHistoryAsync(TenantId(), page, size, path, HttpContext.RequestAborted);
            return new { items, totalCount = total };
        }

        [HttpGet("commits/{commitId}")]
        [ProtectedEndPoint(Read)]
        public Task<WorkspaceCommitView> GetCommit(string commitId) => commits.GetAsync(TenantId(), commitId, HttpContext.RequestAborted);

        private static string TenantId() => BlocksContext.GetContext()?.TenantId ?? string.Empty;
        private static string UserId() => BlocksContext.GetContext()?.UserId ?? string.Empty;
    }
}
