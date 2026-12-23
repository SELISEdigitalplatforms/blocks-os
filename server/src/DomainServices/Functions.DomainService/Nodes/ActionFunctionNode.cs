using OpenTelemetry;
using System.Globalization;
using System.Diagnostics;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Tenants;
using Microsoft.Extensions.Configuration;
using Blocks.Genesis.Entities.Logic;
using Workflow.DomainService.Nodes.ActionHttpRequestV1;
using Workflow.DomainService.Logging;
using Workflow.DomainService.Nodes;
using Workflow.DomainService.Services;
using Workflow.DomainService.Utils;

namespace Functions.DomainService.Nodes
{
    /// <summary>
    /// The workflow "function" step (<c>NodeType "function"</c>): an HTTP call to the Function App Gateway through the
    /// public API (<c>{FrontendRuntime:BLOCKS_PUBLIC_API_BASE_URL}/fn/v4/&lt;id or route path&gt;</c>, like the Data step's
    /// <c>/data/v4</c>, so it works from every cluster), one call per input item.
    /// <list type="bullet">
    /// <item><c>x-blocks-key</c> is always the workflow's project (never a step value).</item>
    /// <item>The run's user token (when a signed-in user started it) goes as Bearer; otherwise no token. With
    /// <c>authenticationType "clientCredential"</c> the selected client's token goes instead (one per step run), and the
    /// step fails without sending when that token cannot be had.</item>
    /// <item>Output per item: <c>{ status, headers, body }</c>. A non-2xx answer, a timeout or no answer fails the item,
    /// and a step with a failed item fails (the message names the first failure).</item>
    /// </list>
    /// The step fails without calling the function when the project turned workflow function steps off, or when that
    /// setting cannot be read (never fail open).
    /// v1/v2 steps (saved before the Function App; the migration rewrites them to v3) run here too, as a POST by id with
    /// their body setting.
    /// Registered as <c>INodeExecutor</c> by the Api and Worker composition roots.
    /// </summary>
    public sealed class ActionFunctionNode : NodeExecutorBase<ActionFunctionParameters>, INodeExecutor
    {
        private static readonly IReadOnlyCollection<string> SupportedVersions = ["v1", "v2", "v3"];

        internal const string StepsOffMessage = "Workflow function steps are turned off for this project.";
        internal const string StepSwitchUnreadableMessage = "The function step setting of this project could not be read. Try again later.";
        internal const string ClientCredentialMode = "clientCredential";
        /// <summary>The setting the Gateway address comes from (the same one the Data step uses).</summary>
        internal const string PublicApiBaseUrlSetting = "FrontendRuntime:BLOCKS_PUBLIC_API_BASE_URL";
        internal const string NoClientMessage = "Choose a client credential for this function step.";
        internal const string NoClientTokenMessage = "The client credential could not get a token. Check that it exists and is active.";

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IWorkflowAuthService _auth;
        private readonly IConfiguration _configuration;
        private readonly IFunctionAppTenantRepository _tenants;
        private readonly IClientCredentialTokenService _clientTokens;
        private readonly Func<TimeSpan, CancellationToken, Task>? _delay;

        public ActionFunctionNode(IHttpClientFactory httpClientFactory, IWorkflowAuthService auth, IConfiguration configuration,
            IFunctionAppTenantRepository tenants, IClientCredentialTokenService clientTokens)
            : this(httpClientFactory, auth, configuration, tenants, clientTokens, null)
        {
        }

        /// <summary>Tests pass their own pause between tries; the service container uses the public constructor.</summary>
        internal ActionFunctionNode(IHttpClientFactory httpClientFactory, IWorkflowAuthService auth, IConfiguration configuration,
            IFunctionAppTenantRepository tenants, IClientCredentialTokenService clientTokens, Func<TimeSpan, CancellationToken, Task>? delay)
        {
            _delay = delay;
            _tenants = tenants;
            _clientTokens = clientTokens;
            _httpClientFactory = httpClientFactory;
            _auth = auth;
            _configuration = configuration;
        }

