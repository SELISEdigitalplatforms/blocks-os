namespace Localization.DomainService.Services
{
    /// <summary><c>GET /Key/GetUilmExport?fileId=</c>: one export record of the caller's project.</summary>
    public class GetUilmExportRequest
    {
        public const int MaxFileIdLength = 128;

        public string? FileId { get; set; }
    }
}
