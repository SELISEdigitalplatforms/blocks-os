using Blocks.Genesis.Entities.Monitor;
using Monitor.DomainService.Monitor.Models;

namespace Monitor.DomainService.Monitor.MonitorSchedulingService
{
    public interface IMonitorPingRepoService
    {
        Task SavePingLogAsync(MonitorPingLog log);
        Task<List<MonitorPingLogSummary>> GetPingLogsByDateRangeAsync(string monitorId, string startDateStr, string endDateStr);
    }
}
