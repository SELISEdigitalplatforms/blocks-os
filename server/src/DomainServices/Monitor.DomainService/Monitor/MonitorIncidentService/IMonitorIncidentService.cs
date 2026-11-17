using Blocks.Genesis.Entities.Monitor;
using Monitor.DomainService.Monitor.Models;
using Monitor.DomainService.Shared.Models;

namespace Monitor.DomainService.Monitor.MonitorIncidentService
{
    public interface IMonitorIncidentService
    {
        Task HandleIncidentAsync(MonitorConfiguration config, MonitorPingLog response);
        Task<PaginatedResponse> GetIncidentsByMonitorIdAsync(string monitorId, int pageNumber, int pageSize, string? sortProperty = null, bool sortIsDescending = true);
        Task<MonitorDetailsResponse> GetIncidentsDurationByDateRangeAsync(string monitorId);
        Task<BaseApiResponse> GetDownTimeLogsByDateRangeAsync(string monitorId, string? startDateStr, string? endDateStr);
    }
}
