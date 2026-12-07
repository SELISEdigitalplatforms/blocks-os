using Blocks.Genesis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Blocks.DataTransfer.Jobs;

/// <summary>
/// The daily cleanup (D17, D19): expires exports past <c>ExpiresAt</c> and deletes their files, and removes import rows
/// older than 7 days. 5 minutes after start, then every 24 h; no lock, every step is idempotent. One tenant at a time,
/// each in a no-user context; one tenant's failure does not stop the others.
/// </summary>
public sealed partial class DataTransferRetentionService(
    IServiceScopeFactory scopeFactory,
    ITenants tenants,
    TimeProvider time,
    ILogger<DataTransferRetentionService> logger) : BackgroundService
{
    internal static readonly TimeSpan FirstRunDelay = TimeSpan.FromMinutes(5);
    internal static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(FirstRunDelay, time, stoppingToken).ConfigureAwait(false);
            while (!stoppingToken.IsCancellationRequested)
            {
                await RunOnceAsync(stoppingToken).ConfigureAwait(false);
                await Task.Delay(Interval, time, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host stopping.
        }
    }

    internal async Task RunOnceAsync(CancellationToken ct)
    {
        foreach (var tenantId in tenants.GetTenantDatabaseConnectionStrings().Keys)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await RunTenantAsync(tenantId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                LogTenantFailed(logger, tenantId, ex.GetType().Name);
            }
        }
    }

    /// <summary>Its own async method, so the context set here is undone when it returns.</summary>
    internal async Task RunTenantAsync(string tenantId, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        BlocksContext.SetContext(NoUserContext(tenantId, now));
        var scope = scopeFactory.CreateAsyncScope();
        await using var scopeDisposal = scope.ConfigureAwait(false);
        var store = scope.ServiceProvider.GetRequiredService<IDataTransferJobStore>();
        var files = scope.ServiceProvider.GetRequiredService<ITransferFileStore>();

        int expired = 0, deleted = 0, kept = 0;
        foreach (var job in await store.GetExportsToExpireAsync(now, ct).ConfigureAwait(false))
        {
            job.Status = TransferStatuses.Expired;
            job.ExpiredAt ??= now;
            if (job.FileId is { } fileId)
            {
                bool gone;
                try
                {
                    gone = await files.DeleteAsync(fileId).ConfigureAwait(false);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    LogDeleteFailed(logger, tenantId, job.JobId, ex.GetType().Name);
                    gone = false;
                }

                if (gone)
                {
                    job.FileId = null;
                    deleted++;
                }
                else
                {
                    kept++;
                }
            }

            await store.SaveAsync(job, ct).ConfigureAwait(false);
            expired++;
        }

        var removed = await store.DeleteImportsCreatedBeforeAsync(now - DataTransferJobService.Retention, ct).ConfigureAwait(false);
        LogTenantDone(logger, tenantId, expired, deleted, kept, removed);
    }

    private static BlocksContext NoUserContext(string tenantId, DateTime now) => BlocksContext.Create(
        tenantId: tenantId,
        roles: [],
        userId: string.Empty,
        isAuthenticated: false,
        requestUri: string.Empty,
        organizationId: string.Empty,
        expireOn: now.AddHours(1),
        email: string.Empty,
        permissions: [],
        userName: string.Empty,
        phoneNumber: string.Empty,
        displayName: string.Empty,
        oauthToken: string.Empty,
        originalTenantId: tenantId,
        applicationDomain: string.Empty,
        impersonated: false,
        impersonationSessionId: string.Empty);

    [LoggerMessage(Level = LogLevel.Information, Message = "Data transfer cleanup, tenant {TenantId}: {Expired} exports expired, {Deleted} files deleted, {Kept} files kept for retry, {Removed} imports removed.")]
    private static partial void LogTenantDone(ILogger logger, string tenantId, int expired, int deleted, int kept, long removed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Data transfer cleanup, tenant {TenantId}: the file of job {JobId} was not deleted ({ExceptionType}).")]
    private static partial void LogDeleteFailed(ILogger logger, string tenantId, string jobId, string exceptionType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Data transfer cleanup, tenant {TenantId} failed ({ExceptionType}).")]
    private static partial void LogTenantFailed(ILogger logger, string tenantId, string exceptionType);
}