        /// <summary>The public API base (a server setting, never a step value); blank = the step fails with "not set up".</summary>
        private string? GatewayBase => _configuration[PublicApiBaseUrlSetting];

        public override string NodeType => "function";
        /// <summary>The first version (as every type that began at v1); <see cref="Versions"/> lists all it runs.</summary>
        public override string Version => "v1";
        public IReadOnlyCollection<string> Versions => SupportedVersions;

        protected override async Task<NodeExecutionResult> ExecuteAsync(NodeExecutionContext context, ActionFunctionParameters? nodeParameters)
        {
            var parameters = nodeParameters ?? new ActionFunctionParameters();
            if (await StepSwitchFailureAsync(context) is { } switchFailure) return switchFailure;
            int timeoutSeconds;
            try
            {
                timeoutSeconds = FunctionCallRequestBuilder.TimeoutOf(parameters.TimeoutSeconds);
                // Checked once: no address means no item can be sent.
                FunctionCallRequestBuilder.Url(GatewayBase, new FunctionCallTarget("GET", "/x"), string.Empty);
            }
            catch (FunctionCallSetupException ex)
            {
                return NodeExecutionResult.Failed(ex.Message);
            }

            var (tokenHolder, tokenFailure) = await FirstTokenAsync(parameters, context);
            if (tokenFailure is not null) return tokenFailure;
            var client = _httpClientFactory.CreateClient(FunctionGatewayCall.HttpClientName);
            var requestLog = PerItemRequestLog.ForHttp(context.Log, context.IterationCount);
            var outputItems = new List<NodeOutputItem>();

            for (var i = 0; i < context.IterationCount; i++)
            {
                var item = context.InputItems[i];
                FunctionCallRequest call;
                try
                {
                    call = Prepare(parameters, item, context, tokenHolder.Value, timeoutSeconds, i);
                }
                catch (Exception ex) when (ex is FunctionCallSetupException or InvalidFilledJsonException)
                {
                    // A broken setting: nothing is sent for this or later items.
                    requestLog.Failed(i, "InvalidSetting");
                    return NodeExecutionResult.Failed($"{ex.Message} (item {i + 1})", outputItems);
                }
                await CallAsync(client, call, item, context, i, requestLog, outputItems, tokenHolder);
            }
            return FailIfAnyItemFailed(NodeExecutionResult.Successful(outputItems));
        }

        /// <summary>A failed result when function steps are off for the project or the setting cannot be read; null when the step may run. One read per step run (a project without a record is on).</summary>
        private async Task<NodeExecutionResult?> StepSwitchFailureAsync(NodeExecutionContext context)
        {
            try
            {
                var tenant = await _tenants.GetAsync(context.TenantId, context.CancellationToken);
                return tenant is { WorkflowStepEnabled: false } ? NodeExecutionResult.Failed(StepsOffMessage) : null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The type only: the message can carry connection details.
                context.Log.Info(ExecutionLogStages.NodeExecuting, "The function step switch could not be read ({ErrorKind:l}).", ex.GetType().Name);
                return NodeExecutionResult.Failed(StepSwitchUnreadableMessage);
            }
        }

        /// <summary>
        /// The token for the calls (null = none), or a failed result: in client mode a missing client or no token fails the
        /// step, so nothing is ever sent without a token. No input item: no token is asked for.
        /// </summary>
        private async Task<(TokenHolder Holder, NodeExecutionResult? Failure)> FirstTokenAsync(ActionFunctionParameters parameters, NodeExecutionContext context)
        {
            if (!string.Equals(parameters.AuthenticationType, ClientCredentialMode, StringComparison.Ordinal))
                return (new TokenHolder(context.IterationCount > 0 ? await UserTokenAsync(context) : null, null), null);
            if (string.IsNullOrWhiteSpace(parameters.ClientId))
                return (new TokenHolder(null, null), NodeExecutionResult.Failed(NoClientMessage));
            var holder = new TokenHolder(null, parameters.ClientId);
            if (context.IterationCount == 0) return (holder, null);
            holder.Value = await ClientTokenAsync(parameters.ClientId, context);
            return (holder, holder.Value is null ? NodeExecutionResult.Failed(NoClientTokenMessage) : null);
        }

