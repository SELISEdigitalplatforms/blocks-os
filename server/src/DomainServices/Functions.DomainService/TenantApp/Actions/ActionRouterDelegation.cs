using Blocks.Genesis;
using Microsoft.Extensions.Logging;

namespace Functions.DomainService.TenantApp.Actions
{
    /// <summary>
    /// The user an Action's function runs act for, the way a Genesis consumer passes its user on: on the consumer's own
    /// flow <see cref="IDelegationGrantFactory.CreateForSendAsync"/> chains the grant the Action message carried (same
    /// user and organization, version material from the held grant), one grant per inbox item, and the sender context is
    /// signed with it so the pod can trust it. No user on the message, no key, or no grant: the item goes without one.
    /// A grant whose item was not written (duplicate, full inbox, failure) is removed at once.
    /// </summary>
    public sealed class ActionRouterDelegation(IDelegationGrantFactory grants, IDelegationGrantStore store, IFunctionSenderSigner signer, ILogger<ActionRouterDelegation> logger)
    {
        /// <summary>The item with a grant and a signed sender when there is a user to act for; otherwise unchanged.</summary>
        public async Task<InboxItem> WithUserAsync(string tenantId, InboxItem item)
        {
            ArgumentNullException.ThrowIfNull(item);
            if (!signer.Enabled || item.Sender is null) return item;
            var grant = await grants.CreateForSendAsync();
            if (string.IsNullOrWhiteSpace(grant)) return item;
            return item with { Grant = grant, SenderSig = signer.SignSender(tenantId, grant, item.Sender) };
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
