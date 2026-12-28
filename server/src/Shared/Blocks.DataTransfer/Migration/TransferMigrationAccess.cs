using Blocks.Genesis;

namespace Blocks.DataTransfer.Migration;

/// <summary>
/// A migration reads everything in one environment and writes everything in the other, so its user needs full access
/// (owner, or <c>*</c>) in both, read fresh. Required whatever the member access check mode is.
/// </summary>
public static class TransferMigrationAccess
{
    public static async Task<bool> HasFullAccessAsync(
        IMemberAccess memberAccess, string userId, string sourceTenantId, string targetTenantId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(memberAccess);
        foreach (var tenantId in new[] { sourceTenantId, targetTenantId })
        {
            var access = await memberAccess.GetAsync(tenantId, userId, fresh: true, ct).ConfigureAwait(false);
            if (!access.IsFull) return false;
        }

        return true;
    }
}
