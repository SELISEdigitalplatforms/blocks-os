
using System.Text.Json;
using Workflow.DomainService.Services;
using Workflow.DomainService.Utils;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using System.Diagnostics.CodeAnalysis;
using Workflow.DomainService.Entities;
using Blocks.Genesis;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Workflow.DomainService.Logging;
using Blocks.Genesis.Entities.Logic;

namespace Workflow.DomainService.Nodes.ActionHttpRequestV1
{
    [ExcludeFromCodeCoverage]
    public class ActionHttpRequestV1Node : NodeExecutorBase<ActionHttpRequestV1Parameters>
    {
        public override string NodeType => "httpRequest";
        public override string Version => "v1";

        private const string AuthorizationHeaderName = "Authorization";

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IWorkflowAuthService _workflowAuthService;
        private readonly IClientCredentialTokenService _clientCredentialTokenService;
        private readonly ILogger<ActionHttpRequestV1Node> _logger;
        private readonly IWorkflowOutboundGuard _outboundGuard;
        private readonly HttpRequestBodyBuilder _bodyBuilder;

        public ActionHttpRequestV1Node(
            IHttpClientFactory httpClientFactory,
            IWorkflowAuthService workflowAuthService,
            IClientCredentialTokenService clientCredentialTokenService,
            ILogger<ActionHttpRequestV1Node> logger,
            IWorkflowOutboundGuard outboundGuard,
            IWorkflowFileResolver fileResolver)
        {
            _httpClientFactory = httpClientFactory;
            _workflowAuthService = workflowAuthService;
            _clientCredentialTokenService = clientCredentialTokenService;
            _logger = logger;
            _outboundGuard = outboundGuard;
            _bodyBuilder = new HttpRequestBodyBuilder(fileResolver);
        }

        [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
            Justification = "The body content is disposed by the using block around the send and by the request.")]
        protected override async Task<NodeExecutionResult> ExecuteAsync(NodeExecutionContext context, ActionHttpRequestV1Parameters? nodeparameters)
        {
            var parameters = nodeparameters ?? new ActionHttpRequestV1Parameters();
            parameters.HaveBody = ReadHaveBody(context.Parameters, parameters.HaveBody);
            parameters.Body = ReadBody(context.Parameters, parameters.Body);
            var outputItems = new List<NodeOutputItem>();
            var requestLog = PerItemRequestLog.ForHttp(context.Log, context.IterationCount);

            for (int i = 0; i < context.IterationCount; i++)
            {
                // Files and decoded base64 for this item's request; deleted when the item is done, whatever the outcome.
                using var tempFiles = new WorkflowTempFiles();
                try
                {
                    PreparedRequest prepared;
                    try
                    {
                        prepared = PrepareRequest(parameters, context.InputItems[i], context);
                    }
                    catch (InvalidFilledJsonException ex)
                    {
                        // Nothing was sent for this item. The configured body is broken, so the step
                        // fails; items before it already ran and are kept.
                        requestLog.Failed(i, "InvalidJsonBody");
                        return NodeExecutionResult.Failed(ex.ForItem(i), outputItems);
                    }
                    catch (HttpRequestBodyException ex)
                    {
                        // Same rule as an invalid JSON body (E2–E13): nothing sent, the step fails.
                        requestLog.Failed(i, ex.Code);
                        return NodeExecutionResult.Failed(ex.ForItem(i), outputItems);
                    }

                    // Checked before any token is made or file is read: the URL, then where a Blocks token may go.
                    var uri = new Uri(prepared.Url, UriKind.Absolute);
                    await _outboundGuard.EnsureAllowedAsync(uri, context.CancellationToken);
                    await ApplyAuthenticationAsync(parameters, prepared.Headers, context.TenantId);

                    HttpContent? content;
                    try
                    {
                        content = prepared.Body is null
                            ? null
                            : await _bodyBuilder.BuildAsync(prepared.Body, prepared.ContentHeaders,
                                new WorkflowFileScope(context.TenantId, context.OrganizationId), tempFiles, context.CancellationToken)
                                .ConfigureAwait(false);
                    }
                    catch (HttpRequestBodyException ex)
                    {
                        requestLog.Failed(i, ex.Code);
                        return NodeExecutionResult.Failed(ex.ForItem(i), outputItems);
                    }

                    // The request disposes the content too; disposing twice is harmless, and this closes the
                    // temp file streams even if the send never starts.
                    using (content)
                    {
                        requestLog.Sending(i);
                        var stopwatch = Stopwatch.StartNew();
                        var index = i;
                        var responseBody = await SendHttpRequestAsync(prepared.HttpMethod, uri, prepared.Headers, content,
                            onStatus: status => requestLog.Response(index, status, stopwatch.ElapsedMilliseconds));
                        BuildOutputItems(outputItems, responseBody, context, i);
                    }
                }
                catch (Exception ex)
                {
                    // The type only: the message can carry the URL or the response.
                    requestLog.Failed(i, (ex.InnerException ?? ex).GetType().Name);
                    AppendErrorOutputItem(outputItems, context.InputItems[i], context.Parameters, ex);
                }
            }
            return NodeExecutionResult.Successful(outputItems);
        }

