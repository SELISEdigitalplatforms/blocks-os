using Microsoft.Extensions.Logging;

namespace Functions.DomainService.TenantApp.Monitor
{
    /// <summary>Shape rules of a batch. A refusal is a 400: the sender drops the batch and never sends it again.</summary>
    internal static class MonitorBatchRules
    {
        public static void CheckTenantBatch(TenantMonitorBatch? batch)
        {
            if (batch is null) throw FunctionAppException.BadRequest("The batch is missing.");
            CheckBatchId(batch.BatchId);
            if (batch.Runs.Count > MonitorLimits.MaxBatchItems || batch.Logs.Count > MonitorLimits.MaxBatchItems || batch.Minutes.Count > MonitorLimits.MaxBatchItems)
                throw new FunctionAppException(413, FunctionAppCodes.TooLarge, $"A batch holds at most {MonitorLimits.MaxBatchItems} items per list.");
        }

        public static void CheckServiceBatch(ServiceMonitorBatch? batch)
        {
            if (batch is null) throw FunctionAppException.BadRequest("The batch is missing.");
            CheckBatchId(batch.BatchId);
            if (batch.PodEvents.Count + batch.AuditEvents.Count + batch.Builds.Count > MonitorLimits.MaxServiceBatchItems)
                throw new FunctionAppException(413, FunctionAppCodes.TooLarge, $"A service batch holds at most {MonitorLimits.MaxServiceBatchItems} items.");
        }

        private static void CheckBatchId(string? batchId)
        {
            if (string.IsNullOrEmpty(batchId) || batchId.Length > 64 || !Guid.TryParse(batchId, out _))
                throw FunctionAppException.BadRequest("batchId must be a UUID.");
        }

        /// <summary>The sender and OS must agree on retention; a difference is logged (OS keeps its own TTL indexes).</summary>
        public static void WarnOnRetentionMismatch(MonitorRetention? retention, ILogger logger)
        {
            if (retention is null) return;
            var same = retention.RunDays == (int)FunctionAppConstants.RunRetention.TotalDays
                && retention.RunLogDays == (int)FunctionAppConstants.RunLogRetention.TotalDays
                && retention.MinuteSummaryDays == (int)FunctionAppConstants.MinuteStatsRetention.TotalDays
                && retention.PodEventDays == (int)FunctionAppConstants.PodEventRetention.TotalDays
                && retention.BuildDays == (int)FunctionAppConstants.BuildRetention.TotalDays
                && retention.AuditEventDays == (int)FunctionAppConstants.AuditRetention.TotalDays;
            if (!same)
            {
                logger.LogWarning("Function app monitor retention differs from OS (runs {Runs}, logs {Logs}, minutes {Minutes}, pod events {Events}, builds {Builds}, audit {Audit} days)",
                    retention.RunDays, retention.RunLogDays, retention.MinuteSummaryDays, retention.PodEventDays, retention.BuildDays, retention.AuditEventDays);
            }
        }
    }
}
