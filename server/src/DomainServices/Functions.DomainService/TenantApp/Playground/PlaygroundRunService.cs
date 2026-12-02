using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Functions.DomainService.TenantApp.Actions;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.Tenants;
using Functions.DomainService.TenantApp.Workspace;
using Blocks.Genesis;
using Workflow.DomainService.Actions;

namespace Functions.DomainService.TenantApp.Playground
{
    /// <summary>
    /// Playground runs of ONE function through the tenant inbox: send an Action to it, or run one of its schedules now.
    /// Only the function named in the call gets the item; other subscribers are not touched.
    /// </summary>
    public interface IPlaygroundRunService
    {
        Task<PlaygroundSent> SendActionAsync(string tenantId, string userId, PlaygroundActionBody body, CancellationToken cancellationToken = default);
        Task<PlaygroundSent> RunScheduleAsync(string tenantId, string userId, PlaygroundScheduleBody body, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IPlaygroundRunService"/>
    public sealed class PlaygroundRunService(
        IFunctionAppTenantRepository tenants, IWorkspaceCommitRepository commits, IWorkspaceBlobRepository blobs,
        ITenantInboxWriter inbox, IFunctionAppAuditWriter audit) : IPlaygroundRunService
    {
        private const string NothingDeployed = "Nothing is deployed yet; deploy first.";
        private const string ActionSentAudit = "playground.action.sent";
        private const string ScheduleRunAudit = "playground.schedule.run";
        private const string FunctionIdKey = "functionId";

        public async Task<PlaygroundSent> SendActionAsync(string tenantId, string userId, PlaygroundActionBody body, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(body);
            var settings = await DeployedSettingsAsync(tenantId, body.FunctionId, cancellationToken);
            var action = body.Action?.Trim() ?? string.Empty;
            if (!WorkspaceSettings.ActionsOf(settings).Contains(action, StringComparer.Ordinal))
                throw FunctionAppException.BadRequest("The function has no action trigger that lists this action.");

            var payload = ActionTriggerData.ToJson(new BlocksAction
            {
                Id = Guid.NewGuid().ToString("N"), Action = action, Time = DateTime.UtcNow, DataJson = CheckedPayload(body.Payload),
            });
            var sent = await WriteAsync(tenantId, body.FunctionId!, InboxItemTypes.Action, payload, cancellationToken);
            await audit.WriteAsync(tenantId, ActionSentAudit, userId,
                new Dictionary<string, string> { [FunctionIdKey] = body.FunctionId!, ["action"] = action }, cancellationToken);
            return sent;
        }

        public async Task<PlaygroundSent> RunScheduleAsync(string tenantId, string userId, PlaygroundScheduleBody body, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(body);
            var settings = await DeployedSettingsAsync(tenantId, body.FunctionId, cancellationToken);
            var index = body.Index ?? 0;
            var schedulePayload = SchedulePayloadOf(settings, index)
                ?? throw FunctionAppException.BadRequest("The function has no schedule trigger with this schedule.");

            var sent = await WriteAsync(tenantId, body.FunctionId!, InboxItemTypes.Schedule, schedulePayload, cancellationToken);
            await audit.WriteAsync(tenantId, ScheduleRunAudit, userId,
                new Dictionary<string, string> { [FunctionIdKey] = body.FunctionId!, ["index"] = index.ToString(System.Globalization.CultureInfo.InvariantCulture) }, cancellationToken);
            return sent;
        }

        /// <summary>The settings text of a function of the deployed commit; refuses when nothing is deployed or the function is not in it.</summary>
        private async Task<string?> DeployedSettingsAsync(string tenantId, string? functionId, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(functionId)) throw FunctionAppException.BadRequest("The function id is missing.");
            var tenant = await tenants.GetAsync(tenantId, cancellationToken);
            if (string.IsNullOrEmpty(tenant?.DeployedCommitId)) throw FunctionAppException.Conflict(NothingDeployed);
            var commit = await commits.GetAsync(tenantId, tenant.DeployedCommitId, cancellationToken)
                ?? throw FunctionAppException.Conflict(NothingDeployed);
            if (!commit.Files.Any(f => WorkspacePathRules.FunctionIdOf(f.Path) == functionId))
                throw FunctionAppException.BadRequest("The function is not in the deployed version.");

            var file = commit.Files.FirstOrDefault(f => f.Path == WorkspacePathRules.FunctionSettingsPath(functionId));
            if (file is null) return null;
            var contents = await blobs.GetManyAsync(tenantId, [file.Hash], cancellationToken);
            return contents.GetValueOrDefault(file.Hash);
        }

        private async Task<PlaygroundSent> WriteAsync(string tenantId, string functionId, string type, string payload, CancellationToken cancellationToken)
        {
            var requestId = "pg-" + Guid.NewGuid().ToString("N");
            await inbox.WriteAsync(tenantId, new InboxItem(functionId, payload, "playground." + requestId, requestId, type), cancellationToken);
            return new PlaygroundSent(requestId);
        }

        /// <summary>The payload as a JSON object text (empty = <c>{}</c>); refuses other JSON and big payloads.</summary>
        private static string CheckedPayload(string? payload)
        {
            if (string.IsNullOrWhiteSpace(payload)) return "{}";
            if (Encoding.UTF8.GetByteCount(payload) > FunctionAppActionTrigger.MaxPayloadBytes) throw FunctionAppException.BadRequest("The payload is at most 64 KB.");
            try
            {
                if (JsonNode.Parse(payload) is not JsonObject) throw FunctionAppException.BadRequest("The payload must be a JSON object.");
            }
            catch (JsonException)
            {
                throw FunctionAppException.BadRequest("The payload is not valid JSON.");
            }
            return payload;
        }

        /// <summary>JSON text of the schedule's payload (<c>null</c> when it has none); null when the function has no such schedule.</summary>
        private static string? SchedulePayloadOf(string? settingsText, int index)
        {
            if (string.IsNullOrWhiteSpace(settingsText)) return null;
            try
            {
                if (JsonNode.Parse(settingsText) is not JsonObject settings) return null;
                var hasTrigger = settings["triggers"] is JsonArray triggers
                    && triggers.Any(t => t?.GetValueKind() == JsonValueKind.String && t.GetValue<string>() == InboxItemTypes.Schedule);
                if (!hasTrigger || settings["schedules"] is not JsonArray schedules || index < 0 || index >= schedules.Count) return null;
                return (schedules[index] as JsonObject)?["payload"]?.ToJsonString() ?? "null";
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }
}
