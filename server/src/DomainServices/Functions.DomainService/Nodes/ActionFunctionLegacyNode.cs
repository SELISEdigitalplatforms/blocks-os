using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Blocks.Genesis.Entities.Logic;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Tenants;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using Workflow.DomainService.Logging;
using Workflow.DomainService.Nodes;
using Workflow.DomainService.Nodes.ActionHttpRequestV1;
using Workflow.DomainService.Services;
using Workflow.DomainService.Utils;

namespace Functions.DomainService.Nodes
{
    /// <summary>
    /// The workflow "function" step saved as v1/v2 (before the Function App). For a project whose old functions were
    /// migrated (its config holds <see cref="ClassicWorkflowSignature.KeyConfig"/>), it keeps the OLD step exactly
    /// (old ActionFunctionNode, OS backup/dev-2026-12-02):
    /// <list type="bullet">
    /// <item>input: the item's output as relaxed extended JSON ("item"), or the filled "expression" (blank or null = no input);</item>
    /// <item>one signed call per item to the migrated function (no HTTP wrapper: the shim gives the handler the raw input,
    /// checks WorkflowEnabled and answers the old run result, signed);</item>
    /// <item>output per item <c>{ Input, Output, Parameters }</c> with the old parameters, a lone step (nothing wired to it)
    /// runs once, items that succeeded on a failed attempt are not run again, and the first failed item fails the step with
    /// the old message, keeping the items before it.</item>
    /// </list>
    /// Any other project runs these steps like v3 (<see cref="ActionFunctionNode"/>). An answer without the shim's
    /// signature (the function was rewritten in the new style) is read like v3 too.
    /// </summary>
    public sealed partial class ActionFunctionLegacyNode : ActionFunctionNode
    {
        private static readonly IReadOnlyCollection<string> LegacyVersions = ["v1", "v2"];

        /// <summary>Old wait: the run's 60 s limit + 5 s grace; plus a margin for recording the run.</summary>
        internal const int LegacyTimeoutSeconds = 90;

        /// <summary>The old run result can be 5 MB, sent as a JSON string (escaped): more room than a v3 answer.</summary>
        internal const long LegacyMaxAnswerBytes = 48L * 1024 * 1024;

        internal const string NoFunctionMessage = "the function action step has no function selected";
        internal const string NeedsAuthenticationMessage = "this function requires authentication";
        internal const string UnreachableMessage = "The Function App could not be reached. Try again later; if it keeps failing, check that the functions are deployed.";

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IOptions<FunctionAppOptions> _options;
        private readonly IFunctionAppTenantRepository _tenants;
        private readonly TimeProvider _time;

        public ActionFunctionLegacyNode(IHttpClientFactory httpClientFactory, IWorkflowAuthService auth, IOptions<FunctionAppOptions> options,
            IFunctionAppTenantRepository tenants)
            : this(httpClientFactory, auth, options, tenants, TimeProvider.System)
        {
        }

        internal ActionFunctionLegacyNode(IHttpClientFactory httpClientFactory, IWorkflowAuthService auth, IOptions<FunctionAppOptions> options,
            IFunctionAppTenantRepository tenants, TimeProvider time)
            : base(httpClientFactory, auth, options, tenants)
        {
            _httpClientFactory = httpClientFactory;
            _options = options;
            _tenants = tenants;
            _time = time;
        }

        public override IReadOnlyCollection<string> Versions => LegacyVersions;

        [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,62}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex FunctionIdPattern();

