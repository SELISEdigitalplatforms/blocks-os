using Scheduler.DomainService.Models;
using Blocks.Genesis.Entities.Logic;

namespace Scheduler.DomainService.Dtos.Requests
{
    public class CreateScheduleRequestDto
    {
        public string Name { get; set; }
        public string? Description { get; set; }
        public string Payload { get; set; }
        public string CronExpression { get; set; }
        public DateTime? StartDate { get; set; }
        public DateTime? EndDate { get; set; }
        public WebhookConfiguration Webhook { get; set; }

        /// <summary>IANA time zone id (e.g. "Asia/Dhaka"). Null, empty, "UTC" or "Etc/UTC" = UTC.
        /// Update replaces the whole schedule: omitting it on update stores UTC.</summary>
        public string? TimeZone { get; set; }

        /// <summary>Omitted = true (active). The import creates every schedule inactive.</summary>
        public bool IsActive { get; set; } = true;

        /// <summary>Omitted, blank or "default" = the Default organization; another id must be an enabled organization.</summary>
        public string? OrganizationId { get; set; }

        /// <summary>Omitted = no tags.</summary>
        public IReadOnlyList<string>? Tags { get; set; }

        public string? Language { get; set; }
    }
}
