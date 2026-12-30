using Blocks.Genesis;
using Functions.DomainService.TenantApp.Playground;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    /// <summary>
    /// Functions Playground (<c>/api/logic/functionapp/playground/...</c>): requests saved and shared by the team of the
    /// project. Runs of one function (send an Action to it, run a schedule now) are blocks-functions routes
    /// (<c>/api/fn/manage/playground/*</c>), which the console calls itself.
    /// </summary>
    [ApiController]
    [Route("functionapp/playground")]
    public sealed class FunctionAppPlaygroundController(ISavedRequestService saved) : ControllerBase
    {
        private const string Read = "blocks-logic::function::read";
        private const string Manage = "blocks-logic::function::manage";
        private const int MaxBodyBytes = 512 * 1024;

        /// <summary><c>{ folders, requests }</c>.</summary>
        [HttpGet("saved")]
        [ProtectedEndPoint(Read)]
        public Task<SavedItems> List() => saved.ListAsync(TenantId(), HttpContext.RequestAborted);

        [HttpPost("saved/folders")]
        [ProtectedEndPoint(Manage)]
        public Task<Folder> CreateFolder([FromBody] FolderBody body) => saved.CreateFolderAsync(TenantId(), UserId(), body.Name, HttpContext.RequestAborted);

        [HttpPut("saved/folders/{folderId}")]
        [ProtectedEndPoint(Manage)]
        public Task<Folder> RenameFolder(string folderId, [FromBody] FolderBody body)
            => saved.RenameFolderAsync(TenantId(), UserId(), folderId, body.Name, body.ExpectedVersion, HttpContext.RequestAborted);

        /// <summary>Deletes the folder and its requests.</summary>
        [HttpDelete("saved/folders/{folderId}")]
        [ProtectedEndPoint(Manage)]
        public async Task<IActionResult> DeleteFolder(string folderId, [FromQuery] int expectedVersion)
        {
            await saved.DeleteFolderAsync(TenantId(), folderId, expectedVersion, HttpContext.RequestAborted);
            return NoContent();
        }

        [HttpPost("saved/requests")]
        [ProtectedEndPoint(Manage)]
        [RequestSizeLimit(MaxBodyBytes)]
        public Task<SavedRequest> CreateRequest([FromBody] SavedRequestInput body) => saved.CreateRequestAsync(TenantId(), UserId(), body, HttpContext.RequestAborted);

        [HttpPut("saved/requests/{requestId}")]
        [ProtectedEndPoint(Manage)]
        [RequestSizeLimit(MaxBodyBytes)]
        public Task<SavedRequest> UpdateRequest(string requestId, [FromBody] SavedRequestUpdate body)
            => saved.UpdateRequestAsync(TenantId(), UserId(), requestId, body, HttpContext.RequestAborted);

        [HttpDelete("saved/requests/{requestId}")]
        [ProtectedEndPoint(Manage)]
        public async Task<IActionResult> DeleteRequest(string requestId, [FromQuery] int expectedVersion)
        {
            await saved.DeleteRequestAsync(TenantId(), requestId, expectedVersion, HttpContext.RequestAborted);
            return NoContent();
        }

        private static string TenantId() => BlocksContext.GetContext()?.TenantId ?? string.Empty;

        private static string UserId() => BlocksContext.GetContext()?.UserId ?? string.Empty;
    }
}
