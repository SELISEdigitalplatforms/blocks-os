using System.Diagnostics;
using Blocks.Genesis.Entities.Monitor;
using Monitor.DomainService.Shared.Services;
using Microsoft.Extensions.Logging;
using Monitor.DomainService.Monitor.MonitorIncidentService;
using System.Text.Json;
using Monitor.DomainService.Monitor.Models;
using Monitor.DomainService.Shared.Models;
using Monitor.DomainService.Shared.Utilities;
using System.Globalization;

namespace Monitor.DomainService.Monitor.Services
{
    public class MonitorPingService : IMonitorPingService
    {
        private readonly IMonitorConfigurationRepoService _monitorConfigurationRepoService;
        private readonly IMonitorIncidentService _monitorIncidentService;
        private readonly IHttpHelperServices _httpHelperServices;
        private readonly IMonitorQueueManager _monitorQueueManager;
        private readonly ILogger<MonitorPingService> _logger;
        public MonitorPingService(
            IMonitorConfigurationRepoService monitorConfigurationRepoService,
            IHttpHelperServices httpHelperServices,
            IMonitorQueueManager monitorQueueManager,
            IMonitorIncidentService monitorIncidentService,
            ILogger<MonitorPingService> logger)
        {
            _monitorConfigurationRepoService = monitorConfigurationRepoService;
            _httpHelperServices = httpHelperServices;
            _logger = logger;
            _monitorQueueManager = monitorQueueManager;
            _monitorIncidentService = monitorIncidentService;
        }

        private static BaseApiResponse FailResponse(string message) =>
            new BaseApiResponse { IsSuccess = false, Message = message };

        private static BaseApiResponse OkResponse(string message, object data = null) =>
            new BaseApiResponse { IsSuccess = true, Message = message, Data = data };

        public async Task InitializeQueueAsync()
        {
            var activeConfigs = await _monitorConfigurationRepoService.GetAllConfigurationListAsync();

            foreach (var config in activeConfigs)
            {
                _monitorQueueManager.Enqueue(new MonitorQueueTask(config));
            }

            _logger.LogInformation("Initialized {Count} monitors into the queue.", activeConfigs.Count);
        }

        public async Task<MonitorPingLog> MonitorPingAsync(MonitorConfiguration config, CancellationToken cancellationToken = default)
        {
            var stopwatch = Stopwatch.StartNew();
            var log = new MonitorPingLog
            {
                MonitorId = config.ItemId,
                Url = config.Url,
                Timestamp = DateTime.UtcNow,
                HttpMethodType = config.HttpMethodType,
            };

            try
            {
                HttpMethod method = config.HttpMethodType switch
                {
                    HttpMethodTypes.HEAD => HttpMethod.Head,
                    HttpMethodTypes.POST => HttpMethod.Post,
                    HttpMethodTypes.GET => HttpMethod.Get,
                    _ => HttpMethod.Get,
                };
                var payload = !string.IsNullOrWhiteSpace(config.CustomPayload) ? JsonDocument.Parse(config.CustomPayload) : null;
                Dictionary<string, string>? headers = !string.IsNullOrWhiteSpace(config.CustomHttpHeaders) ? JsonSerializer.Deserialize<Dictionary<string, string>>(config.CustomHttpHeaders) : null;

                var (response, httpResponse) =
                    await _httpHelperServices.MakeHttpRequest<object>(
                        clientName: MonitorOutboundGuard.HttpClientName,
                        url: config.Url,
                        method: method,
                        payload: payload,
                        headers: headers,
                        token: null,
                        cancellationToken: cancellationToken
                    );

                stopwatch.Stop();

                log.ResponseTimeMs = stopwatch.Elapsed.TotalMilliseconds;
                log.StatusCode = (int)httpResponse.StatusCode;
                log.ResponseMessage = httpResponse.ReasonPhrase;
                log.IsSuccess = httpResponse.IsSuccessStatusCode;

                if (response != null)
                {
                    log.ResponseMessage = await httpResponse.Content.ReadAsStringAsync();
                }
                // Debug: runs on every check; the result itself goes to incident handling and is returned to the caller.
                _logger.LogDebug("[{Url}] => {StatusCode} in {ResponseTimeMs}ms", config.Url, log.StatusCode, log.ResponseTimeMs);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                log.ResponseTimeMs = stopwatch.Elapsed.TotalMilliseconds;
                log.IsSuccess = false;
                log.ResponseMessage = $"Error: {ex.Message}";
                log.StatusCode = -1;

                _logger.LogError(ex, "Monitor failed for {Url}", config.Url);
            }

            // Collection cut: ping logs are no longer saved; MonitorPingLogs is dropped by the migration.
            // A term that ended while the request ran leaves the verdict to the next leader.
            cancellationToken.ThrowIfCancellationRequested();
            await _monitorIncidentService.HandleIncidentAsync(config, log);

            return log;
        }


        public async Task<BaseApiResponse> GetPingLogsByDateRangeAsync(string monitorId, string? startDateStr, string? endDateStr)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(monitorId))
                {
                    _logger.LogWarning("MonitorId is null or empty while fetching ping logs.");
                    return FailResponse("MonitorId cannot be null or empty.");
                }

                DateTime endDateUtc = DateTime.UtcNow;
                DateTime startDateUtc = endDateUtc.AddHours(-1);

                if (!string.IsNullOrWhiteSpace(startDateStr) && DateTime.TryParse(startDateStr, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedStart))
                    startDateUtc = parsedStart.ToUniversalTime();

                if (!string.IsNullOrWhiteSpace(endDateStr) && DateTime.TryParse(endDateStr, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedEnd))
                    endDateUtc = parsedEnd.ToUniversalTime();

                if (endDateUtc < startDateUtc)
                {
                    _logger.LogWarning("End date is earlier than start date. MonitorId: {MonitorId}", LogValue.Clean(monitorId));
                    return FailResponse("End date cannot be earlier than start date.");
                }

                var monitorConfig = await _monitorConfigurationRepoService.GetConfigurationAsync(monitorId);
                // Another project's monitor is answered exactly like a missing one.
                if (monitorConfig == null || MonitorTenantAccess.IsHiddenFromCaller(monitorConfig))
                {
                    _logger.LogWarning("Monitor configuration not found for MonitorId {MonitorId}", LogValue.Clean(monitorId));
                    return FailResponse($"Monitor configuration not found for MonitorId: {monitorId}");
                }

                // MonitorPingLogs has had no writer since ping logs were cut (MonitorPingAsync saves none), so the old
                // range read could only find nothing: the answer is the one it gave for an empty range, without
                // the read (design 9.2, Monitor.Worker: dead MonitorPingLogs read removed).
                _logger.LogInformation("No ping logs found for MonitorId {MonitorId} in range {Start} - {End}", LogValue.Clean(monitorId), startDateUtc, endDateUtc);
                return OkResponse("No ping logs found for the given date range.", new List<MonitorPingLogSummary>());
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching ping logs for MonitorId {MonitorId} between {StartDate} and {EndDate}", LogValue.Clean(monitorId), LogValue.Clean(startDateStr), LogValue.Clean(endDateStr));
                return FailResponse($"An error occurred while fetching ping logs: {ex.Message}");
            }
        }
    }
}
