using Blocks.Genesis.Entities.Monitor;
using Monitor.DomainService.Shared.Models;

namespace Monitor.DomainService.Monitor.Models
{
    public class MonitorDetailsResponse: BaseApiResponse
    {
        public List<MonitorDateRangeSummaryResponse> DateRangeSummary { get; set; } = new List<MonitorDateRangeSummaryResponse>();
        public List<MonitorIncident> MonitorIncidents { get; set; } = new List<MonitorIncident>();

    }
}
