using Blocks.DataTransfer.Areas;
using Blocks.DataTransfer.Mvc;
using Blocks.Genesis;
using Configuration.DomainService.Integration.Transfer;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Os;

/// <summary>
/// Integration connections export (story #258) on the shared transfer flow: export is a background job whose
/// file is saved Private in Storage. Export only: a connection is made by its setup run, never by a file.
/// </summary>
[ApiController]
[Route("[controller]/[action]")]
public class IntegrationTransferController : ControllerBase
{
    private const string Read = "blocks-os::integration::get";

    /// <summary><c>POST</c> — starts the export of the chosen connections (none: all).</summary>
    [HttpPost]
    [ProtectedEndPoint(Read)]
    [DataTransferErrorFilter]
    [DataTransferRequestSizeLimit]
    public Task<IActionResult> Export([FromBody] TransferExportRequest? request, [FromServices] ITransferExportService exports, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(exports);
        return TransferActionResult.JsonAsync(exports.StartAsync(IntegrationTransferArea.Name, request, ct));
    }
}
