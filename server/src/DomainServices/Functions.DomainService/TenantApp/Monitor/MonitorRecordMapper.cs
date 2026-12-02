using System.Globalization;
using System.Text.Json;

namespace Functions.DomainService.TenantApp.Monitor
{
    /// <summary>
    /// Turns contract records into stored documents: lengths cut, numbers clamped, sender times far from the OS clock
    /// dropped (null). Never trusts a tenant id in a pod batch: the caller passes the session's tenant.
    /// </summary>
    internal static class MonitorRecordMapper
    {
        internal static readonly HashSet<string> Triggers = new(StringComparer.Ordinal) { "http", "action", "queue", "schedule" };
        internal static readonly HashSet<string> Levels = new(StringComparer.Ordinal) { "info", "warn", "error" };
        private static readonly HashSet<string> PodEventKinds = new(StringComparer.Ordinal)
            { "oom-killed", "restart", "scale-up", "scale-down", "evicted", "image-pull-error", "probe-failed" };

        public static string Cut(string? text, int max)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            return text.Length <= max ? text : text[..max];
        }

        public static bool TimeOk(DateTime at, DateTime now) => (at.ToUniversalTime() - now).Duration() <= MonitorLimits.MaxClockSkew;

        public static FunctionAppRunEntity? Run(string tenantId, string batchId, int index, RunRecord run, DateTime now)
        {
            if (string.IsNullOrEmpty(run.RequestId) || !Triggers.Contains(run.Trigger) || !TimeOk(run.EndedAt, now)) return null;
            return new FunctionAppRunEntity
            {
                Id = $"{batchId}:r{index}",
                TenantId = tenantId,
                RequestId = Cut(run.RequestId, MonitorLimits.MaxIdChars),
                FunctionId = Cut(run.FunctionId, MonitorLimits.MaxIdChars),
                Trigger = run.Trigger,
                Outcome = run.Outcome == "ok" ? "ok" : "error",
                HttpStatus = run.HttpStatus is >= 100 and <= 599 ? run.HttpStatus : null,
                ErrorCode = run.ErrorCode is null ? null : Cut(run.ErrorCode, MonitorLimits.MaxIdChars),
                DurationMs = Math.Clamp(run.DurationMs, 0, MonitorLimits.MaxRunDurationMs),
                ColdStart = run.ColdStart,
                BytesIn = Math.Clamp(run.BytesIn, 0, MonitorLimits.MaxRunBytes),
                BytesOut = Math.Clamp(run.BytesOut, 0, MonitorLimits.MaxRunBytes),
                EndedAt = run.EndedAt.ToUniversalTime(),
                PodName = Cut(run.PodName, MonitorLimits.MaxPodNameChars),
                ReceivedAt = now,
            };
        }

        public static FunctionAppRunLogEntity? Log(string tenantId, string batchId, int index, RunLogRecord log, DateTime now)
        {
            if (string.IsNullOrEmpty(log.RequestId) || !Levels.Contains(log.Level) || !TimeOk(log.At, now)) return null;
            var data = log.Data is { ValueKind: not JsonValueKind.Undefined and not JsonValueKind.Null } element ? element.GetRawText() : null;
            return new FunctionAppRunLogEntity
            {
                Id = $"{batchId}:l{index}",
                TenantId = tenantId,
                RequestId = Cut(log.RequestId, MonitorLimits.MaxIdChars),
                FunctionId = Cut(log.FunctionId, MonitorLimits.MaxIdChars),
                Level = log.Level,
                Message = Cut(log.Message, MonitorLimits.MaxLogMessageChars),
                DataJson = data is null || data.Length <= MonitorLimits.MaxLogDataChars ? data : null,
                At = log.At.ToUniversalTime(),
                Seq = log.Seq,
                PodName = Cut(log.PodName, MonitorLimits.MaxPodNameChars),
                ReceivedAt = now,
            };
        }

