using Blocks.Genesis;
using Microsoft.Extensions.Logging;

namespace Blocks.Billing;

/// <summary>
/// Tells billing about AI use, so that the plan's AI credits (<see cref="BillingOperations.AiUse"/>) count down: one credit per
/// AI call that answered. It never throws and never takes longer than its timeout: a report billing does not take is logged and lost.
/// </summary>
public interface IBillingUsageReporter
{
    /// <summary>Reports <paramref name="calls"/> AI calls of the environment <paramref name="tenantId"/>; nothing when it is 0 or billing is off.</summary>
    Task ReportAiUseAsync(string? tenantId, int calls, string source);
}

/// <summary>What the reporter sends billing's meter: the project, the environment, the credits and where they were spent.</summary>
/// <param name="EventId">Unique per report, so that billing never counts one twice.</param>
public sealed record BillingAiUsage(string EventId, string TenantGroupId, string TenantId, int Credits, string Source);

/// <summary><see cref="IBillingUsageReporter"/> over the host's <see cref="IBillingGuardBackend"/>.</summary>
public sealed partial class BillingUsageReporter(
    ILogger<BillingUsageReporter> logger, IBillingGuardBackend? backend = null, ITenants? tenants = null) : IBillingUsageReporter
{
    internal TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(5);

    public async Task ReportAiUseAsync(string? tenantId, int calls, string source)
    {
        if (backend is null || calls <= 0) return;
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            LogNotReported(logger, calls, "(none)", "no environment named");
            return;
        }

        try
        {
            var groupId = tenants?.GetTenantByID(tenantId)?.TenantGroupId;
            if (string.IsNullOrWhiteSpace(groupId))
            {
                LogNotReported(logger, calls, tenantId, "the environment belongs to no project");
                return;
            }

            using var timeout = new CancellationTokenSource(Timeout);
            var failure = await backend.ReportAiUseAsync(
                new BillingAiUsage($"os-ai-{Guid.NewGuid():N}", groupId, tenantId, calls, source), timeout.Token).WaitAsync(Timeout).ConfigureAwait(false);
            if (failure is not null) LogNotReported(logger, calls, tenantId, failure);
        }
#pragma warning disable CA1031 // The AI call is done: billing must not turn it into an error.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(logger, ex, calls, tenantId);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Calls} AI call(s) of environment {TenantId} were not reported to billing: {Reason}.")]
    private static partial void LogNotReported(ILogger logger, int calls, string tenantId, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Calls} AI call(s) of environment {TenantId} were not reported to billing (failed).")]
    private static partial void LogFailed(ILogger logger, Exception exception, int calls, string tenantId);
}
