using Blocks.Genesis;
using Microsoft.Extensions.Logging;

namespace Blocks.Billing;

/// <summary>
/// <see cref="IBillingGuardClient"/> over the host's <see cref="IBillingGuardBackend"/> (the billing driver). Fail open: no
/// backend (billing not configured; logged once), a backend failure, an exception or no answer within <see cref="Timeout"/>
/// (2 s) all proceed with one warning naming the operation, the project and the reason. Only billing's denial denies.
/// </summary>
public sealed partial class BillingGuardClient : IBillingGuardClient
{
    /// <summary>The longest a guarded operation waits for billing.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(2);

    private readonly IBillingGuardBackend? _backend;
    private readonly ITenants? _tenants;
    private readonly ILogger<BillingGuardClient> _logger;
    private int _notConfiguredLogged;

    public BillingGuardClient(ILogger<BillingGuardClient> logger, IBillingGuardBackend? backend = null, ITenants? tenants = null)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
        _backend = backend;
        _tenants = tenants;
    }

    /// <summary>How long billing may take; tests shorten it.</summary>
    internal TimeSpan Timeout { get; set; } = DefaultTimeout;

    public async Task<GuardOutcome> CheckAsync(
        string tenantGroupId,
        string operation,
        decimal quantity = 1,
        decimal? current = null,
        string? scopeId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        if (string.IsNullOrWhiteSpace(tenantGroupId))
        {
            LogProceeded(_logger, operation, "(none)", "no project named");
            return GuardOutcome.Proceed;
        }

        if (_backend is null)
        {
            if (Interlocked.Exchange(ref _notConfiguredLogged, 1) == 0)
            {
                LogNotConfigured(_logger, operation, tenantGroupId);
            }

            return GuardOutcome.Proceed;
        }

        var request = new BillingGuardRequest(tenantGroupId.Trim(), operation, quantity, current, string.IsNullOrWhiteSpace(scopeId) ? null : scopeId.Trim());
        return await AskAsync(token => _backend.CheckAsync(request, token), operation, tenantGroupId, cancellationToken).ConfigureAwait(false);
    }

    public Task<GuardOutcome> CheckNewProjectAsync(string operation, decimal quantity = 1, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        return _backend is null
            ? Task.FromResult(GuardOutcome.Proceed)
            : AskAsync(token => _backend.CheckNewProjectAsync(operation, quantity, token), operation, "(new)", cancellationToken);
    }

    /// <summary>One call to billing under the timeout; anything but an answer proceeds, logged.</summary>
    private async Task<GuardOutcome> AskAsync(
        Func<CancellationToken, Task<BillingGuardAnswer>> ask, string operation, string tenantGroupId, CancellationToken cancellationToken)
    {
        BillingGuardAnswer answer;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Timeout);
            // WaitAsync too: a backend that ignores its token still cannot hold the operation past the timeout.
            answer = await ask(timeout.Token).WaitAsync(Timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            LogProceeded(_logger, operation, tenantGroupId, $"no answer within {Timeout.TotalSeconds:0.#} s");
            return GuardOutcome.Proceed;
        }
#pragma warning disable CA1031 // Fail open: billing must never break a guarded operation; the failure is logged and it proceeds.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(_logger, ex, operation, tenantGroupId);
            return GuardOutcome.Proceed;
        }

        if (answer?.Decision is not { } decision)
        {
            LogProceeded(_logger, operation, tenantGroupId, answer?.Failure ?? "no decision");
            return GuardOutcome.Proceed;
        }

        return decision.Allowed ? GuardOutcome.Allow(decision) : GuardOutcome.Deny(decision);
    }

    public Task<GuardOutcome> CheckTenantAsync(
        string tenantId,
        string operation,
        decimal quantity = 1,
        decimal? current = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            LogProceeded(_logger, operation, "(none)", "no environment named");
            return Task.FromResult(GuardOutcome.Proceed);
        }

        string? groupId;
        try
        {
            groupId = _tenants?.GetTenantByID(tenantId)?.TenantGroupId;
        }
#pragma warning disable CA1031 // Fail open: a tenant lookup failure is logged and the operation proceeds.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(_logger, ex, operation, tenantId);
            return Task.FromResult(GuardOutcome.Proceed);
        }

        if (string.IsNullOrWhiteSpace(groupId))
        {
            LogProceeded(_logger, operation, tenantId, "the environment belongs to no project");
            return Task.FromResult(GuardOutcome.Proceed);
        }

        return CheckAsync(groupId, operation, quantity, current, tenantId, cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Billing is not configured on this host: {Operation} for project {TenantGroupId} proceeds unchecked (logged once).")]
    private static partial void LogNotConfigured(ILogger logger, string operation, string tenantGroupId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Billing could not check {Operation} for project {TenantGroupId} ({Reason}); it proceeds.")]
    private static partial void LogProceeded(ILogger logger, string operation, string tenantGroupId, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Billing could not check {Operation} for project {TenantGroupId} (failed); it proceeds.")]
    private static partial void LogFailed(ILogger logger, Exception exception, string operation, string tenantGroupId);
}