        public static FunctionMinuteStatEntity? Minute(string tenantId, MinuteSummary row, DateTime now)
        {
            if (!TimeOk(row.Minute, now)) return null;
            var minute = row.Minute.ToUniversalTime();
            minute = new DateTime(minute.Year, minute.Month, minute.Day, minute.Hour, minute.Minute, 0, DateTimeKind.Utc);
            var functionId = Cut(row.FunctionId, MonitorLimits.MaxIdChars);
            var podName = Cut(row.PodName, MonitorLimits.MaxPodNameChars);
            var histogram = new Dictionary<string, long>(StringComparer.Ordinal);
            for (var i = 0; i < MonitorLimits.HistogramBuckets && i < row.Histogram.Count; i++)
            {
                if (row.Histogram[i] > 0) histogram[i.ToString(CultureInfo.InvariantCulture)] = row.Histogram[i];
            }
            return new FunctionMinuteStatEntity
            {
                Id = $"{tenantId}|{minute.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture)}|{functionId}|{podName}",
                TenantId = tenantId,
                Minute = minute,
                FunctionId = functionId,
                PodName = podName,
                Count = Math.Max(0, row.Count),
                Errors = Math.Max(0, row.Errors),
                ColdStarts = Math.Max(0, row.ColdStarts),
                DurationMsSum = Math.Max(0, row.DurationMsSum),
                DurationMsMax = Math.Clamp(row.DurationMsMax, 0, MonitorLimits.MaxRunDurationMs),
                Histogram = histogram,
                BytesIn = Math.Max(0, row.BytesIn),
                BytesOut = Math.Max(0, row.BytesOut),
                RunsDropped = Math.Max(0, row.RunsDropped),
                LogsDropped = Math.Max(0, row.LogsDropped),
                ReceivedAt = now,
            };
        }

        public static FunctionPodEventEntity? PodEvent(PodEventRecord e, DateTime now)
        {
            if (string.IsNullOrEmpty(e.EventId) || !PodEventKinds.Contains(e.Kind) || !TimeOk(e.At, now)) return null;
            return new FunctionPodEventEntity
            {
                Id = Cut(e.EventId, 256),
                TenantId = e.TenantId,
                Kind = e.Kind,
                Pod = e.Pod is null ? null : Cut(e.Pod, MonitorLimits.MaxPodNameChars),
                Reason = Cut(e.Reason, 256),
                Message = Cut(e.Message, MonitorLimits.MaxEventMessageChars),
                Count = Math.Max(0, e.Count),
                At = e.At.ToUniversalTime(),
                ReceivedAt = now,
            };
        }

        public static FunctionAppAuditEventEntity? Audit(AuditEventRecord e, DateTime now)
        {
            if (string.IsNullOrEmpty(e.EventId) || string.IsNullOrEmpty(e.Type) || !TimeOk(e.At, now)) return null;
            return new FunctionAppAuditEventEntity
            {
                Id = Cut(e.EventId, MonitorLimits.MaxIdChars),
                TenantId = e.TenantId,
                Type = Cut(e.Type, 64),
                At = e.At.ToUniversalTime(),
                Actor = e.Actor is null ? null : Cut(e.Actor, 256),
                DeployId = e.DeployId is null ? null : Cut(e.DeployId, MonitorLimits.MaxIdChars),
                Source = "service",
                Details = e.Details.Take(50).ToDictionary(d => Cut(d.Key, 64), d => Cut(DetailText(d.Value), 512), StringComparer.Ordinal),
                ReceivedAt = now,
            };
        }

        public static FunctionAppBuildEntity Build(BuildRecord b, DateTime now) => new()
        {
            Id = Cut(b.BuildId, MonitorLimits.MaxIdChars),
            TenantId = b.TenantId,
            DeployId = Cut(b.DeployId, MonitorLimits.MaxIdChars),
            CommitId = b.CommitId,
            Status = Cut(b.Status, 32),
            Stage = b.Stage,
            Hash = b.Hash,
            ImageDigest = b.ImageDigest,
            DurationsMs = b.DurationsMs.Take(20).ToDictionary(d => Cut(d.Key, 32), d => d.Value, StringComparer.Ordinal),
            ErrorCount = Math.Max(0, b.ErrorCount),
            WarningCount = Math.Max(0, b.WarningCount),
            Codes = [.. b.Codes.Take(50).Select(c => Cut(c, 64))],
            StartedAt = b.StartedAt.ToUniversalTime(),
            FinishedAt = b.FinishedAt.ToUniversalTime(),
            ReceivedAt = now,
        };

        private static string DetailText(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : value.GetRawText();
    }
}
