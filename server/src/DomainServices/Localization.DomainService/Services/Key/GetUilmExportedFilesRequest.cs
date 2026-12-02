using Blocks.Genesis;

namespace Localization.DomainService.Services
{
    public class GetUilmExportedFilesRequest 
    {
        public const int MaxPageSize = 100;

        public int PageSize { get; set; } = 10;
        public int PageNumber { get; set; } = 0;
        public string? SearchText { get; set; } // Case-insensitive "contains" match on FileName, taken literally
        public DateRange? CreateDateRange { get; set; } // Date range filter on CreateDate
        /// <summary>The effective statuses to list (<see cref="UilmExportStatus"/>, any case); Ready only when absent.</summary>
        public List<string>? Statuses { get; set; }
    }
}
