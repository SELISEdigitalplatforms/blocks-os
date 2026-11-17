using System.Collections.Concurrent;
using Blocks.Genesis;
using Blocks.Secrets;

namespace Blocks.TestSupport;

/// <summary>In-memory secret service. Records every call in the shared log.</summary>
public sealed class FakeSecrets : ISecretService
{
    private readonly List<string> _calls;
    private int _next;
    public FakeSecrets(List<string> calls) => _calls = calls;
    public ConcurrentDictionary<string, (string Status, string? Value)> Items { get; } = new();
    public List<SetSecretRequest> SetRequests { get; } = new();
    public List<string> Deleted { get; } = new();
    public List<string> SetTenants { get; } = new();
    public List<string> GetValueTenants { get; } = new();
    public List<string> DeleteTenants { get; } = new();
    public Exception? RotateThrows { get; set; }
    public Exception? GetThrows { get; set; }
    public Exception? GetValueThrows { get; set; }
    public Exception? DeleteThrows { get; set; }
    /// <summary>Runs inside SetAsync, after the secret exists: lets a test act between the secret and the write that follows.</summary>
    public Action? AfterSet { get; set; }

    public string Add(string value, string status = SecretStatuses.Active)
    {
        var id = "s" + Interlocked.Increment(ref _next);
        Items[id] = (status, value);
        return id;
    }

    public Task<string> SetAsync(SetSecretRequest request, CancellationToken cancellationToken = default)
    {
        _calls.Add("secret.Set");
        SetRequests.Add(request);
        SetTenants.Add(BlocksContext.GetContext()?.TenantId ?? "");
        var id = Add(request.Value);
        AfterSet?.Invoke();
        return Task.FromResult(id);
    }

    public Task<SecretResult?> GetAsync(string secretId, CancellationToken cancellationToken = default)
    {
        _calls.Add("secret.Get");
        if (GetThrows != null) throw GetThrows;
        return Task.FromResult(Items.TryGetValue(secretId, out var s)
            ? new SecretResult { SecretId = secretId, Status = s.Status, Type = SecretTypes.Service }
            : null);
    }

    public Task<string> GetValueAsync(string secretId, CancellationToken cancellationToken = default)
    {
        _calls.Add("secret.GetValue");
        GetValueTenants.Add(BlocksContext.GetContext()?.TenantId ?? "");
        if (GetValueThrows != null) throw GetValueThrows;
        if (!Items.TryGetValue(secretId, out var s)) throw new SecretNotFoundException(secretId);
        if (s.Status != SecretStatuses.Active) throw new SecretStateException(s.Status, "read value");
        return Task.FromResult(s.Value ?? "");
    }

    public Task RotateAsync(string secretId, RotateSecretRequest request, CancellationToken cancellationToken = default)
    {
        _calls.Add("secret.Rotate");
        if (RotateThrows != null) throw RotateThrows;
        Items[secretId] = (Items[secretId].Status, request.Value);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string secretId, CancellationToken cancellationToken = default)
    {
        _calls.Add("secret.Delete");
        DeleteTenants.Add(BlocksContext.GetContext()?.TenantId ?? "");
        if (DeleteThrows != null) throw DeleteThrows;
        Deleted.Add(secretId);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyDictionary<string, string>> SetManyAsync(IReadOnlyCollection<SetSecretRequest> requests, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<SecretListResult> FindAsync(SecretFilter filter, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<IReadOnlyList<SecretTagEntry>> GetTagsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<IReadOnlyDictionary<string, string>> GetValuesAsync(IReadOnlyCollection<string> secretIds, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task UpdateAsync(string secretId, UpdateSecretRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task LockAsync(string secretId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task UnlockAsync(string secretId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task RestoreAsync(string secretId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task PurgeAsync(string secretId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task UpdateAccessAsync(string secretId, SecretAccess access, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<SecretAuditListResult> GetAuditLogsAsync(SecretAuditFilter filter, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
