using Blocks.Genesis;
using Microsoft.Extensions.Logging;

namespace Functions.DomainService.TenantApp.Actions
{
    /// <summary>
    /// The user an Action's function runs act for, the way a Genesis consumer passes its user on: on the consumer's own
    /// flow <see cref="IDelegationGrantFactory.CreateForSendAsync"/> makes a new grant for each inbox item (a user grant
    /// chained from the grant the Action message carried, with its version material, or a client grant for a
    /// <c>client_credentials</c> sender). No caller on the message: no grant (Genesis logs it). The pod reads who the item
    /// acts for from the grant record only. A grant whose item was not written (duplicate, full inbox, failure) is removed
    /// at once.
    /// </summary>
    public sealed class ActionRouterDelegation(IDelegationGrantFactory grants, IDelegationGrantStore store, ILogger<ActionRouterDelegation> logger)
    {
        /// <summary>The item with a grant of its own when there is a caller to act for; otherwise unchanged.</summary>
        public async Task<InboxItem> WithUserAsync(InboxItem item)
        {
            ArgumentNullException.ThrowIfNull(item);
            var grant = await grants.CreateForSendAsync();
            return string.IsNullOrWhiteSpace(grant) ? item : item with { Grant = grant };
        }

        /// <summary>Removes the grant of an item that was not written (best effort: the grant's TTL also ends it).</summary>
        public async Task ReleaseAsync(InboxItem item)
        {
            ArgumentNullException.ThrowIfNull(item);
            if (item.Grant is null) return;
            try
            {
                await store.DeleteAsync(item.Grant);
            }
            catch (Exception ex)
            {
                // The grant id is never logged.
                logger.LogWarning(ex, "The grant of an unwritten inbox item was not removed; its TTL ends it");
            }
        }
    }
}
