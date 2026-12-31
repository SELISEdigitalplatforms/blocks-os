using Api.Composition.Data;
using Blocks.Genesis;
using DomainService.Storage;
using DomainService.Storage.Dms;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Driver;
using Storage.DomainService.Services;
using Storage.DomainService.Storage;
using Storage.DomainService.Utilities;

namespace Api.Controllers.Data
{
    /// <summary>
    /// Controller for managing file-related operations such as downloading, uploading, and deleting files.
    /// </summary>
    [ApiController]
    [Route("files")]
    public class FileController : ControllerBase
    {
        /// <summary>The images <see cref="PublicFile"/> shows; any other file is a download.</summary>
        private static readonly Dictionary<string, string> _shownImageTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".gif"] = "image/gif",
            [".webp"] = "image/webp", [".svg"] = "image/svg+xml",
        };

        private readonly IFileManagementService _fileManagementService;
        private readonly IFileService _fileService;

        /// <summary>
        /// Initializes a new instance of the <see cref="FileController"/> class.
        /// </summary>
        /// <param name="fileManagementService">Service for managing file operations.</param>
        /// <param name="fileService">Service for file version, move and copy operations.</param>
        public FileController(IFileManagementService fileManagementService, IFileService fileService)
        {
            _fileManagementService = fileManagementService;
            _fileService = fileService;
        }

        /// <summary>
        /// Retrieves a file for download based on the provided request.
        /// </summary>
        /// <param name="request">The request containing file details.</param>
        /// <returns>A response containing the file details or null if not found.</returns>
        [HttpGet("GetFile")]
        [HttpGet("get-file")]
        [ProtectedEndPoint("blocks-data::file::get-file")]
        public async Task<FileResponse?> GetFile([FromQuery] GetFileRequest request)
        {
            return await _fileManagementService.GetUrlForDownloadFileAsync(request);
        }

        /// <summary>
        /// Retrieves multiple files for download based on the provided request.
        /// </summary>
        /// <param name="request">The request containing file details.</param>
        /// <returns>A response containing the file details or null if not found.</returns>
        [HttpPost("GetFiles")]
        [HttpPost("get-files")]
        [ProtectedEndPoint("blocks-data::file::get-files")]
        public async Task<List<FileResponse>?> GetFiles([FromBody] GetFilesRequest request)
        {
            return await _fileManagementService.GetMultipleUrlsForDownloadFilesAsync(request);
        }

        /// <summary>
        /// Lists information about the files the caller may view. <c>url</c> is always empty; use get-file for a download link.
        /// </summary>
        /// <param name="request">The request containing file details.</param>
        /// <returns>A response containing the file details or null if not found.</returns>
        [HttpPost("GetFilesInfo")]
        [HttpPost("get-files-info")]
        [ProtectedEndPoint("blocks-data::file::get-files-info")]
        public async Task<GetFilesInfoResponse> GetFilesInfo([FromBody] GetFilesInfoRequest request)
        {
            return await _fileManagementService.GetFilesInfoAsync(request);
        }

        /// <summary>
        /// Generates a pre-signed URL for uploading a file.
        /// </summary>
        /// <param name="request">The request containing upload details.</param>
        /// <returns>A response containing the pre-signed URL for upload.</returns>
        [HttpPost("GetPreSignedUrlForUpload")]
        [HttpPost("get-pre-signed-url-for-upload")]
        [ProtectedEndPoint("blocks-data::file::get-pre-signed-url-for-upload")]
        public async Task<GetPreSignedUrlForUploadResponse> GetPreSignedUrlForUpload([FromBody] GetPreSignedUrlForUploadRequest request)
        {
            return await _fileManagementService.GetPerSignedUrlForUploadAsync(request);
        }

        /// <summary>
        /// Verifies a quarantined upload and promotes it to its final key, or rejects it. Idempotent:
        /// calling this again for an already-Verified or already-Rejected version returns that same outcome.
        /// </summary>
        /// <param name="request">The file and version to complete.</param>
        /// <returns>The resulting verification status.</returns>
        [HttpPost("complete-upload")]
        [ProtectedEndPoint("blocks-data::file::complete-upload")]
        public async Task<CompleteUploadResponse> CompleteUpload([FromBody] CompleteUploadRequest request)
        {
            return await _fileManagementService.CompleteUploadAsync(request);
        }

        /// <summary>
        /// Moves a file to trash, or permanently removes it when <c>Permanent</c> is true.
        /// </summary>
        /// <param name="request">The request containing file deletion details.</param>
        /// <returns>A response indicating the result of the delete operation.</returns>
        [HttpPost("DeleteFile")]
        [HttpPost("delete-file")]
        [ProtectedEndPoint("blocks-data::file::delete-file")]
        public async Task<BaseResponse> DeleteFile([FromBody] DeleteFileRequest request)
        {
            return await _fileManagementService.DeleteFileAsync(request);
        }

        /// <summary>
        /// Uploads a file to local storage.
        /// </summary>
        /// <remarks>
        /// The request body may be up to 101 MiB, for files up to the configuration's limit (at most 100 MiB). A larger body
        /// is answered 413 with <c>errors.File = request_body_exceeds_maximum_allowed</c> before the file is processed.
        /// </remarks>
        /// <param name="request">The request containing the file stream and metadata for the upload.</param>
        /// <returns>A response containing the details of the uploaded file.</returns>
        [HttpPost("UploadFileToLocalStorage")]
        [HttpPost("upload-file-to-local-storage")]
        [ProtectedEndPoint("blocks-data::file::upload-file-to-local-storage")]
        [RequestSizeLimit(Constants.LocalUploadMaxRequestBodyInBytes)]
        [RequestFormLimits(MultipartBodyLengthLimit = Constants.LocalUploadMaxRequestBodyInBytes)]
        [RequestBodyTooLargeFilter]
        public async Task<LocalStorageUploadResponse> UploadFileToLocalStorage([FromForm] LocalStorageUploadRequest request)
        {
            return await _fileManagementService.UploadFileToLocalStorageAsync(request);
        }

        /// <summary>
        /// Downloads a file from local storage based on the provided request. (This endpoint is for internal use only!)
        /// </summary>
        /// <param name="request">The request containing file download details.</param>
        /// <returns>A response containing the file stream and metadata of the downloaded file.</returns>
        [ApiExplorerSettings(IgnoreApi = true)]
        [HttpGet("DownloadFile")]
        [HttpGet("download-file")]
        [ProtectedEndPoint("blocks-data::file::download-file")]
        public async Task<IActionResult> DownloadFile([FromQuery] DownloadFileRequest request)
        {
            var fileResponse = await _fileManagementService.DownloadFileFromLocalStorageAsync(request);

            if (fileResponse.FileStream == null)
            {
                return NotFound(fileResponse.Errors);
            }

            return File(fileResponse.FileStream, "application/octet-stream", fileResponse.FileName);
        }

        /// <summary>
        /// Serves a public SFTP file to anyone with its signed link: a logo on a login page, an image in a mail. (This
        /// endpoint is for internal use only! The link comes from get-file.)
        /// </summary>
        /// <remarks>
        /// The file is a tenant's content served from the platform's own host, so an image is shown and everything else is
        /// a download, and the response headers keep a browser from running a script in it (an SVG can hold one).
        /// </remarks>
        [ApiExplorerSettings(IgnoreApi = true)]
        [HttpGet("public-file")]
        [AllowAnonymous]
        public async Task<IActionResult> PublicFile([FromQuery] DownloadFileRequest request)
        {
            var file = await _fileManagementService.DownloadPublicFileAsync(request);
            if (file.FileStream == null)
                return NotFound();

            Response.Headers.XContentTypeOptions = "nosniff";
            Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; sandbox";
            Response.Headers["Cross-Origin-Resource-Policy"] = "cross-origin";
            // A changed image is another file or version, so another link. An hour limits how long a deleted one is still seen.
            Response.Headers.CacheControl = "public, max-age=3600";

            return _shownImageTypes.TryGetValue(Path.GetExtension(file.FileName ?? string.Empty), out var contentType)
                ? File(file.FileStream, contentType)
                : File(file.FileStream, "application/octet-stream", file.FileName);
        }


        /// <summary>
        /// Updates additional information for a file, such as metadata or custom attributes.
        /// </summary>
        /// <param name="command"></param>
        /// <returns></returns>
        [HttpPost("UpdateFileAdditionalInfo")]
        [HttpPost("update-file-additional-info")]
        [ProtectedEndPoint("blocks-data::file::update-file-additional-info")]
        public async Task<IActionResult> UpdateFileAdditionalInfo([FromBody] UpdateFileRequest command)
        {
            if (command == null) return BadRequest();
            var result = await _fileManagementService.UpdateFileAsync(command);
            return result.IsSuccess ? Ok(result) : BadRequest(result);
        }

        /// <summary>
        /// Retrieves the version history of a file, including details about each version and pagination information.
        /// </summary>
        /// <param name="request"></param>
        /// <returns></returns>
        [HttpGet("GetFileVersions")]
        [HttpGet("get-file-versions")]
        [ProtectedEndPoint("blocks-data::file::get-file-versions")]
        [ValidateRequest]
        public async Task<IActionResult> GetFileVersions([FromQuery] GetFileVersionsRequest request)
        {
            var page = await _fileService.GetVersionsAsync(request.FileId, request.Cursor, request.Limit);
            return Ok(new FileVersionsResponse
            {
                Items = page.Items.Select(FileVersionDto.From).ToList(),
                NextCursor = page.NextCursor,
                HasMore = page.HasMore,
            });
        }

        /// <summary>
        /// Creates a new version of a file, allowing for version control and tracking of changes over time.
        /// </summary>
        /// <param name="request"></param>
        /// <returns></returns>
        [HttpPost("CreateFileVersion")]
        [HttpPost("create-file-version")]
        [ProtectedEndPoint("blocks-data::file::create-file-version")]
        [ValidateRequest]
        public async Task<IActionResult> CreateFileVersion([FromBody] CreateFileVersionRequest request)
        {
            var result = await _fileManagementService.CreateFileVersionAsync(request);
            return result.IsSuccess ? Ok(result) : BadRequest(result);
        }

        /// <summary>
        /// Copies a file into another directory without duplicating its stored bytes.
        /// </summary>
        /// <param name="request"></param>
        /// <returns></returns>
        [HttpPost("CopyFile")]
        [HttpPost("copy-file")]
        [ProtectedEndPoint("blocks-data::file::copy-file")]
        [ValidateRequest]
        public async Task<IActionResult> CopyFile([FromBody] CopyFileRequest request)
        {
            var result = await _fileService.CopyFileAsync(request.FileId, request.TargetDirectoryId, request.CopyAccessPolicies);
            return result.Status == FileOperationStatus.Succeeded
                ? Ok(new { fileId = result.NewFileId })
                : MapFileOperation(result.Status);
        }

        /// <summary>
        /// Moves a file to another directory without changing its stored bytes.
        /// </summary>
        /// <param name="request"></param>
        /// <returns></returns>
        [HttpPost("MoveFile")]
        [HttpPost("move-file")]
        [ProtectedEndPoint("blocks-data::file::move-file")]
        [ValidateRequest]
        public async Task<IActionResult> MoveFile([FromBody] MoveFileRequest request)
        {
            var result = await _fileService.MoveFileAsync(request.FileId, request.TargetDirectoryId);
            return result.Status == FileOperationStatus.Succeeded
                ? Ok(new { fileId = request.FileId })
                : MapFileOperation(result.Status);
        }

        /// <summary>
        /// Renames a file, allowing for changing its name while keeping it in the same directory and preserving its stored bytes.
        /// </summary>
        /// <param name="request"></param>
        /// <returns></returns>
        [HttpPost("RenameFile")]
        [HttpPost("rename-file")]
        [ProtectedEndPoint("blocks-data::file::rename-file")]
        [ValidateRequest]
        public async Task<IActionResult> RenameFile([FromBody] RenameFileRequest request)
        {
            var result = await _fileService.RenameFileAsync(request.FileId, request.Name);
            return result.Status == FileOperationStatus.Succeeded
                ? Ok(new { fileId = request.FileId })
                : MapFileOperation(result.Status);
        }

        private IActionResult MapFileOperation(FileOperationStatus status) => status switch
        {
            FileOperationStatus.FileNotFound => NotFound(new { message = "File not found." }),
            FileOperationStatus.TargetNotFound => NotFound(new { message = "Target directory not found." }),
            FileOperationStatus.NameConflict => Conflict(new { message = "A file with that name already exists in the target directory." }),
            FileOperationStatus.ExtensionNotAllowed => BadRequest(new { message = "The target directory does not allow this file extension." }),
            FileOperationStatus.InvalidName => BadRequest(new { message = "A file name is required." }),
            FileOperationStatus.NotPermitted => Forbid(),
            _ => BadRequest(new { message = "The file operation could not be completed." }),
        };
    }
}