        [GeneratedRegex(@"^[\w.:-]{0,128}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex ExecutionIdPattern();

        protected override async Task<NodeExecutionResult> ExecuteAsync(NodeExecutionContext context, ActionFunctionParameters? nodeParameters)
        {
            FunctionAppTenantEntity? tenant;
            try
            {
                tenant = await _tenants.GetAsync(context.TenantId, context.CancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                context.Log.Info(ExecutionLogStages.NodeExecuting, "The function step switch could not be read ({ErrorKind:l}).", ex.GetType().Name);
                return NodeExecutionResult.Failed(StepSwitchUnreadableMessage);
            }
            if (tenant is { WorkflowStepEnabled: false }) return NodeExecutionResult.Failed(StepsOffMessage);
            var key = ClassicWorkflowSignature.KeyOf(tenant?.Config);
            if (key is null) return await base.ExecuteAsync(context, nodeParameters);

            var parameters = nodeParameters ?? new ActionFunctionParameters();
            if (string.IsNullOrWhiteSpace(parameters.FunctionId)) return NodeExecutionResult.Failed(NoFunctionMessage);
            try
            {
                FunctionCallRequestBuilder.Url(_options.Value.Gateway.BaseUrl, new FunctionCallTarget("POST", "/x"), string.Empty);
            }
            catch (FunctionCallSetupException ex)
            {
                return NodeExecutionResult.Failed(ex.Message);
            }
            if (!IsMatch(FunctionIdPattern(), parameters.FunctionId))
                return NodeExecutionResult.Failed($"function '{parameters.FunctionId}' was not found");

            return await RunItemsAsync(context, parameters, key);
        }

        private async Task<NodeExecutionResult> RunItemsAsync(NodeExecutionContext context, ActionFunctionParameters parameters, byte[] key)
        {
            // Old: a lone step (nothing wired to it, no items) runs once with an empty item; an empty input behind an
            // upstream (a branch not taken) runs nothing.
            var standalone = context.IterationCount == 0 && !context.HasUpstream;
            var iterations = standalone ? 1 : context.IterationCount;
            var alreadyDone = AlreadyDone(context);
            var token = iterations > 0 ? await UserTokenAsync(context) : null;
            var client = _httpClientFactory.CreateClient(FunctionGatewayCall.HttpClientName);
            var requestLog = PerItemRequestLog.ForHttp(context.Log, iterations);
            var outputItems = new List<NodeOutputItem>();

            for (var i = 0; i < iterations; i++)
            {
                var item = standalone ? StandaloneItem(context) : context.InputItems[i];
                if (!standalone && alreadyDone.TryGetValue(item.Id, out var done))
                {
                    // Resumed after a failure: no rollback, so an item that already succeeded is not run again.
                    outputItems.Add(new NodeOutputItem { Data = done.Data, Branch = done.Branch, ParentItemIds = [item.Id] });
                    continue;
                }

                string? input;
                try
                {
                    input = InputJson(parameters, item, context);
                }
                catch (InvalidFilledJsonException ex)
                {
                    requestLog.Failed(i, "InvalidSetting");
                    return NodeExecutionResult.Failed(ex.ForItem(i), outputItems);
                }

                var outcome = await CallAsync(client, context, parameters, key, input, token, i, requestLog);
                if (outcome.Failure is not null) return NodeExecutionResult.Failed(outcome.Failure(i, iterations), outputItems);
                outputItems.Add(new NodeOutputItem
                {
                    Data = new NodeOutputItemData { Input = item.Data.Output, Output = outcome.Output, Parameters = outcome.Parameters ?? OldParameters(parameters) },
                    Branch = "source",
                    ParentItemIds = standalone ? [] : [item.Id],
                });
            }
            return NodeExecutionResult.Successful(outputItems);
        }

        /// <summary>One item's outcome: its output, or how to word its failure (item index, item count).</summary>
        private sealed record ItemOutcome(BsonValue Output, BsonDocument? Parameters, Func<int, int, string>? Failure)
        {
            public static ItemOutcome Failed(string message) => new(BsonNull.Value, null, (_, _) => message);
        }

        private async Task<ItemOutcome> CallAsync(HttpClient client, NodeExecutionContext context, ActionFunctionParameters parameters, byte[] key,
            string? input, string? token, int index, PerItemRequestLog requestLog)
        {
            var nonce = Guid.NewGuid().ToString("N");
            var executionId = IsMatch(ExecutionIdPattern(), context.WorkflowExecutionId ?? string.Empty) ? context.WorkflowExecutionId ?? string.Empty : string.Empty;
            var headers = ClassicWorkflowSignature.CallHeaders(key, context.TenantId, parameters.FunctionId, executionId, input ?? string.Empty, _time.GetUtcNow(), nonce);
            var url = FunctionCallRequestBuilder.Url(_options.Value.Gateway.BaseUrl, new FunctionCallTarget("POST", "/" + parameters.FunctionId), string.Empty);
            var call = new FunctionCallRequest(url, "POST", headers, input, token, context.TenantId, LegacyTimeoutSeconds);
            FunctionCallAnswer answer;
            try
            {
                requestLog.Sending(index);
                var stopwatch = Stopwatch.StartNew();
                answer = await FunctionGatewayCall.SendAsync(client, call, LegacyMaxAnswerBytes, context.CancellationToken);
                requestLog.Response(index, answer.Status, stopwatch.ElapsedMilliseconds);
            }
            catch (FunctionCallTimeoutException ex)
            {
                requestLog.Failed(index, "Timeout");
                return ItemOutcome.Failed(ex.Message);
            }
            catch (Exception ex) when (ex is HttpRequestException or ResponseTooLargeException)
            {
                // The type only: the message can carry the address.
                requestLog.Failed(index, ex.GetType().Name);
                return ItemOutcome.Failed(UnreachableMessage);
            }
            return Read(answer, key, nonce, parameters, token is not null);
        }

        private static ItemOutcome Read(FunctionCallAnswer answer, byte[] key, string nonce, ActionFunctionParameters parameters, bool sentToken)
        {
            answer.Headers.TryGetValue(ClassicWorkflowSignature.SignatureHeader, out var signature);
            if (answer.Status == 200 && ClassicWorkflowSignature.IsSignedAnswer(key, nonce, answer.Body, signature))
                return ReadRun(answer.Body);
            var code = ErrorCode(answer.Body);
            if (answer.Status == 404 && code is "FN_NOT_FOUND" or "FN_ROUTE_NOT_FOUND")
                return ItemOutcome.Failed($"function '{parameters.FunctionId}' was not found");
            if (answer.Status == 503 && code == "FN_FUNCTION_PAUSED")
                return ItemOutcome.Failed($"function '{parameters.FunctionId}' is not deployed");
            if (answer.Status == 401) return ItemOutcome.Failed(NeedsAuthenticationMessage);
            if (FunctionCallResponse.IsSuccess(answer.Status))
            {
                // Not the migration shim (the function was rewritten in the new style): the v3 output.
                return new ItemOutcome(FunctionCallResponse.Output(answer), null, null);
            }
            return ItemOutcome.Failed(FunctionCallResponse.ErrorMessage(answer, sentToken, LegacyTimeoutSeconds));
        }

        /// <summary>The shim's signed answer: the old InvokeResultDto, or <c>{ refused }</c> (the old invoke refusal message).</summary>
        private static ItemOutcome ReadRun(string body)
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            if (root.TryGetProperty("refused", out var refused)) return ItemOutcome.Failed(refused.GetString() ?? "the function refused the call");
            var run = new OldRun(Text(root, "runId"), Text(root, "status"), Text(root, "result"), Text(root, "errorCode"), Text(root, "errorMessage"));
            if (string.Equals(run.Status, "SUCCEEDED", StringComparison.Ordinal)) return new ItemOutcome(ParseResult(run.Result), null, null);
            return new ItemOutcome(BsonNull.Value, null, (i, n) => FailureMessage(run, i, n));
        }

        private sealed record OldRun(string? RunId, string? Status, string? Result, string? ErrorCode, string? ErrorMessage);

        /// <summary>Old ActionFunctionNode.FailureMessage.</summary>
        private static string FailureMessage(OldRun run, int index, int iterations)
        {
            var item = iterations > 1 ? $" (item {index + 1} of {iterations}; items before it succeeded)" : string.Empty;
            if (run.Status is "QUEUED" or "CLAIMED" or "STARTING" or "RUNNING" or "OUTPUT_PROCESSING")
            {
                return $"function run {run.RunId} did not finish in time{item}: it was still {run.Status}. "
                    + "It may still finish or may already have done its work. Check the run before running this workflow again.";
            }
            var reason = run.ErrorMessage ?? run.ErrorCode ?? run.Status;
            return $"function run {run.RunId} did not succeed{item}: {reason}";
        }

        /// <summary>Old ActionFunctionNode.ParseResult: the result JSON as BSON, a string when it is not JSON, null when empty.</summary>
        private static BsonValue ParseResult(string? result)
        {
            if (string.IsNullOrEmpty(result)) return BsonNull.Value;
            try
            {
                using var json = JsonDocument.Parse(result);
                return BsonJsonConverter.ToBsonValue(json.RootElement.Clone());
            }
            catch (JsonException)
            {
                return new BsonString(result);
            }
        }

        /// <summary>Old ActionFunctionParameters.ToBsonDocument(): its four properties, as they are named in C#.</summary>
        internal static BsonDocument OldParameters(ActionFunctionParameters parameters) => new()
        {
            { "FunctionId", parameters.FunctionId ?? string.Empty },
            { "InputMode", parameters.InputMode ?? string.Empty },
            { "InputExpression", parameters.InputExpression ?? string.Empty },
            { "WaitTimeoutSec", parameters.WaitTimeoutSec is { } wait ? new BsonInt32(wait) : BsonNull.Value },
        };

        /// <summary>Old ActionFunctionNode.BuildInputJson.</summary>
        private string? InputJson(ActionFunctionParameters parameters, WorkflowItemExecutionEntity item, NodeExecutionContext context)
        {
            if (string.Equals(parameters.InputMode, FunctionCallRequestBuilder.BodyFromExpression, StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(parameters.InputExpression)) return null;
                var filled = FillJsonTemplateOrThrow(parameters.InputExpression, "Input", item, context).Trim();
                return filled == "null" ? null : filled;
            }
            return item.Data.Output is null
                ? null
                : item.Data.Output.ToJson(new JsonWriterSettings { OutputMode = JsonOutputMode.RelaxedExtendedJson });
        }

        /// <summary>Old ActionFunctionNode.AlreadyDone: the items of the failed attempt, by their one input item.</summary>
        internal static Dictionary<string, WorkflowItemExecutionEntity> AlreadyDone(NodeExecutionContext context)
        {
            var done = new Dictionary<string, WorkflowItemExecutionEntity>(StringComparer.Ordinal);
            foreach (var item in context.PreviousAttemptItems)
            {
                if (item.ParentItemIds is [var parent] && !string.IsNullOrEmpty(parent)) done.TryAdd(parent, item);
            }
            return done;
        }

        private static WorkflowItemExecutionEntity StandaloneItem(NodeExecutionContext context) => new()
        {
            Id = string.Empty,
            WorkflowExecutionId = context.WorkflowExecutionId,
            TenantId = context.TenantId,
            NodeId = context.NodeId,
            NodeExecutionId = string.Empty,
            NodeName = string.Empty,
            Branch = "source",
            Data = new NodeOutputItemData(),
        };

        private static string? ErrorCode(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return null;
            try
            {
                using var json = JsonDocument.Parse(body);
                return json.RootElement.ValueKind == JsonValueKind.Object ? Text(json.RootElement, "code") : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static string? Text(JsonElement root, string name)
            => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        private static bool IsMatch(Regex regex, string text)
        {
            try
            {
                return regex.IsMatch(text);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }
    }
}
