using Blocks.Genesis;
using Functions.DomainService.TenantApp.Transfer;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    /// <summary>Export of the project's functions as a zip (<c>/api/logic/functionapp/transfer/export...</c>).</summary>
    [ApiController]
    [Route("functionapp/transfer/export")]
    public sealed class FunctionAppExportController(IFunctionExportService exports) : ControllerBase
    {
        private const string Read = "blocks-logic::function::read";

        /// <summary>File name, file count and size of <c>version</c> (<c>draft</c>, <c>live</c> or a commit id).</summary>
        [HttpGet("summary")]
        [ProtectedEndPoint(Read)]
        public Task<ExportSummary> Summary([FromQuery] string? version)
            => exports.SummaryAsync(TransferContext.TenantId(), TransferContext.UserId(), version, HttpContext.RequestAborted);

        /// <summary>The zip (code, function settings, package.json, lockfile, manifest with names only).</summary>
        [HttpGet]
        [ProtectedEndPoint(Read)]
        public async Task<IActionResult> Export([FromQuery] string? version)
        {
            var file = await exports.ExportAsync(TransferContext.TenantId(), TransferContext.UserId(), version, HttpContext.RequestAborted);
            return File(file.Content, "application/octet-stream", file.FileName);
        }
    }

    /// <summary>Import into the caller's draft: review a zip or another project, then apply (<c>/api/logic/functionapp/transfer/import...</c>).</summary>
    [ApiController]
    [Route("functionapp/transfer/import")]
    public sealed class FunctionAppImportController(IFunctionImportService imports) : ControllerBase
    {
        private const string Manage = "blocks-logic::function::manage";
        private const long MaxUpload = TransferZip.MaxZipBytes + (1024 * 1024);

        /// <summary>Checks an export zip (at most 20 MB) and answers the review.</summary>
        [HttpPost("zip")]
        [ProtectedEndPoint(Manage)]
        [RequestSizeLimit(MaxUpload)]
        [RequestFormLimits(MultipartBodyLengthLimit = MaxUpload)]
        public Task<ImportPreview> Zip(IFormFile? file)
            => imports.PreviewZipAsync(TransferContext.TenantId(), TransferContext.UserId(), file?.OpenReadStream() ?? Stream.Null, file?.Length ?? 0, file?.FileName, HttpContext.RequestAborted);

        /// <summary>Reviews the live or a saved version of another project the caller can open.</summary>
        [HttpPost("project")]
        [ProtectedEndPoint(Manage)]
        public Task<ImportPreview> Project([FromBody] ImportFromProjectRequest request)
            => imports.PreviewProjectAsync(TransferContext.TenantId(), TransferContext.UserId(), request, HttpContext.RequestAborted);
    }

    /// <summary>One review of an import: a file's two sides, and the apply (<c>/api/logic/functionapp/transfer/import/{previewId}/...</c>).</summary>
    [ApiController]
    [Route("functionapp/transfer/import")]
    public sealed class FunctionAppImportReviewController(IFunctionImportService imports, IFunctionImportApplyService applies) : ControllerBase
    {
        private const string Manage = "blocks-logic::function::manage";

        /// <summary>Both sides of one file of a review.</summary>
        [HttpGet("{previewId}/file")]
        [ProtectedEndPoint(Manage)]
        public Task<ImportFileContent> GetFile(string previewId, [FromQuery] string path)
            => imports.GetFileAsync(TransferContext.TenantId(), TransferContext.UserId(), previewId, path, HttpContext.RequestAborted);

        /// <summary>Applies the review's choices to the draft in one step; 409 when the draft changed since the review.</summary>
        [HttpPost("{previewId}/apply")]
        [ProtectedEndPoint(Manage)]
        public Task<ImportApplyResult> Apply(string previewId, [FromBody] ImportApplyRequest request)
            => applies.ApplyAsync(TransferContext.TenantId(), TransferContext.UserId(), previewId, request, HttpContext.RequestAborted);
    }

    /// <summary>The other projects the caller can import from, and their versions (<c>/api/logic/functionapp/transfer/projects...</c>).</summary>
    [ApiController]
    [Route("functionapp/transfer/projects")]
    public sealed class FunctionAppImportSourcesController(IFunctionImportService imports) : ControllerBase
    {
        private const string Manage = "blocks-logic::function::manage";

        [HttpGet]
        [ProtectedEndPoint(Manage)]
        public Task<IReadOnlyList<TransferProjectView>> Projects()
            => imports.ListProjectsAsync(TransferContext.TenantId(), TransferContext.UserId(), HttpContext.RequestAborted);

        [HttpGet("{projectId}/versions")]
        [ProtectedEndPoint(Manage)]
        public Task<TransferVersionsView> Versions(string projectId)
            => imports.ListVersionsAsync(TransferContext.TenantId(), TransferContext.UserId(), projectId, HttpContext.RequestAborted);
    }

    internal static class TransferContext
    {
        public static string TenantId() => BlocksContext.GetContext()?.TenantId ?? string.Empty;
        public static string UserId() => BlocksContext.GetContext()?.UserId ?? string.Empty;
    }
}
