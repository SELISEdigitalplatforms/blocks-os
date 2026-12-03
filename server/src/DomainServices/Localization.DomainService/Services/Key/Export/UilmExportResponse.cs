using Blocks.Genesis;

namespace Localization.DomainService.Services
{
    /// <summary>The answer to <c>POST /Key/UilmExport</c>: the existing <c>isSuccess</c>/<c>errors</c>, plus the queued file's id and name.</summary>
    public class UilmExportResponse : BaseMutationResponse
    {
        public string? FileId { get; set; }
        public string? FileName { get; set; }
    }
}
