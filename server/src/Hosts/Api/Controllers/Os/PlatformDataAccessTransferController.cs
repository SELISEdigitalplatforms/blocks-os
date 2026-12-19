using Blocks.DataTransfer.Areas;
using Blocks.DataTransfer.Jobs;
using Blocks.DataTransfer.Mvc;
using Blocks.Genesis;
using Configuration.DomainService.DataGateway.Transfer;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Os;

/// <summary>
/// Platform data access (schema access levels and policies) import and export (story #258) on the shared transfer flow:
/// export is a background job whose file is saved Private in Storage; import uploads the file to Storage, previews it
/// and queues the apply job.
/// </summary>
[ApiController]
[Route("[controller]/[action]")]
public class PlatformDataAccessTransferController : ControllerBase
{
    private const string Read = "blocks-data::data-access::get-data-access-policy";
    private const string Manage = "blocks-data::data-access::update-data-access-policy";

    /// <summary><c>POST</c> — starts the export of the chosen schemas and policies (none: all).</summary>
    [HttpPost]
    [ProtectedEndPoint(Read)]
    [DataTransferErrorFilter]
    [DataTransferRequestSizeLimit]
    public Task<IActionResult> Export([FromBody] TransferExportRequest? request, [FromServices] ITransferExportService exports, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(exports);
        return TransferActionResult.JsonAsync(exports.StartAsync(PlatformDataAccessTransferArea.Name, request, ct));
    }

    /// <summary><c>POST</c> — a Private upload link for the import file.</summary>
    [HttpPost]
    [ProtectedEndPoint(Manage)]
    [DataTransferErrorFilter]
    [DataTransferRequestSizeLimit]
    public Task<IActionResult> ImportUploadUrl([FromBody] TransferUploadRequest? request, [FromServices] ITransferImportService imports, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(imports);
        return TransferActionResult.JsonAsync(imports.CreateUploadAsync(PlatformDataAccessTransferArea.Name, request, ct));
    }

    /// <summary><c>POST</c> — previews the stored file; saves nothing.</summary>
    [HttpPost]
    [ProtectedEndPoint(Manage)]
    [DataTransferErrorFilter]
    [DataTransferRequestSizeLimit]
    public Task<IActionResult> ImportPreview([FromBody] TransferPreviewRequest? request, [FromServices] ITransferImportService imports, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(imports);
        return TransferActionResult.JsonAsync(imports.PreviewAsync(PlatformDataAccessTransferArea.Name, request, ct));
    }

    /// <summary><c>POST</c> — queues the import job with the ticked rows.</summary>
    [HttpPost]
    [ProtectedEndPoint(Manage)]
    [DataTransferErrorFilter]
    [DataTransferRequestSizeLimit]
    public Task<IActionResult> ImportApply([FromBody] TransferApplyRequest? request, [FromServices] ITransferImportService imports, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(imports);
        return TransferActionResult.JsonAsync(imports.StartApplyAsync(PlatformDataAccessTransferArea.Name, request, ct));
    }
}
