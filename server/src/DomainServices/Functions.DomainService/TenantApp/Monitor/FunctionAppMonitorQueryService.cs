namespace Functions.DomainService.TenantApp.Monitor
{
    /// <summary>A page of items.</summary>
    public sealed record FunctionAppPage<T>(IReadOnlyList<T> Items, long TotalCount);

    /// <summary>One run with its log lines.</summary>
    public sealed record FunctionAppRunDetail(string RequestId, IReadOnlyList<FunctionAppRunEntity> Runs, IReadOnlyList<FunctionAppRunLogEntity> Logs);

    /// <summary>Run list filters; all optional. Outcome ok | error; trigger http | action | queue | schedule; from/to on EndedAt.</summary>
    public sealed record FunctionAppRunQuery(string? FunctionId = null, string? Outcome = null, string? Trigger = null, DateTime? From = null, DateTime? To = null);

    /// <summary>Log line filters; all optional. Level info | warn | error; from/to on At.</summary>
    public sealed record FunctionAppLogQuery(string? FunctionId = null, string? Level = null, DateTime? From = null, DateTime? To = null);

    /// <summary>One minute of a tenant (or one function), all pods added up.</summary>
    public sealed record FunctionAppMinutePoint(
        DateTime Minute, long Count, long Errors, long ColdStarts, long AvgMs, long MaxMs, long P50Ms, long P95Ms, long BytesIn, long BytesOut, long LogsDropped);

    /// <summary>Monitor reads for the UI. Page size max 100; stats span max 7 days.</summary>
    public interface IFunctionAppMonitorQueryService
    {
        Task<FunctionAppPage<FunctionAppRunEntity>> GetRunsAsync(string tenantId, FunctionAppRunQuery query, int page, int size, CancellationToken cancellationToken = default);

        /// <summary>Log lines of all runs, newest first.</summary>
        Task<FunctionAppPage<FunctionAppRunLogEntity>> GetLogsAsync(string tenantId, FunctionAppLogQuery query, int page, int size, CancellationToken cancellationToken = default);
        Task<FunctionAppRunDetail> GetRunAsync(string tenantId, string requestId, CancellationToken cancellationToken = default);
        Task<IReadOnlyList<FunctionAppMinutePoint>> GetStatsAsync(string tenantId, DateTime from, DateTime to, string? functionId, CancellationToken cancellationToken = default);
        Task<FunctionAppPage<FunctionPodEventEntity>> GetPodEventsAsync(string tenantId, int page, int size, CancellationToken cancellationToken = default);
        Task<FunctionAppPage<FunctionAppBuildEntity>> GetBuildsAsync(string tenantId, int page, int size, CancellationToken cancellationToken = default);
        Task<FunctionAppBuildEntity> GetBuildAsync(string tenantId, string buildId, CancellationToken cancellationToken = default);
        Task<FunctionAppPage<FunctionAppAuditEventEntity>> GetAuditAsync(string tenantId, int page, int size, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionAppMonitorQueryService"/>
    public sealed class FunctionAppMonitorQueryService : IFunctionAppMonitorQueryService
    {
        private const int MaxPageSize = 100;
        private const int MaxLogLines = 2000;
        private const int MaxStatRows = 50_000;
        private static readonly TimeSpan MaxSpan = TimeSpan.FromDays(7);

        private readonly IFunctionAppMonitorQueryRepository _repository;

        public FunctionAppMonitorQueryService(IFunctionAppMonitorQueryRepository repository)
        {
            _repository = repository;
        }

        public async Task<FunctionAppPage<FunctionAppRunEntity>> GetRunsAsync(string tenantId, FunctionAppRunQuery query, int page, int size, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            if (query.Outcome is not (null or "" or "ok" or "error")) throw FunctionAppException.BadRequest("outcome is ok or error.");
            if (!string.IsNullOrEmpty(query.Trigger) && !MonitorRecordMapper.Triggers.Contains(query.Trigger)) throw FunctionAppException.BadRequest("trigger is http, action, queue or schedule.");
            RequireRange(query.From, query.To);
            var (items, total) = await _repository.GetRunsAsync(tenantId, query with { From = query.From?.ToUniversalTime(), To = query.To?.ToUniversalTime() }, Math.Max(0, page), Size(size), cancellationToken);
            return new(items, total);
        }

        public async Task<FunctionAppPage<FunctionAppRunLogEntity>> GetLogsAsync(string tenantId, FunctionAppLogQuery query, int page, int size, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            if (!string.IsNullOrEmpty(query.Level) && !MonitorRecordMapper.Levels.Contains(query.Level)) throw FunctionAppException.BadRequest("level is info, warn or error.");
            RequireRange(query.From, query.To);
            var (items, total) = await _repository.GetLogPageAsync(tenantId, query with { From = query.From?.ToUniversalTime(), To = query.To?.ToUniversalTime() }, Math.Max(0, page), Size(size), cancellationToken);
            return new(items, total);
        }

        private static void RequireRange(DateTime? from, DateTime? to)
        {
            if (from is not null && to is not null && to <= from) throw FunctionAppException.BadRequest("from is before to.");
        }

        public async Task<FunctionAppRunDetail> GetRunAsync(string tenantId, string requestId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(requestId) || requestId.Length > MonitorLimits.MaxIdChars) throw FunctionAppException.BadRequest("requestId is not valid.");
            var runs = await _repository.GetRunsByRequestAsync(tenantId, requestId, cancellationToken);
            var logs = await _repository.GetLogsAsync(tenantId, requestId, MaxLogLines, cancellationToken);
            if (runs.Count == 0 && logs.Count == 0) throw FunctionAppException.NotFound("No such run.");
            return new(requestId, runs, logs);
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

        public async Task<FunctionAppBuildEntity> GetBuildAsync(string tenantId, string buildId, CancellationToken cancellationToken = default)
            => await _repository.GetBuildAsync(tenantId, buildId, cancellationToken) ?? throw FunctionAppException.NotFound("No such build.");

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
