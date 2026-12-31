using System.Text.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Net.Http.Headers;
using Microsoft.Extensions.Configuration;
using MongoDB.Bson;
using Workflow.DomainService.Utils;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Workflow.DomainService.Logging;
using Blocks.Genesis.Entities.Logic;
using Blocks.Billing;

namespace Workflow.DomainService.Nodes.ActionAIAgentV1
{
    [ExcludeFromCodeCoverage]
    public class ActionAIAgentV1Node : NodeExecutorBase<ActionAIAgentV1Parameters>
    {
        public override string NodeType => "agent";
        public override string Version => "v1";
        /// <summary>The agents service's address (reply stream and send): <c>{FrontendRuntime:BLOCKS_AGENTS_BASE_URL}/api</c>.</summary>
        private const string _agentsBaseUrlSetting = "FrontendRuntime:BLOCKS_AGENTS_BASE_URL";
        /// <summary>The widget app's address (session): <c>{FrontendRuntime:BLOCKS_AGENTS_WIDGET_BASE_URL}/api/collab/session</c>.</summary>
        private const string _agentsWidgetBaseUrlSetting = "FrontendRuntime:BLOCKS_AGENTS_WIDGET_BASE_URL";
        private const int _replyTimeoutSeconds = 300;
        private readonly HttpClient _httpClient;
        private readonly IConfiguration _configuration;
        private readonly IBillingGuardClient? _billingGuard;
        private readonly IBillingUsageReporter? _billingUsage;

        public ActionAIAgentV1Node(IConfiguration configuration, IBillingGuardClient? billingGuard = null, IBillingUsageReporter? billingUsage = null)
        {
            _httpClient = new HttpClient();
            _configuration = configuration;
            _billingGuard = billingGuard;
            _billingUsage = billingUsage;
        }

        protected override async Task<NodeExecutionResult> ExecuteAsync(NodeExecutionContext context, ActionAIAgentV1Parameters? nodeparameters)
        {
            var parameters = nodeparameters ?? new ActionAIAgentV1Parameters();
            var outputItems = new List<NodeOutputItem>();

            // AI spends the project's AI credits: billing is asked first, for every agent call this run would make. A
            // refusal fails the node before any call, with billing's message in the execution log and the node's error.
            if (_billingGuard is not null && context.IterationCount > 0)
            {
                var outcome = await _billingGuard.CheckTenantAsync(
                    context.TenantId, BillingOperations.AiUse, context.IterationCount, cancellationToken: context.CancellationToken).ConfigureAwait(false);
                if (outcome is { IsDenied: true, Decision: { } decision })
                {
                    context.Log.Warn(ExecutionLogStages.AgentBillingDenied, "Billing refused the AI agent call(s): {Reason}.", decision.Reason);
                    return NodeExecutionResult.Failed(BillingRefusalResponse.MessageOf(decision));
                }
            }

            var answered = 0;
            for (int i = 0; i < context.IterationCount; i++)
            {
                // Per-item lines are capped like the other network-bound nodes; never the prompt or reply.
                var logThisItem = i < ExecutionLogStages.PerItemLineCap;
                if (i == ExecutionLogStages.PerItemLineCap)
                {
                    context.Log.Info(ExecutionLogStages.AgentNotLogged, "… {Remaining} more request(s) not logged individually.",
                        context.IterationCount - ExecutionLogStages.PerItemLineCap);
                }

                try
                {
                    var input = parseExpression<string>(parameters.Input, context.InputItems[i], context) ?? "";
                    if (logThisItem)
                    {
                        context.Log.Info(ExecutionLogStages.AgentCall, "Calling AI agent for item {Index} of {Total}.", i + 1, context.IterationCount);
                    }
                    var stopwatch = Stopwatch.StartNew();
                    var response = await CallAIAgentAsync(parameters.WidgetId, context.TenantId, input).ConfigureAwait(false);
                    answered++;
                    if (logThisItem)
                    {
                        context.Log.Info(ExecutionLogStages.AgentResponse, "Agent responded in {DurationMs} ms.", stopwatch.ElapsedMilliseconds);
                    }

                    outputItems.Add(new NodeOutputItem
                    {
                        Data = new NodeOutputItemData
                        {
                            Input = context.InputItems[i].Data.Output,
                            Output = BsonJsonConverter.ToBsonValue(response),
                            Parameters = parameters.ToBsonDocument(),
                        },
                        Branch = "source",
                        ParentItemIds = new List<string>() { context.InputItems[i].Id },
                    });
                }
                catch (Exception ex)
                {
                    AppendErrorOutputItem(outputItems, context.InputItems[i], parameters.ToBsonDocument(), ex);
                }
            }

            // Each answered call is one AI credit; a failed one is not counted.
            if (_billingUsage is not null)
                await _billingUsage.ReportAiUseAsync(context.TenantId, answered, "blocks-os-workflow-agent").ConfigureAwait(false);
            return NodeExecutionResult.Successful(outputItems);
        }

