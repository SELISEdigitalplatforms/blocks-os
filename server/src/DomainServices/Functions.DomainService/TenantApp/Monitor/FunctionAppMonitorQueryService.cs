using System.Text.Json;
using Functions.DomainService.TenantApp.Service;
using Microsoft.Extensions.Logging;

namespace Functions.DomainService.TenantApp.Monitor
{
    /// <summary>A page of items.</summary>
    public sealed record FunctionAppPage<T>(IReadOnlyList<T> Items, long TotalCount);

    /// <summary>One minute of a tenant (or one function), all pods added up.</summary>
    public sealed record FunctionAppMinutePoint(
        DateTime Minute, long Count, long Errors, long ColdStarts, long AvgMs, long MaxMs, long P50Ms, long P95Ms, long BytesIn, long BytesOut, long LogsDropped);

    /// <summary>Monitor reads for the UI (stats, pod events, builds, audit; runs come from the Function BE service). Page size max 100; stats span max 7 days.</summary>
    public interface IFunctionAppMonitorQueryService
    {
        Task<IReadOnlyList<FunctionAppMinutePoint>> GetStatsAsync(string tenantId, DateTime from, DateTime to, string? functionId, CancellationToken cancellationToken = default);
        Task<FunctionAppPage<FunctionPodEventEntity>> GetPodEventsAsync(string tenantId, int page, int size, CancellationToken cancellationToken = default);
        Task<FunctionAppPage<FunctionAppBuildEntity>> GetBuildsAsync(string tenantId, int page, int size, CancellationToken cancellationToken = default);

        /// <summary>One build. Its report (the findings) is read from the service when asked: OS does not store it.</summary>
        Task<FunctionAppBuildEntity> GetBuildAsync(string tenantId, string? userId, string buildId, CancellationToken cancellationToken = default);

        Task<FunctionAppPage<FunctionAppAuditEventEntity>> GetAuditAsync(string tenantId, int page, int size, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionAppMonitorQueryService"/>
    public sealed class FunctionAppMonitorQueryService : IFunctionAppMonitorQueryService
    {
        private const int MaxPageSize = 100;
        private const int MaxStatRows = 50_000;
        private static readonly TimeSpan MaxSpan = TimeSpan.FromDays(7);

        private readonly IFunctionAppMonitorQueryRepository _repository;
        private readonly IFunctionsServiceClient _service;
        private readonly ILogger<FunctionAppMonitorQueryService> _logger;

        public FunctionAppMonitorQueryService(IFunctionAppMonitorQueryRepository repository, IFunctionsServiceClient service, ILogger<FunctionAppMonitorQueryService> logger)
        {
            _repository = repository;
            _service = service;
            _logger = logger;
        }

        public async Task<IReadOnlyList<FunctionAppMinutePoint>> GetStatsAsync(string tenantId, DateTime from, DateTime to, string? functionId, CancellationToken cancellationToken = default)
        {
            if (to <= from || to - from > MaxSpan) throw FunctionAppException.BadRequest("Pick a time range of at most 7 days (from before to).");
            var rows = await _repository.GetMinuteStatsAsync(tenantId, from.ToUniversalTime(), to.ToUniversalTime(), functionId, MaxStatRows, cancellationToken);
            return Sum(rows);
        }

        public async Task<FunctionAppPage<FunctionPodEventEntity>> GetPodEventsAsync(string tenantId, int page, int size, CancellationToken cancellationToken = default)
        {
            var (items, total) = await _repository.GetPodEventsAsync(tenantId, Math.Max(0, page), Size(size), cancellationToken);
            return new(items, total);
        }

        public async Task<FunctionAppPage<FunctionAppBuildEntity>> GetBuildsAsync(string tenantId, int page, int size, CancellationToken cancellationToken = default)
        {
            var (items, total) = await _repository.GetBuildsAsync(tenantId, Math.Max(0, page), Size(size), cancellationToken);
            return new(items, total);
        }

        public async Task<FunctionAppBuildEntity> GetBuildAsync(string tenantId, string? userId, string buildId, CancellationToken cancellationToken = default)
        {
            var build = await _repository.GetBuildAsync(tenantId, buildId, cancellationToken) ?? throw FunctionAppException.NotFound("No such build.");
            if (build.ReportJson is null && !string.IsNullOrEmpty(build.DeployId)) build.ReportJson = await ReportOfAsync(build.DeployId, userId, cancellationToken);
            return build;
        }

        /// <summary>The report of the service's deploy record; null when the service has none (kept for its own retention) or cannot be reached: the build is still shown.</summary>
        private async Task<string?> ReportOfAsync(string deployId, string? userId, CancellationToken cancellationToken)
        {
            try
            {
                var deploy = await _service.SendAsync(HttpMethod.Get, $"/v1/deploys/{Uri.EscapeDataString(deployId)}", null, userId, cancellationToken);
                return deploy is { ValueKind: JsonValueKind.Object } record && record.TryGetProperty("report", out var report) && report.ValueKind == JsonValueKind.Object
                    ? report.GetRawText()
                    : null;
            }
            catch (FunctionAppException ex)
            {
                _logger.LogWarning(ex, "The build report of deploy {DeployId} could not be read from the service", deployId);
                return null;
            }
        }

        public async Task<FunctionAppPage<FunctionAppAuditEventEntity>> GetAuditAsync(string tenantId, int page, int size, CancellationToken cancellationToken = default)
        {
            var (items, total) = await _repository.GetAuditAsync(tenantId, Math.Max(0, page), Size(size), cancellationToken);
            return new(items, total);
        }

        /// <summary>Adds the rows of every pod (and function) per minute; percentiles come from the merged histogram.</summary>
        internal static IReadOnlyList<FunctionAppMinutePoint> Sum(IEnumerable<FunctionMinuteStatEntity> rows)
            => [.. rows.GroupBy(r => r.Minute).OrderBy(g => g.Key).Select(g =>
            {
                var histogram = new long[MonitorLimits.HistogramBuckets];
                foreach (var row in g)
                {
                    foreach (var (bucket, bucketCount) in row.Histogram)
                    {
                        if (int.TryParse(bucket, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var i) && i < histogram.Length) histogram[i] += bucketCount;
                    }
                }
                var count = g.Sum(r => r.Count);
                return new FunctionAppMinutePoint(
                    g.Key, count, g.Sum(r => r.Errors), g.Sum(r => r.ColdStarts),
                    count == 0 ? 0 : g.Sum(r => r.DurationMsSum) / count, g.Max(r => r.DurationMsMax),
                    MonitorLimits.PercentileMs(histogram, 0.5), MonitorLimits.PercentileMs(histogram, 0.95),
                    g.Sum(r => r.BytesIn), g.Sum(r => r.BytesOut), g.Sum(r => r.LogsDropped));
            })];

        private static int Size(int size) => Math.Clamp(size <= 0 ? 20 : size, 1, MaxPageSize);
    }
}
