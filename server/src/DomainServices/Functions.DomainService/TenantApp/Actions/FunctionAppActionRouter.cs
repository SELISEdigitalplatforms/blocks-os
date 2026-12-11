using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Blocks.Genesis;
using Functions.DomainService.TenantApp.Tenants;
using Functions.DomainService.TenantApp.Workspace;
using Microsoft.Extensions.Logging;
using Workflow.DomainService.Actions;

namespace Functions.DomainService.TenantApp.Actions
{
    /// <summary>Item types of the inbox contract (inbox.ts).</summary>
    public static class InboxItemTypes
    {
        public const string Action = "action";
        public const string Schedule = "schedule";
    }

    /// <summary>
    /// One inbox item (contract inbox.ts; every stream field is text). <paramref name="Type"/> defaults to an action.
    /// <paramref name="Sender"/>: who sent an Action (<see cref="ActionSenderJson"/>), else null. <paramref name="Grant"/> and
    /// <paramref name="SenderSig"/>: the delegation grant of that sender for this item and the signature of the sender with
    /// it (<see cref="IFunctionSenderSigner"/>); the run acts for the sender only with both.
    /// </summary>
    public sealed record InboxItem(string FunctionId, string Payload, string IdempotencyKey, string RequestId, string Type = InboxItemTypes.Action, string? Sender = null,
        string? Grant = null, string? SenderSig = null);

    /// <summary>
    /// An Action goes to the tenant inbox: one item per subscribed function of the live commit. Nothing deployed =
    /// dropped (logged). Each item is delivered on its own (<see cref="IActionInboxDelivery"/>): one that fails does not
    /// stop the others.
    /// </summary>
    public interface IFunctionAppActionRouter
    {
        Task RouteAsync(string tenantId, BlocksAction action, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionAppActionRouter"/>
    public sealed partial class FunctionAppActionRouter : IFunctionAppActionRouter
    {
        private const int MaxCachedCommits = 500;
        private readonly IFunctionAppTenantRepository _tenants;
        private readonly IWorkspaceCommitRepository _commits;
        private readonly IWorkspaceBlobRepository _blobs;
        private readonly IActionInboxDelivery _inbox;
        private readonly ActionRouterDelegation _delegation;
        private readonly ILogger<FunctionAppActionRouter> _logger;
        // A commit never changes, so its subscriptions are cached by commit id.
        private readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>> _subscriptions = new(StringComparer.Ordinal);

        public FunctionAppActionRouter(IFunctionAppTenantRepository tenants, IWorkspaceCommitRepository commits,
            IWorkspaceBlobRepository blobs, IActionInboxDelivery inbox, ActionRouterDelegation delegation, ILogger<FunctionAppActionRouter> logger)
        {
            _tenants = tenants;
            _commits = commits;
            _blobs = blobs;
            _inbox = inbox;
            _delegation = delegation;
            _logger = logger;
        }

        [GeneratedRegex("^[\\w.:-]{1,128}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex KeyPattern();

        public async Task RouteAsync(string tenantId, BlocksAction action, CancellationToken cancellationToken = default)
        {
            var tenant = await _tenants.GetAsync(tenantId, cancellationToken);
            if (string.IsNullOrEmpty(tenant?.DeployedCommitId))
            {
                _logger.LogInformation("Action {EventId} for tenant {TenantId}: nothing deployed on the function app yet; dropped", action.Id, tenantId);
                return;
            }

            var subscribers = await SubscribersAsync(tenantId, tenant.DeployedCommitId, cancellationToken);
            var functions = subscribers.TryGetValue(action.Action, out var list) ? list : [];
            var payload = ActionTriggerData.ToJson(action);
            var eventKey = Hash(action.Id);
            // The message's Blocks context (Genesis rebuilt it from the message) is the sender.
            var sender = ActionSenderJson.Of(BlocksContext.GetContext());
            var written = 0;
            foreach (var functionId in functions)
            {
                var item = await _delegation.WithUserAsync(tenantId,
                    new InboxItem(functionId, payload, $"action.{eventKey}.{functionId}", RequestIdOf(action.Id, eventKey), Sender: sender));
                if (await _inbox.DeliverAsync(tenantId, item, cancellationToken) == InboxDeliveryResult.Written) written++;
                else await _delegation.ReleaseAsync(item);
            }
            _logger.LogInformation("Action {Action} ({EventId}) put in the inbox of tenant {TenantId} for {Written} of {Count} functions",
                action.Action, action.Id, tenantId, written, functions.Count);
        }

        /// <summary>Action name → functions with the action trigger that list it, from the settings files of the commit.</summary>
        private async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> SubscribersAsync(string tenantId, string commitId, CancellationToken cancellationToken)
        {
            var key = tenantId + ":" + commitId;
            if (_subscriptions.TryGetValue(key, out var cached)) return cached;

            var commit = await _commits.GetAsync(tenantId, commitId, cancellationToken)
                ?? throw new InvalidOperationException("The deployed commit is missing.");
            var functionIds = commit.Files.Select(f => WorkspacePathRules.FunctionIdOf(f.Path)).Where(id => id is not null).Select(id => id!).ToHashSet(StringComparer.Ordinal);
            var settings = commit.Files
                .Where(f => f.Path.StartsWith(WorkspacePathRules.FunctionSettingsFolder, StringComparison.Ordinal))
                .Select(f => (Id: Path.GetFileNameWithoutExtension(f.Path), f.Hash))
                .Where(s => functionIds.Contains(s.Id))
                .ToList();
            var contents = await _blobs.GetManyAsync(tenantId, settings.Select(s => s.Hash), cancellationToken);

            var map = settings
                .Select(s => (s.Id, Content: contents.GetValueOrDefault(s.Hash)))
                .SelectMany(s => WorkspaceSettings.ActionsOf(s.Content).Select(action => (Action: action, FunctionId: s.Id)))
                .GroupBy(p => p.Action, StringComparer.Ordinal)
                .ToDictionary(
                    g => g.Key,
                    g => (IReadOnlyList<string>)[.. g.Select(p => p.FunctionId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
                    StringComparer.Ordinal);
            if (_subscriptions.Count >= MaxCachedCommits) _subscriptions.Clear();
            _subscriptions[key] = map;
            return map;
        }

        private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text ?? string.Empty)))[..32].ToLowerInvariant();

        private static string RequestIdOf(string eventId, string eventKey)
        {
            try
            {
                return !string.IsNullOrEmpty(eventId) && KeyPattern().IsMatch(eventId) ? eventId : "action." + eventKey;
            }
            catch (RegexMatchTimeoutException)
            {
                return "action." + eventKey;
            }
        }
    }
}
