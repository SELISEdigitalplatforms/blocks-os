using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Blocks.Genesis;
using Functions.DomainService.TenantApp.RunGrants;
using Functions.DomainService.TenantApp.Tenants;
using Functions.DomainService.TenantApp.Workspace;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;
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
    /// <paramref name="Sender"/>: who sent an Action (<see cref="ActionSenderJson"/>), else null.
    /// </summary>
    public sealed record InboxItem(string FunctionId, string Payload, string IdempotencyKey, string RequestId, string Type = InboxItemTypes.Action, string? Sender = null);

    /// <summary>Writes Actions to the tenant inbox stream <c>fn:{t}:in</c> (the pods read it with group fn-workers).</summary>
    public interface ITenantInboxWriter
    {
        Task WriteAsync(string tenantId, InboxItem item, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// An Action goes to the tenant inbox: one item per subscribed function of the live commit. Nothing deployed =
    /// dropped (logged). Functions with <c>actionGrantAttempts</c> get a run grant of the sender first (when run grants
    /// are on), so their run can get a fresh token of the sender (<see cref="IActionRunGrantService"/>).
    /// </summary>
    public interface IFunctionAppActionRouter
    {
        Task RouteAsync(string tenantId, BlocksAction action, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="ITenantInboxWriter"/>
    public sealed class TenantInboxWriter(ITenantRedis redis, TimeProvider? clock = null) : ITenantInboxWriter
    {
        private readonly TimeProvider _clock = clock ?? TimeProvider.System;

        public Task WriteAsync(string tenantId, InboxItem item, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(item);
            List<NameValueEntry> fields =
            [
                new("type", item.Type),
                new("functionId", item.FunctionId),
                new("payload", item.Payload),
                new("attempt", "0"),
                new("enqueuedAt", _clock.GetUtcNow().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)),
                new("idempotencyKey", item.IdempotencyKey),
                new("requestId", item.RequestId),
            ];
            if (item.Sender is not null) fields.Add(new("sender", item.Sender));
            return redis.Database().StreamAddAsync(FunctionAppConstants.InboxStream(tenantId), [.. fields]);
        }
    }

    /// <inheritdoc cref="IFunctionAppActionRouter"/>
    public sealed partial class FunctionAppActionRouter : IFunctionAppActionRouter
    {
        private const int MaxCachedCommits = 500;
        private readonly IFunctionAppTenantRepository _tenants;
        private readonly IWorkspaceCommitRepository _commits;
        private readonly IWorkspaceBlobRepository _blobs;
        private readonly ITenantInboxWriter _inbox;
        private readonly IActionRunGrantService _grants;
        private readonly ILogger<FunctionAppActionRouter> _logger;
        // A commit never changes, so its subscriptions are cached by commit id.
        private readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<ActionGrantTarget>>> _subscriptions = new(StringComparer.Ordinal);

        public FunctionAppActionRouter(IFunctionAppTenantRepository tenants, IWorkspaceCommitRepository commits,
            IWorkspaceBlobRepository blobs, ITenantInboxWriter inbox, IActionRunGrantService grants, ILogger<FunctionAppActionRouter> logger)
        {
            _tenants = tenants;
            _commits = commits;
            _blobs = blobs;
            _inbox = inbox;
            _grants = grants;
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
            var context = BlocksContext.GetContext();
            var sender = ActionSenderJson.Of(context);
            // Before the items: a run reads its grant on attempt 1. The id goes to OS only, never into an item.
            var grantTargets = functions.Where(f => f.MaxAttempts > 0).ToList();
            if (grantTargets.Count > 0)
            {
                await _grants.HoldAsync(tenantId, action.Id, grantTargets, new ActionGrantSender(context, DelegatedTokenContext.Current), cancellationToken);
            }
            foreach (var functionId in functions.Select(f => f.FunctionId))
            {
                await _inbox.WriteAsync(tenantId, new InboxItem(functionId, payload, $"action.{eventKey}.{functionId}", RequestIdOf(action.Id, eventKey), Sender: sender), cancellationToken);
            }
            _logger.LogInformation("Action {Action} ({EventId}) put in the inbox of tenant {TenantId} for {Count} functions", action.Action, action.Id, tenantId, functions.Count);
        }

        /// <summary>
        /// Action name → functions with the action trigger that list it, each with its <c>actionGrantAttempts</c> (0 = no
        /// grant), from the settings files of the commit.
        /// </summary>
        private async Task<IReadOnlyDictionary<string, IReadOnlyList<ActionGrantTarget>>> SubscribersAsync(string tenantId, string commitId, CancellationToken cancellationToken)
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
                .SelectMany(s => WorkspaceSettings.ActionsOf(s.Content).Select(action => (Action: action, Target: new ActionGrantTarget(s.Id, WorkspaceSettings.ActionGrantAttemptsOf(s.Content)))))
                .GroupBy(p => p.Action, StringComparer.Ordinal)
                .ToDictionary(
                    g => g.Key,
                    g => (IReadOnlyList<ActionGrantTarget>)[.. g.Select(p => p.Target).DistinctBy(t => t.FunctionId, StringComparer.Ordinal).OrderBy(t => t.FunctionId, StringComparer.Ordinal)],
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
