using Blocks.DataTransfer.Areas;
using Blocks.DataTransfer.Jobs;
using Blocks.DataTransfer.Mvc;
using Blocks.Genesis;
using Localization.DomainService.Services.Transfer;
using Localization.DomainService.Utilities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Localization;

/// <summary>
/// Languages and modules import and export (story #258) on the shared transfer flow: export is a background job whose
/// file is saved Private in Storage; import uploads the file to Storage, previews it and queues the apply job.
/// </summary>
[ApiController]
[Route("[controller]/[action]")]
public class LocalizationTransferController : ControllerBase
{
    private const string Manage = $"{Constants.ServiceName}::language::save";

    /// <summary><c>POST</c> — starts the export of the chosen languages and modules (none: all).</summary>
    [HttpPost]
    [Authorize]
    [DataTransferErrorFilter]
    [DataTransferRequestSizeLimit]
    public Task<IActionResult> Export([FromBody] TransferExportRequest? request, [FromServices] ITransferExportService exports, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(exports);
        return TransferActionResult.JsonAsync(exports.StartAsync(LocalizationTransferArea.Name, request, ct));
    }

    /// <summary><c>POST</c> — a Private upload link for the import file.</summary>
    [HttpPost]
    [ProtectedEndPoint(Manage)]
    [DataTransferErrorFilter]
    [DataTransferRequestSizeLimit]
    public Task<IActionResult> ImportUploadUrl([FromBody] TransferUploadRequest? request, [FromServices] ITransferImportService imports, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(imports);
        return TransferActionResult.JsonAsync(imports.CreateUploadAsync(LocalizationTransferArea.Name, request, ct));
    }

    /// <summary><c>POST</c> — previews the stored file; saves nothing.</summary>
    [HttpPost]
    [ProtectedEndPoint(Manage)]
    [DataTransferErrorFilter]
    [DataTransferRequestSizeLimit]
    public Task<IActionResult> ImportPreview([FromBody] TransferPreviewRequest? request, [FromServices] ITransferImportService imports, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(imports);
        return TransferActionResult.JsonAsync(imports.PreviewAsync(LocalizationTransferArea.Name, request, ct));
    }

    /// <summary><c>POST</c> — queues the import job with the ticked rows.</summary>
    [HttpPost]
    [ProtectedEndPoint(Manage)]
    [DataTransferErrorFilter]
    [DataTransferRequestSizeLimit]
    public Task<IActionResult> ImportApply([FromBody] TransferApplyRequest? request, [FromServices] ITransferImportService imports, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(imports);
        return TransferActionResult.JsonAsync(imports.StartApplyAsync(LocalizationTransferArea.Name, request, ct));
    }
}