        public static Task<bool> ValidateConfigurationAsync(JsonDocument parameters)
        {
            try
            {
                var config = JsonSerializer.Deserialize<ActionAIAgentV1Parameters>(parameters);
                var isValid = config != null &&
                              !string.IsNullOrEmpty(config.WidgetId);
                return Task.FromResult(isValid);
            }
            catch
            {
                return Task.FromResult(false);
            }
        }



        /// <summary>
        /// One agent call on the public widget flow (the one the embedded chat widget uses). Neither address is taken
        /// from the node; both are server configuration:
        /// 1. POST {widget app}/api/collab/session -> anonymous widget session: conversation id + short-lived widget token
        /// 2. WS   {agents}/api/collaboration      -> the reply stream (token as subprotocol); opened before sending,
        ///                                            because replies only go to sockets that are already connected
        /// 3. POST {agents}/api/collaboration      -> sends the message
        /// 4. LLM_ANSWER chunks until END_OF_STREAM are the reply.
        /// Any failure throws with a clear message; the per-item catch turns it into an error item.
        /// </summary>
        private async Task<JsonElement> CallAIAgentAsync(string widgetId, string tenantId, string message)
        {
            var agentsBaseUrl = _configuration[_agentsBaseUrlSetting]?.Trim().TrimEnd('/');
            if (string.IsNullOrEmpty(agentsBaseUrl))
                throw new InvalidOperationException($"AI agent request failed: the agents base URL ({_agentsBaseUrlSetting}) is not configured on the server.");
            var widgetBaseUrl = _configuration[_agentsWidgetBaseUrlSetting]?.Trim().TrimEnd('/');
            if (string.IsNullOrEmpty(widgetBaseUrl))
                throw new InvalidOperationException($"AI agent request failed: the agents widget base URL ({_agentsWidgetBaseUrlSetting}) is not configured on the server.");
            if (string.IsNullOrWhiteSpace(widgetId))
                throw new InvalidOperationException("AI agent request failed: no agent (widget) is selected on this node.");

            var baseUrl = $"{agentsBaseUrl}/api";
            // The session is checked against the widget's allowed origins. A server-side call has no embedding page,
            // so it presents the widget app's own origin, as the widget's standalone page does.
            var widgetOrigin = new Uri(widgetBaseUrl).GetLeftPart(UriPartial.Authority);

            var session = await StartWidgetSessionAsync(widgetBaseUrl, widgetId, tenantId, widgetOrigin).ConfigureAwait(false);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(_replyTimeoutSeconds));
            WebSocket socket;
            try
            {
                socket = await ConnectAsync(ReplyStreamUri(baseUrl, tenantId), session.Token!, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
            {
                throw new InvalidOperationException($"AI agent request failed while opening the reply stream: {ex.Message}");
            }

            using (socket)
            {
                await SendMessageAsync(baseUrl, tenantId, widgetOrigin, session, message).ConfigureAwait(false);

                string reply;
                try
                {
                    reply = await ReadReplyAsync(socket, session.ConversationId, timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (timeout.IsCancellationRequested)
                {
                    throw new InvalidOperationException($"AI agent request failed: no reply within {_replyTimeoutSeconds} seconds.");
                }
                catch (WebSocketException ex)
                {
                    throw new InvalidOperationException($"AI agent request failed while reading the reply: {ex.Message}");
                }

                await CloseQuietlyAsync(socket).ConfigureAwait(false);
                return JsonSerializer.SerializeToElement(reply);
            }
        }

        private async Task<WidgetSessionResponse> StartWidgetSessionAsync(string widgetBaseUrl, string widgetId, string tenantId, string widgetOrigin)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{widgetBaseUrl}/api/collab/session");
            request.Headers.Add("X-Blocks-Key", tenantId);
            request.Headers.Add("X-Widget-Origin", widgetOrigin);
            request.Content = new StringContent(JsonSerializer.Serialize(new { widgetId }), Encoding.UTF8, "application/json");

            using var response = await SendAsync(request, HttpCompletionOption.ResponseContentRead).ConfigureAwait(false);
            await EnsureSuccessAsync(response, "starting the widget session").ConfigureAwait(false);

            var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            WidgetSessionResponse? session;
            try
            {
                session = JsonSerializer.Deserialize<WidgetSessionResponse>(json);
            }
            catch (JsonException)
            {
                throw new InvalidOperationException("AI agent request failed: the widget session response is not valid JSON.");
            }
            if (session == null || string.IsNullOrWhiteSpace(session.ConversationId))
                throw new InvalidOperationException("AI agent request failed: the widget session response has no conversation id.");
            if (string.IsNullOrWhiteSpace(session.Token))
                throw new InvalidOperationException("AI agent request failed: the widget session response has no widget token.");
            return session;
        }

        private async Task SendMessageAsync(string baseUrl, string tenantId, string widgetOrigin, WidgetSessionResponse session, string message)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/collaboration");
            request.Headers.Add("X-Blocks-Key", tenantId);
            request.Headers.Add("X-Widget-Origin", widgetOrigin);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
            // Same body the widget sends.
            var body = new
            {
                conversationId = session.ConversationId,
                message = new
                {
                    content = message,
                    attachments = Array.Empty<object>(),
                    parentIds = Array.Empty<string>(),
                    queryMetadata = new
                    {
                        searchOnline = false,
                        isRegenerate = false,
                        imageGeneration = false,
                        integrationSources = Array.Empty<object>(),
                        tool_ids = Array.Empty<string>(),
                        skill_ids = Array.Empty<string>(),
                    },
                },
            };
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

            using var response = await SendAsync(request, HttpCompletionOption.ResponseContentRead).ConfigureAwait(false);
            await EnsureSuccessAsync(response, "sending the message").ConfigureAwait(false);
        }

        private static Uri ReplyStreamUri(string baseUrl, string tenantId)
        {
            var wsBase = Regex.Replace(baseUrl, "^http", "ws", RegexOptions.IgnoreCase);
            return new Uri($"{wsBase}/collaboration?x-blocks-key={Uri.EscapeDataString(tenantId)}");
        }

        /// <summary>Reads frames until the turn ends; the LLM_ANSWER chunks joined are the reply.</summary>
        private static async Task<string> ReadReplyAsync(WebSocket socket, string conversationId, CancellationToken cancellationToken)
        {
            var answer = new StringBuilder();
            var buffer = new byte[8192];
            using var frame = new MemoryStream();

            while (true)
            {
                frame.SetLength(0);
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        var reason = string.IsNullOrWhiteSpace(result.CloseStatusDescription) ? "" : $" ({result.CloseStatusDescription})";
                        throw new InvalidOperationException($"AI agent request failed: the agent closed the reply stream{reason} before the reply was complete.");
                    }
                    await frame.WriteAsync(buffer.AsMemory(0, result.Count), cancellationToken).ConfigureAwait(false);
                } while (!result.EndOfMessage);

                if (IsEndOfTurn(frame.ToArray(), conversationId, answer))
                    return answer.ToString();
            }
        }