        /// <summary>The token for the calls. A refreshed one (after FN_ACCESS_CHANGED) is kept for the next items.</summary>
        private sealed class TokenHolder(string? value, string? clientId)
        {
            public string? Value { get; set; } = value;

            /// <summary>The client credential the token comes from; null = the run's user.</summary>
            public string? ClientId { get; } = clientId;
        }

        /// <summary>
        /// A new token after FN_ACCESS_CHANGED. User mode: the cached delegated token is dropped and the grant is exchanged
        /// again. Client mode: a new client token. Null when IAM refuses (the grant is gone, the user or client lost access).
        /// </summary>
        private async Task<string?> RefreshedTokenAsync(NodeExecutionContext context, TokenHolder holder)
        {
            string? fresh;
            if (holder.ClientId is { } clientId)
            {
                context.Log.Info(ExecutionLogStages.NodeExecuting, "The client's access changed during the run; asking for a new token.");
                fresh = await ClientTokenAsync(clientId, context);
            }
            else
            {
                _auth.InvalidateDelegatedToken();
                context.Log.Info(ExecutionLogStages.NodeExecuting, "The user's access changed during the run; asking for a new token.");
                fresh = await UserTokenAsync(context);
            }
            // No new token: the old one stays, so later items fail the same way instead of running without a user.
            if (fresh is not null) holder.Value = fresh;
            return fresh;
        }

        private async Task CallAsync(HttpClient client, FunctionCallRequest call, WorkflowItemExecutionEntity item, NodeExecutionContext context,
            int index, PerItemRequestLog requestLog, List<NodeOutputItem> outputItems, TokenHolder tokenHolder)
        {
            try
            {
                requestLog.Sending(index);
                var stopwatch = Stopwatch.StartNew();
                var answer = await FunctionGatewayCall.SendWithRetriesAsync(client, call, WorkflowOutboundGuard.MaxResponseBytes,
                    _ => RefreshedTokenAsync(context, tokenHolder), _delay, context.CancellationToken);
                requestLog.Response(index, answer.Status, stopwatch.ElapsedMilliseconds);
                if (FunctionCallResponse.IsSuccess(answer.Status))
                    outputItems.Add(OutputItem(item, context, answer));
                else
                    AppendErrorOutputItem(outputItems, item, context.Parameters, FunctionCallResponse.ErrorMessage(answer, call.BearerToken is not null));
            }
            catch (FunctionCallTimeoutException ex)
            {
                requestLog.Failed(index, "Timeout");
                AppendErrorOutputItem(outputItems, item, context.Parameters, ex.Message);
            }
            catch (Exception ex) when (ex is HttpRequestException or ResponseTooLargeException)
            {
                // The type only: the message can carry the address.
                requestLog.Failed(index, ex.GetType().Name);
                AppendErrorOutputItem(outputItems, item, context.Parameters, ex is ResponseTooLargeException
                    ? "The function's answer is larger than 10 MB."
                    : "The Function App could not be reached. Try again later; if it keeps failing, check that the functions are deployed.");
            }
        }

