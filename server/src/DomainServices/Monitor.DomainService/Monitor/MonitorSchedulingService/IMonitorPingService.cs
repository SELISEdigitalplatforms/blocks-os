using Blocks.Genesis.Entities.Monitor;
using Monitor.DomainService.Shared.Models;

namespace Monitor.DomainService.Monitor.Services
{
    public interface IMonitorPingService
    {
        Task InitializeQueueAsync();
        /// <summary>Pings the monitor and hands the result to the incident handling. A cancelled
        /// <paramref name="cancellationToken"/> ends it with <see cref="OperationCanceledException"/> and no incident.</summary>
        Task<MonitorPingLog> MonitorPingAsync(MonitorConfiguration config, CancellationToken cancellationToken = default);
        Task<BaseApiResponse> GetPingLogsByDateRangeAsync(string monitorId, string? startDateStr, string? endDateStr);
    }
}
