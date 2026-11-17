using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Monitor.DomainService.Health.Services
{
    /// <summary>
    /// The old hosts' unleased health-check loop. Registered nowhere: two replicas would both check and both raise
    /// "No ping" incidents. Monitor.Worker runs <see cref="HealthCheckService.StartAsync"/> under its leader lease.
    /// </summary>
    public class HealthCheckBackgroundWorker : BackgroundService
    {
        private readonly HealthCheckService _healthCheckService;
        private readonly ILogger<HealthCheckBackgroundWorker> _logger;

        public HealthCheckBackgroundWorker(
            HealthCheckService healthCheckService,
            ILogger<HealthCheckBackgroundWorker> logger)
        {
            _healthCheckService = healthCheckService;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("[HealthCheckBackgroundWorker] Starting background health checks...");
            await _healthCheckService.StartAsync(stoppingToken);
            _logger.LogInformation("[HealthCheckBackgroundWorker] Health check service stopped.");
        }
    }
}
