using Blocks.DataTransfer.Areas;
using Blocks.DataTransfer.Jobs;
using Blocks.DataTransfer.Mvc;
using Blocks.Genesis;
using Configuration.DomainService.ApiEndpoints.Transfer;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Os;

/// <summary>
/// API endpoint settings (captcha and MFA) import, update only, and export (story #258) on the shared transfer flow: export is a background job whose
/// file is saved Private in Storage; import uploads the file to Storage, previews it and queues the apply job.
/// </summary>
[ApiController]
[Route("[controller]/[action]")]
public class ApiEndpointSettingsTransferController : ControllerBase
{
    private const string Read = "blocks-iam::iam::permissions";
    private const string Manage = "blocks-iam::iam::mutate-permissions";

    /// <summary><c>POST</c> — starts the export of the chosen endpoints (none: all).</summary>
    [HttpPost]
    [ProtectedEndPoint(Read)]
    [DataTransferErrorFilter]
    [DataTransferRequestSizeLimit]
    public Task<IActionResult> Export([FromBody] TransferExportRequest? request, [FromServices] ITransferExportService exports, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(exports);
        return TransferActionResult.JsonAsync(exports.StartAsync(ApiEndpointSettingsTransferArea.Name, request, ct));
    }

    /// <summary><c>POST</c> — a Private upload link for the import file.</summary>
    [HttpPost]
    [ProtectedEndPoint(Manage)]
    [DataTransferErrorFilter]
    [DataTransferRequestSizeLimit]
    public Task<IActionResult> ImportUploadUrl([FromBody] TransferUploadRequest? request, [FromServices] ITransferImportService imports, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(imports);
        return TransferActionResult.JsonAsync(imports.CreateUploadAsync(ApiEndpointSettingsTransferArea.Name, request, ct));
    }

    /// <summary><c>POST</c> — previews the stored file; saves nothing.</summary>
    [HttpPost]
    [ProtectedEndPoint(Manage)]
    [DataTransferErrorFilter]
    [DataTransferRequestSizeLimit]
    public Task<IActionResult> ImportPreview([FromBody] TransferPreviewRequest? request, [FromServices] ITransferImportService imports, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(imports);
        return TransferActionResult.JsonAsync(imports.PreviewAsync(ApiEndpointSettingsTransferArea.Name, request, ct));
    }

    /// <summary><c>POST</c> — queues the import job with the ticked rows.</summary>
    [HttpPost]
    [ProtectedEndPoint(Manage)]
    [DataTransferErrorFilter]
    [DataTransferRequestSizeLimit]
    public Task<IActionResult> ImportApply([FromBody] TransferApplyRequest? request, [FromServices] ITransferImportService imports, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(imports);
        return TransferActionResult.JsonAsync(imports.StartApplyAsync(ApiEndpointSettingsTransferArea.Name, request, ct));
    }
}