        /// <summary>Applies one frame: appends answer text, throws on a failed turn, true when the turn has ended.</summary>
        private static bool IsEndOfTurn(byte[] frame, string conversationId, StringBuilder answer)
        {
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(frame);
            }
            catch (JsonException)
            {
                return false;
            }

            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    return false;

                var frameType = GetString(root, "type");
                if (frameType == "SERVER_ERROR")
                    throw new InvalidOperationException($"AI agent request failed: {GetString(root, "error") ?? "the agent reported an error."}");
                if (frameType != "ASSISTANT_STREAMED_RESPONSE")
                    return false;

                var frameConversationId = root.TryGetProperty("response", out var response) && response.ValueKind == JsonValueKind.Object
                    ? GetString(response, "conversationId")
                    : GetString(root, "conversationId");
                if (frameConversationId != null && frameConversationId != conversationId)
                    return false;

                if (!root.TryGetProperty("streamingResponse", out var streaming) || streaming.ValueKind != JsonValueKind.Object)
                    return false;

                var data = streaming.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
                switch (GetString(streaming, "type")?.ToUpperInvariant())
                {
                    case "LLM_ANSWER":
                    case "SEARCH_RESPONSE":
                        answer.Append(data);
                        return false;
                    case "END_OF_STREAM":
                        // A turn can also end paused (reason approval_pending / paused): a person has to act first.
                        if (GetString(streaming, "reason") is { Length: > 0 } reason)
                            throw new InvalidOperationException($"AI agent request failed: the agent paused the reply ({reason}) and is waiting for a person, which a workflow cannot do.");
                        return true;
                    case "SERVER_ERROR":
                        throw new InvalidOperationException($"AI agent request failed: {GetString(streaming, "error") ?? data ?? "the agent reported an error."}");
                    case "STREAM_CANCELLED":
                    case "QUEUED_REQUEST_CANCELLED":
                        throw new InvalidOperationException("AI agent request failed: the agent cancelled the reply.");
                    case "AUTH_REQUIRED":
                    case "CONFIRM_REQUIRED":
                    case "APPROVAL_REQUIRED":
                        throw new InvalidOperationException("AI agent request failed: the agent is waiting for a person to sign in or approve a step, which a workflow cannot do.");
                    default:
                        return false;
                }
            }
        }

        private static string? GetString(JsonElement element, string property)
            => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        private static async Task CloseQuietlyAsync(WebSocket socket)
        {
            try
            {
                using var closeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "", closeTimeout.Token).ConfigureAwait(false);
            }
            // The reply is already read; a failed close changes nothing.
            catch (WebSocketException)
            {
            }
            catch (OperationCanceledException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }

        /// <summary>Throws with the HTTP status and the agents service's error code (detail.code or a plain detail) when it sent one.</summary>
        private static async Task EnsureSuccessAsync(HttpResponseMessage response, string step)
        {
            if (response.IsSuccessStatusCode)
                return;

            string? code = null;
            try
            {
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("detail", out var detail))
                    code = detail.ValueKind == JsonValueKind.Object ? GetString(detail, "code") : detail.ValueKind == JsonValueKind.String ? detail.GetString() : null;
            }
            // No readable JSON body: the status alone.
            catch (JsonException)
            {
            }
            catch (HttpRequestException)
            {
            }

            var suffix = string.IsNullOrWhiteSpace(code) ? "" : $" ({code})";
            throw new InvalidOperationException($"AI agent request failed while {step}: HTTP {(int)response.StatusCode}{suffix}.");
        }

        /// <summary>Seam for tests; production sends with the node's own HttpClient.</summary>
        protected virtual Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, HttpCompletionOption completion)
            => _httpClient.SendAsync(request, completion);

        /// <summary>Seam for tests; production opens a ClientWebSocket with the widget token as subprotocol.</summary>
        protected virtual async Task<WebSocket> ConnectAsync(Uri uri, string token, CancellationToken cancellationToken)
        {
            var socket = new ClientWebSocket();
            socket.Options.AddSubProtocol(token);
            try
            {
                await socket.ConnectAsync(uri, cancellationToken).ConfigureAwait(false);
                return socket;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

    }
}
