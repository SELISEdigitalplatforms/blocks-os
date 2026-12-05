using System.Text.Json;
using Blocks.Genesis;

namespace Functions.DomainService.TenantApp.Actions
{
    /// <summary>
    /// Who sent an Action, for the inbox item's <c>sender</c> field (blocks-functions contracts inbox.ts
    /// <c>ActionSender</c>): the identity facts of the message's Blocks context, never a token. Old functions read it as
    /// <c>ctx.context</c> of an event run. A context that does not fit the pod's limits is left out (the pod would refuse
    /// the whole item as poison), so the run goes on without a sender.
    /// </summary>
    public static class ActionSenderJson
    {
        /// <summary>The pod's limits (inbox.ts INBOX_LIMITS: maxSenderBytes, maxSenderTextChars, maxSenderListItems).</summary>
        public const int MaxBytes = 16 * 1024;
        public const int MaxTextChars = 256;
        public const int MaxListItems = 200;

        private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

        private sealed record Sender(string TenantId, string UserId, string OrganizationId, string[] Roles, string[] Permissions,
            string Email, bool IsAuthenticated, bool Impersonated, string ApplicationDomain);

        /// <summary>The sender JSON of <paramref name="context"/>, or null without a context or when it does not fit.</summary>
        public static string? Of(BlocksContext? context)
        {
            if (context is null) return null;
            var sender = new Sender(context.TenantId ?? string.Empty, context.UserId ?? string.Empty, context.OrganizationId ?? string.Empty,
                [.. context.Roles ?? []], [.. context.Permissions ?? []], context.Email ?? string.Empty,
                context.IsAuthenticated, context.Impersonated, context.ApplicationDomain ?? string.Empty);
            if (!Fits(sender)) return null;
            var json = JsonSerializer.Serialize(sender, Options);
            return System.Text.Encoding.UTF8.GetByteCount(json) <= MaxBytes ? json : null;
        }

        private static bool Fits(Sender sender)
        {
            string[] texts = [sender.TenantId, sender.UserId, sender.OrganizationId, sender.Email, sender.ApplicationDomain];
            return texts.All(t => t.Length <= MaxTextChars)
                && sender.Roles.Length <= MaxListItems && sender.Permissions.Length <= MaxListItems
                && sender.Roles.Concat(sender.Permissions).All(t => t is not null && t.Length <= MaxTextChars);
        }
    }
}
