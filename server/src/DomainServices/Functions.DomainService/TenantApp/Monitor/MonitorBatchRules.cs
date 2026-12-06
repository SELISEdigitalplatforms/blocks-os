using Functions.DomainService.TenantApp.Events;
using Functions.DomainService.TenantApp.Logins;

namespace Functions.DomainService.TenantApp.Monitor
{
    /// <summary>Shape rules of a service monitor message. A refusal is a 400/413: the message is never accepted later, so it is dropped.</summary>
    internal static class MonitorBatchRules
    {
        public static void CheckTenantMinutes(FunctionTenantMinutes? message)
        {
            if (message is null) throw FunctionAppException.BadRequest("The message is missing.");
            CheckBatchId(message.BatchId);
            FunctionAppTenantIds.Require(message.TenantId);
            if (message.Minutes.Count > MonitorLimits.MaxBatchItems)
                throw new FunctionAppException(413, FunctionAppCodes.TooLarge, $"A message holds at most {MonitorLimits.MaxBatchItems} minute rows.");
        }

        public static void CheckServiceBatch(FunctionServiceMonitor? batch)
        {
            if (batch is null) throw FunctionAppException.BadRequest("The message is missing.");
            CheckBatchId(batch.BatchId);
            if (batch.PodEvents.Count + batch.AuditEvents.Count + batch.Builds.Count > MonitorLimits.MaxServiceBatchItems)
                throw new FunctionAppException(413, FunctionAppCodes.TooLarge, $"A service message holds at most {MonitorLimits.MaxServiceBatchItems} items.");
        }

        private static void CheckBatchId(string? batchId)
        {
            // A batch the service split carries the part number after the id ("<uuid>:1"); de-dup is by the full id.
            var parts = (batchId ?? string.Empty).Split(':');
            var partOk = parts.Length == 1 || (parts.Length == 2 && parts[1].Length is > 0 and <= 4 && parts[1].All(char.IsAsciiDigit));
            if (string.IsNullOrEmpty(batchId) || batchId.Length > 64 || !partOk || !Guid.TryParse(parts[0], out _))
                throw FunctionAppException.BadRequest("batchId must be a UUID, with an optional :part number.");
        }
    }
}