        /// <summary>
        /// Adds a bearer token when Authentication is Blocks Authentication or Client Credential
        /// and no Authorization header was already set manually (manual value always wins).
        /// Blocks Authentication without a delegated token throws <see cref="NoDelegatedTokenException"/>
        /// (the item fails). Client Credential reads the secret by client id; no token (missing or inactive
        /// client, refused call) sends without an Authorization header, as before.
        /// </summary>
        private async Task ApplyAuthenticationAsync(
            ActionHttpRequestV1Parameters parameters,
            Dictionary<string, string> headers,
            string tenantId)
        {
            if (headers.Keys.Any(key => string.Equals(key, AuthorizationHeaderName, StringComparison.OrdinalIgnoreCase)))
                return;

            var mode = parameters.AuthenticationType;
            if (string.IsNullOrWhiteSpace(mode) && parameters.UseBlocksAuthorization)
                mode = "blocksAuthentication";

            string? token = null;
            if (string.Equals(mode, "blocksAuthentication", StringComparison.OrdinalIgnoreCase))
            {
                // Delegated token only. Never the caller's raw BlocksContext.OAuthToken, and never an
                // unauthenticated send: no token fails this item (WS-1).
                token = await _workflowAuthService.CreateBlocksAuthorizationTokenAsync();
                if (string.IsNullOrWhiteSpace(token))
                    throw NoDelegatedTokenException.ForCurrentRun();
            }
            else if (string.Equals(mode, "clientCredential", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(parameters.ClientId))
            {
                // The secret is read from IAM's ClientCredentials by id; the node stores only the client id.
                token = await _clientCredentialTokenService.GetTokenAsync(parameters.ClientId, tenantId);
            }

            if (string.IsNullOrWhiteSpace(token)) return;
            headers[AuthorizationHeaderName] = $"Bearer {token}";
        }

        /// <summary>A request with its values filled in: content headers (Content-Type and the like) are kept apart
        /// for the body, and <see cref="Body"/> is null when Send Body is off.</summary>
        private sealed record PreparedRequest(
            string Url,
            string HttpMethod,
            Dictionary<string, string> Headers,
            Dictionary<string, string> ContentHeaders,
            HttpBodyPlan? Body);

        private PreparedRequest PrepareRequest(
            ActionHttpRequestV1Parameters parameters, WorkflowItemExecutionEntity inputItem, NodeExecutionContext context)
        {
            var url = parseExpression<string>(parameters.Url, inputItem, context) ?? "";
            var httpMethod = parameters.HttpMethod.ToUpper();

            var queryParams = new Dictionary<string, string>();
            if (parameters.HaveQueryParameters)
            {
                queryParams = parameters.QueryParameters.Keys.ToDictionary(
                    key => parseExpression<string>(key, inputItem, context) ?? "",
                    key => parseExpression<string>(parameters.QueryParameters[key], inputItem, context) ?? ""
                );
            }

            var queryString = string.Join("&", queryParams.Select(kvp => $"{kvp.Key}={kvp.Value}"));
            url += url.Contains("?") ? $"&{queryString}" : $"?{queryString}";

            var headers = new Dictionary<string, string>();
            if (parameters.HaveHeaders)
            {
                headers = parameters.Headers.Keys.ToDictionary(
                    key => parseExpression<string>(key, inputItem, context) ?? "",
                    key => parseExpression<string>(parameters.Headers[key], inputItem, context) ?? ""
                );
            }

            // Content headers go on the body (HttpRequestHeaders.Add throws for them); without a body they are not sent.
            var contentHeaders = headers
                .Where(header => HttpRequestBodyBuilder.IsContentHeader(header.Key))
                .ToDictionary(header => header.Key, header => header.Value);
            foreach (var name in contentHeaders.Keys)
                headers.Remove(name);

            // JSON values are filled JSON-safe (escaped inside "…", typed outside), then the body must be valid
            // JSON or the step fails; every other body gets plain {{…}} filling. A blank text body sends no body.
            // The body is never logged: it can carry secrets.
            var body = parameters.HaveBody
                ? _bodyBuilder.Plan(
                    parameters.BodyContentType,
                    parameters.Body,
                    fillText: text => parseExpression<string>(text, inputItem, context) ?? string.Empty,
                    fillJson: text => FillJsonTemplateOrThrow(text, "Body", inputItem, context))
                : null;

            return new PreparedRequest(url, httpMethod, headers, contentHeaders, body);
        }

        private static void BuildOutputItems(
            List<NodeOutputItem> outputItems, JsonElement responseBody, NodeExecutionContext context, int index)
        {
            var bodyItems = responseBody.ValueKind == JsonValueKind.Array
                ? responseBody.EnumerateArray().ToList()
                : new List<JsonElement> { responseBody };

            foreach (var bodyItem in bodyItems)
            {
                outputItems.Add(new NodeOutputItem
                {
                    Data = new NodeOutputItemData
                    {
                        Input = context.InputItems[index].Data.Output,
                        Output = BsonJsonConverter.ToBsonValue(bodyItem),
                        // The configured parameters, never resolved files or decoded base64.
                        Parameters = context.Parameters,
                    },
                    Branch = "source",
                    ParentItemIds = new List<string>() { context.InputItems[index].Id }
                });
            }
        }
        // Send HTTP request and get response as list of items (to support array responses) like if response is an array, each element will be a separate item; if response is an object, it will be a single item
        private async Task<JsonElement> SendHttpRequestAsync(string httpMethod, Uri url, Dictionary<string, string> headers, HttpContent? content, Action<int>? onStatus = null)
        {
            // Guarded client: connect-time address check on every hop, at most 5 redirects.
            var httpClient = _httpClientFactory.CreateClient(WorkflowOutboundGuard.HttpClientName);
            // Disposing the request disposes the content and closes its temp file streams.
            using var request = new HttpRequestMessage(new HttpMethod(httpMethod), url) { Content = content };
            // Add headers
            foreach (var header in headers)
            {
                request.Headers.Add(header.Key, header.Value);
            }

            try
            {
                // Headers first, then a capped body read; the client timeout still covers both.
                using var timeout = new CancellationTokenSource(httpClient.Timeout);
                using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                onStatus?.Invoke((int)response.StatusCode);
                response.EnsureSuccessStatusCode();
                var responseString = await WorkflowHttpResponseReader.ReadAsStringCappedAsync(
                    response.Content, WorkflowOutboundGuard.MaxResponseBytes, timeout.Token);
                return JsonDocument.Parse(responseString).RootElement.Clone();
            }
            catch (HttpRequestException ex) when (ex.InnerException is WorkflowOutboundBlockedException blocked)
            {
                // Refused at connect time (a redirect hop or a DNS answer that changed): report it as itself.
                ExceptionDispatchInfo.Throw(blocked);
                throw;
            }
            catch (HttpRequestException ex)
            {
                throw new Exception($"HTTP request failed: {ex.Message}", ex);
            }
        }


        /// <summary>
        /// The saved body as written. The shared parameter reader turns ISO date text into dates, which would put a
        /// text body or a form value out reformatted and quoted; reading it again without date parsing keeps it as is.
        /// </summary>
        private static Newtonsoft.Json.Linq.JToken? ReadBody(BsonDocument rawParameters, Newtonsoft.Json.Linq.JToken? fallback)
        {
            if (!rawParameters.TryGetValue("body", out var value) || value.IsBsonNull)
                return fallback;

            using var reader = new Newtonsoft.Json.JsonTextReader(new StringReader(new BsonDocument("body", value).ToJson()))
            {
                DateParseHandling = Newtonsoft.Json.DateParseHandling.None,
            };
            return Newtonsoft.Json.Linq.JObject.Load(reader)["body"];
        }

        private static bool ReadHaveBody(BsonDocument rawParameters, bool fallback)
        {
            if (!rawParameters.TryGetValue("havebody", out var value))
                return fallback;

            if (value.IsBoolean)
                return value.AsBoolean;

            return bool.TryParse(value.ToString(), out var parsed) ? parsed : fallback;
        }




        public static Task<bool> ValidateConfigurationAsync(JsonDocument parameters)
        {
            if (parameters is null) return Task.FromResult(false);
            try
            {
                // Newtonsoft, as the step reads them: the body is a JSON value and the body type has its own converter.
                var config = Newtonsoft.Json.JsonConvert.DeserializeObject<ActionHttpRequestV1Parameters>(parameters.RootElement.GetRawText());
                var isValid = config != null &&
                              !string.IsNullOrEmpty(config.HttpMethod) &&
                              !string.IsNullOrEmpty(config.Url);
                return Task.FromResult(isValid);
            }
            catch
            {
                return Task.FromResult(false);
            }
        }
    }
}