        private FunctionCallRequest Prepare(ActionFunctionParameters parameters, WorkflowItemExecutionEntity item, NodeExecutionContext context,
            string? token, int timeoutSeconds, int itemIndex)
        {
            var target = FunctionCallRequestBuilder.Target(
                Fill(parameters.FunctionId, item, context), parameters.Route, parameters.Method, FillAll(parameters.PathParameters, item, context));
            var url = FunctionCallRequestBuilder.Url(
                GatewayBase, target, FunctionCallRequestBuilder.Query(FillAll(parameters.QueryParameters, item, context)));
            var headers = FunctionCallRequestBuilder.Headers(FillAll(parameters.Headers, item, context));
            var body = FunctionCallRequestBuilder.SendsBody(target.Method, parameters.InputMode) ? BodyOf(parameters, item, context) : null;
            var key = FunctionGatewayCall.IdempotencyKeyOf(context.WorkflowExecutionId, context.NodeId, itemIndex);
            return new FunctionCallRequest(url, target.Method, headers, body, token, context.TenantId, timeoutSeconds, key, HopOf());
        }

        /// <summary>
        /// The send depth this run carries (Genesis <c>Baggage</c> <c>fn.hop</c>, set by a function that started the workflow
        /// and carried by every message of the run): the pod starts the function's run at that depth, so a function →
        /// workflow → function loop is refused at the fifth send. No depth (not started by a function): none.
        /// </summary>
        internal static EventHop? HopOf()
        {
            var text = Baggage.GetBaggage(EventHop.BaggageKey);
            return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var hop) && hop >= 1 && hop <= EventHop.Max ? new EventHop(hop) : null;
        }

        private string? BodyOf(ActionFunctionParameters parameters, WorkflowItemExecutionEntity item, NodeExecutionContext context)
        {
            if (!string.Equals(parameters.InputMode, FunctionCallRequestBuilder.BodyFromExpression, StringComparison.OrdinalIgnoreCase))
                return BsonJsonConverter.ToJsonElement(item.Data.Output).GetRawText();
            return string.IsNullOrWhiteSpace(parameters.InputExpression)
                ? null
                : FillJsonTemplateOrThrow(parameters.InputExpression, "Input JSON", item, context);
        }

        private Dictionary<string, string> FillAll(Dictionary<string, string>? values, WorkflowItemExecutionEntity item, NodeExecutionContext context)
            => (values ?? []).ToDictionary(p => Fill(p.Key, item, context), p => Fill(p.Value, item, context), StringComparer.Ordinal);

        private string Fill(string? text, WorkflowItemExecutionEntity item, NodeExecutionContext context)
            => parseExpression<string>(text ?? string.Empty, item, context) ?? string.Empty;

        /// <summary>The token of the user who started the run, or null (schedule, Action, anonymous webhook…). Never logged.</summary>
        private async Task<string?> UserTokenAsync(NodeExecutionContext context)
        {
            try
            {
                var token = await _auth.CreateBlocksAuthorizationTokenAsync(context.CancellationToken);
                return string.IsNullOrWhiteSpace(token) ? null : token;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Best effort: without a token a private function answers 401 and the item says why.
                context.Log.Info(ExecutionLogStages.NodeExecuting, "No user token for this run ({ErrorKind:l}).", ex.GetType().Name);
                return null;
            }
        }

        /// <summary>A token of the selected client credential, or null (client missing or inactive, or IAM refused). Never logged.</summary>
        private async Task<string?> ClientTokenAsync(string clientId, NodeExecutionContext context)
        {
            try
            {
                var token = await _clientTokens.GetTokenAsync(clientId, context.TenantId);
                return string.IsNullOrWhiteSpace(token) ? null : token;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The type only: the message can carry connection details.
                context.Log.Info(ExecutionLogStages.NodeExecuting, "No client credential token for this run ({ErrorKind:l}).", ex.GetType().Name);
                return null;
            }
        }

        private static NodeOutputItem OutputItem(WorkflowItemExecutionEntity item, NodeExecutionContext context, FunctionCallAnswer answer) => new()
        {
            Data = new NodeOutputItemData
            {
                Input = item.Data.Output,
                Output = FunctionCallResponse.Output(answer),
                Parameters = context.Parameters,
            },
            Branch = "source",
            ParentItemIds = [item.Id],
        };
    }
}
