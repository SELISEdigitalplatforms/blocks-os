using Blocks.Genesis.Entities.Monitor;
using Monitor.DomainService.Shared.Models;

namespace Monitor.DomainService.Monitor.Services
{
    public interface IMonitorPingService
    {
        Task InitializeQueueAsync();
        Task<MonitorPingLog> MonitorPingAsync(MonitorConfiguration config);
        Task<BaseApiResponse> GetPingLogsByDateRangeAsync(string monitorId, string? startDateStr, string? endDateStr);
    }
}
