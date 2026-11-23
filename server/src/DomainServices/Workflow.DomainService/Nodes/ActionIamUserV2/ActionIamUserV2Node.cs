using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Blocks.Genesis.Entities.Logic;
using Microsoft.Extensions.Configuration;
using MongoDB.Bson;
using Workflow.DomainService.Entities;
using Workflow.DomainService.Logging;
using Workflow.DomainService.Nodes.ActionHttpRequestV1;
using Workflow.DomainService.Services;

namespace Workflow.DomainService.Nodes.ActionIamUserV2
{
    /// <summary>
    /// IAM User action (v2 only): creates, updates, activates, deactivates, reads, assigns roles to and
    /// revokes access of the run's own project's IAM users through blocks-iam's user API.
    /// <list type="bullet">
    /// <item>Each input item is one IAM call, sent one at a time. Get Users emits one item per user.</item>
    /// <item>The request is the node's <c>payload</c>: IAM's own request for the operation, filled in per item
    /// as a JSON template and sent as it is (blank text and nulls left out). IAM validates it; the node only
    /// checks the user ID that goes in the URL.</item>
    /// <item>Every call carries a bearer token (Client Credential or the run's delegated token) and goes to IAM's
    /// base URL from server configuration (<c>IamBaseUrl</c>, else <c>FrontendRuntime:BLOCKS_IAM_BASE_URL</c>;
    /// never the node's saved <c>ApiBaseUrl</c>), through the <see cref="HttpClientName"/> client, which follows no
    /// redirect. The token is requested lazily, at most once per run, plus one Client Credential refresh after
    /// a 401.</item>
    /// <item>A failed item becomes an error item and the remaining items still run; the node fails only when its
    /// parameters cannot be read or an enum value is undefined.</item>
    /// <item>Outputs and logs never carry the token, the secret, request bodies, IAM headers, the base URL or raw
    /// exception text. Per-run state lives in <see cref="ExecuteAsync"/> locals: the executor is shared.</item>
    /// </list>
    /// </summary>
    public class ActionIamUserV2Node : NodeExecutorBase<ActionIamUserV2Parameters>, INodeExecutor
    {
        /// <summary>Named HTTP client: 30 s, no redirects, no cookies, no request logging (it would log the URL).</summary>
        public const string HttpClientName = "IamUserNode";

        /// <summary>Server setting holding IAM's absolute http/https base URL.</summary>
        public const string BaseUrlSetting = "IamBaseUrl";

        /// <summary>The console's IAM base URL (<c>FrontendRuntime:BLOCKS_IAM_BASE_URL</c>); used when <see cref="BaseUrlSetting"/> is blank.</summary>
        public const string FrontendRuntimeKey = "BLOCKS_IAM_BASE_URL";

        /// <summary>The error item's message when neither setting holds a usable URL.</summary>
        public const string BaseUrlNotConfiguredMessage =
            "IAM base URL is not configured on the server (IamBaseUrl or FrontendRuntime:BLOCKS_IAM_BASE_URL).";

        /// <summary>Per IAM call, over the response headers and the capped body read.</summary>
        public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

        private static readonly IReadOnlyCollection<string> SupportedVersions = new[] { "v2" };

        private const string SourceBranch = "source";
        private const string ErrorsKey = "errors";
        private const string OrganizationIdKey = "organizationId";
        private const string UserIdKey = "userId";
        private const string ItemIdKey = "itemId";
        private const string RolesKey = "roles";
        private const string HttpStatusKey = "httpStatus";
        private const string OperationKey = "operation";
        private const string EmailKey = "email";
        private const string PageKey = "page";
        private const string PageSizeKey = "pageSize";
        private const string SortKey = "sort";
        private const string IamErrorCode = "iam_error";
        private const string UnreachableCode = "iam_unreachable";
        private const string UnreachableMessage = "IAM could not be reached.";
        private const string TimeoutMessage = "IAM did not answer within 30 seconds.";
        private const string UsersPath = "users";
        private const int MaxUserIdLength = 128;
        private const int MaxErrorEntries = 10;
        private const int MaxErrorLength = 300;

        /// <summary>The error item's message when the payload is not a JSON object after filling in values.</summary>
        public const string InvalidPayloadMessage = "The request payload is not a valid JSON object after filling in values.";

        private const string TokenUnavailableMessage =
            "Client credential token could not be obtained (missing or inactive credential, unreadable secret, or token request refused).";

        private static readonly HashSet<string> ReservedUserIds =
            new(StringComparer.OrdinalIgnoreCase) { "create", "activate", "deactivate", "access", "revoke-access" };

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IClientCredentialTokenService _clientCredentialTokenService;
        private readonly IWorkflowAuthService _workflowAuthService;
        private readonly IConfiguration _configuration;

        public ActionIamUserV2Node(
            IHttpClientFactory httpClientFactory,
            IClientCredentialTokenService clientCredentialTokenService,
            IWorkflowAuthService workflowAuthService,
            IConfiguration configuration)
        {
            _httpClientFactory = httpClientFactory;
            _clientCredentialTokenService = clientCredentialTokenService;
            _workflowAuthService = workflowAuthService;
            _configuration = configuration;
        }

        public override string NodeType => "iamUser";

        public override string Version => "v2";

        /// <summary>A new type: it exists only as v2; there is no v1.</summary>
        public IReadOnlyCollection<string> Versions => SupportedVersions;

        /// <summary>Primary handler of <see cref="HttpClientName"/>: a 3xx is returned as is, never followed.</summary>
        public static SocketsHttpHandler CreatePrimaryHandler() => new()
        {
            AllowAutoRedirect = false,
            UseCookies = false,
        };

        protected override async Task<NodeExecutionResult> ExecuteAsync(
            NodeExecutionContext context, ActionIamUserV2Parameters? nodeparameters)
        {
            var parameters = nodeparameters ?? new ActionIamUserV2Parameters();

            // StringEnumConverter binds any integer, so an undefined index reaches this point.
            if (!Enum.IsDefined(parameters.AuthenticationType))
                return NodeExecutionResult.Failed(NodeParameterShape.Fallback("authenticationType"));
            if (!Enum.IsDefined(parameters.Operation))
                return NodeExecutionResult.Failed(NodeParameterShape.Fallback(OperationKey));

            // An upstream that produced nothing is a pruned branch: do nothing. Nothing wired: run once.
            var standalone = context.InputItems.Count == 0 && !context.HasUpstream;
            var total = standalone ? 1 : context.InputItems.Count;
            var outputItems = new List<NodeOutputItem>();
            if (total == 0) return NodeExecutionResult.Successful(outputItems);

            var run = new IamRun(context, parameters, PerItemRequestLog.ForIamUser(context.Log, total), ReadBaseUrl());
            var failed = 0;
            for (var index = 0; index < total; index++)
            {
                // A reused failure needs no request, so a Worker shutdown is checked here too.
                context.CancellationToken.ThrowIfCancellationRequested();
                run.ItemIndex = index;
                var inputItem = standalone ? StandaloneInputItem(context) : context.InputItems[index];
                try
                {
                    outputItems.AddRange(await ProcessIamActionAsync(run, inputItem));
                }
                catch (IamItemException ex)
                {
                    failed++;
                    run.RequestLog.Failed(index, ex.Failure.Code);
                    outputItems.Add(ErrorItem(run, inputItem, ex.Failure));
                }
            }

            context.Log.Info(ExecutionLogStages.IamUserFinished, "IAM user action finished: {Ok} succeeded, {Failed} failed.",
                total - failed, failed);
            return NodeExecutionResult.Successful(outputItems);
        }

        /// <summary>
        /// One item, the same way for every operation: fill in the payload, pick the URL, send the request and
        /// turn IAM's answer into output items.
        /// </summary>
        private async Task<List<NodeOutputItem>> ProcessIamActionAsync(IamRun run, WorkflowItemExecutionEntity inputItem)
        {
            try
            {
                EnsureConfigured(run);
                var operation = run.Parameters.Operation;
                var payload = ResolvePayload(run, inputItem);
                // Checked before the token, so a bad URL ID never costs a token request.
                var pathUserId = PathUserId(operation, payload);

                // IAM pages users by a sort; newest first unless the payload says otherwise.
                if (operation == IamUserOperation.GetUsers && !payload.ContainsKey(SortKey))
                    payload[SortKey] = new JsonObject { ["property"] = "CreatedDate", ["isDescending"] = true };

                var (method, path) = GetUrl(operation, payload, pathUserId);
                var mutating = operation is not (IamUserOperation.GetUsers or IamUserOperation.GetUser);
                // Get User sends no body: its organizationId travels in the query.
                var body = method == HttpMethod.Get ? null : payload;

                await EnsureTokenAsync(run);
                var response = await SendRequestAsync(run, method, path, body, mutating);
                var root = ReadSuccessBody(response, mutating);
                return BuildOutput(run, inputItem, payload, pathUserId, root, response.Status);
            }
            catch (Exception ex) when (ex is not (IamItemException or OperationCanceledException))
            {
                // Never the raw text: it can quote a request value.
                throw new IamItemException(new IamFailure(IamErrorCode, "The item could not be processed."));
            }
        }

        // ---- configuration and payload ----------------------------------------------------------------

        /// <summary>
        /// IAM's base URL from server configuration only: the <see cref="BaseUrlSetting"/> setting, or
        /// <see cref="FrontendRuntimeKey"/> when that is blank. The node's saved <c>ApiBaseUrl</c> is ignored.
        /// Trimmed without a trailing '/'; null when it is not a usable absolute URL.
        /// </summary>
        private string? ReadBaseUrl()
        {
            var source = _configuration[BaseUrlSetting];
            if (string.IsNullOrWhiteSpace(source))
            {
                // As the console gets it: the environment variable first, then configuration.
                source = Environment.GetEnvironmentVariable($"FrontendRuntime__{FrontendRuntimeKey}");
                if (string.IsNullOrWhiteSpace(source)) source = _configuration[$"FrontendRuntime:{FrontendRuntimeKey}"];
            }

            var raw = (source ?? string.Empty).Trim().TrimEnd('/');
            if (raw.Length == 0 || raw.Contains('?', StringComparison.Ordinal) || raw.Contains('#', StringComparison.Ordinal)) return null;
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)) return null;
            var httpScheme = uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;
            return httpScheme && string.IsNullOrEmpty(uri.UserInfo) ? raw : null;
        }

        private static void EnsureConfigured(IamRun run)
        {
            if (run.Parameters.AuthenticationType == IamUserAuthenticationType.ClientCredential
                && string.IsNullOrWhiteSpace(run.Parameters.ClientId))
            {
                const string message = "Select a client credential for this node.";
                throw new IamItemException(new IamFailure("invalid_configuration", message, Errors: ErrorsOf("clientId", message)));
            }

            if (run.BaseUrl is null)
                throw new IamItemException(new IamFailure("invalid_configuration", BaseUrlNotConfiguredMessage));
        }

        /// <summary>
        /// The item's request: the payload template filled in for this item and parsed. Blank text and nulls (an
        /// empty row, or an expression that found nothing) are left out at every level, and text is trimmed.
        /// A blank payload is <c>{}</c>; anything that is not a JSON object fails the item without its text.
        /// </summary>
        private JsonObject ResolvePayload(IamRun run, WorkflowItemExecutionEntity item)
        {
            var template = run.Parameters.Payload;
            if (string.IsNullOrWhiteSpace(template)) return new JsonObject();

            var filled = ResolveJsonTemplate(template, item, run.Context);
            try
            {
                if (JsonNode.Parse(filled) is JsonObject parsed && Clean(parsed) is JsonObject payload) return payload;
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
            {
                // Not JSON, or a key given twice; never the text, which holds request values.
            }

            throw new IamItemException(new IamFailure("invalid_payload", InvalidPayloadMessage));
        }

        /// <summary>A detached copy without blank text or nulls; text trimmed. Null when nothing is left of a value.</summary>
        private static JsonNode? Clean(JsonNode? node)
        {
            switch (node)
            {
                case null:
                    return null;
                case JsonObject obj:
                    var cleanObject = new JsonObject();
                    foreach (var (key, value) in obj)
                    {
                        if (Clean(value) is { } kept) cleanObject[key] = kept;
                    }
                    return cleanObject;
                case JsonArray array:
                    return new JsonArray(array.Select(Clean).Where(entry => entry is not null).ToArray());
                default:
                    if (node.GetValueKind() == JsonValueKind.Null) return null;
                    if (node.GetValueKind() != JsonValueKind.String) return node.DeepClone();
                    var text = node.GetValue<string>().Trim();
                    return text.Length == 0 ? null : JsonValue.Create(text);
            }
        }

        /// <summary>
        /// The user ID that goes in the request URL (Get User's <c>userId</c>, Update User's <c>itemId</c>),
        /// checked so it can only name a user; null for the other operations, whose IDs IAM checks in the body.
        /// </summary>
        private static string? PathUserId(IamUserOperation operation, JsonObject payload)
        {
            var key = operation switch
            {
                IamUserOperation.GetUser => UserIdKey,
                IamUserOperation.UpdateUser => ItemIdKey,
                _ => null,
            };
            if (key is null) return null;

            var userId = TextOf(payload, key);
            if (userId.Length == 0) throw Invalid(key, "User ID is required.");
            if (userId.Length > MaxUserIdLength) throw Invalid(key, "User ID must be 128 characters or fewer.");
            if (ReservedUserIds.Contains(userId)) throw Invalid(key, "User ID cannot be an IAM route name.");
            // "." and ".." would be collapsed into another IAM route by the URL (Q1: A).
            if (userId.All(c => c == '.')) throw Invalid(key, "User ID cannot be made only of dots.");
            return userId;
        }

        /// <summary>A payload value as text: a string, or a number's JSON text; empty for anything else.</summary>
        private static string TextOf(JsonObject payload, string key) => payload[key] switch
        {
            JsonValue value when value.GetValueKind() == JsonValueKind.String => value.GetValue<string>(),
            JsonValue value when value.GetValueKind() == JsonValueKind.Number => value.ToJsonString(),
            _ => string.Empty,
        };

        private static int IntOf(JsonObject payload, string key, int fallback)
            => payload[key] is JsonValue value && value.GetValueKind() == JsonValueKind.Number && value.TryGetValue<int>(out var number)
                ? number
                : fallback;

        // ---- tokens -----------------------------------------------------------------------------------

        private async Task EnsureTokenAsync(IamRun run)
        {
            if (run.Token is not null) return;
            if (run.TokenFailure is not null) throw new IamItemException(run.TokenFailure);

            if (run.Parameters.AuthenticationType == IamUserAuthenticationType.BlocksAuthentication)
                await RequestDelegatedTokenAsync(run);
            else
                await RequestClientCredentialTokenAsync(run);

            // The Client Credential token call takes no cancellation token, so re-check after it.
            run.Context.CancellationToken.ThrowIfCancellationRequested();
        }

        private async Task RequestDelegatedTokenAsync(IamRun run)
        {
            string? token;
            try
            {
                // Delegated token only; never BlocksContext.OAuthToken.
                token = await _workflowAuthService.CreateBlocksAuthorizationTokenAsync(run.Context.CancellationToken);
            }
            catch (Exception) when (!run.Context.CancellationToken.IsCancellationRequested)
            {
                token = null;
            }

            if (string.IsNullOrWhiteSpace(token))
            {
                LogToken(run, obtained: false);
                run.TokenFailure = new IamFailure("no_delegated_token", NoDelegatedTokenException.ForCurrentRun().Message);
                throw new IamItemException(run.TokenFailure);
            }

            LogToken(run, obtained: true);
            run.Token = token;
        }

        private async Task RequestClientCredentialTokenAsync(IamRun run)
        {
            string? token;
            try
            {
                token = await _clientCredentialTokenService.GetTokenAsync(run.Parameters.ClientId, run.Context.TenantId);
            }
            catch (Exception) when (!run.Context.CancellationToken.IsCancellationRequested)
            {
                token = null; // e.g. the credential lookup failed; never the raw text
            }

            if (string.IsNullOrWhiteSpace(token))
            {
                LogToken(run, obtained: false);
                run.Token = null;
                run.TokenFailure = new IamFailure("token_unavailable", TokenUnavailableMessage);
                throw new IamItemException(run.TokenFailure);
            }

            LogToken(run, obtained: true);
            run.Token = token;
        }

        /// <summary>Whether a token was obtained, never the token itself.</summary>
        private static void LogToken(IamRun run, bool obtained)
        {
            if (obtained)
                run.Context.Log.Info(ExecutionLogStages.IamUserToken, "Access token obtained.");
            else
                run.Context.Log.Error(ExecutionLogStages.IamUserTokenFailed, "Access token request failed.");
        }

        // ---- operations -------------------------------------------------------------------------------

        /// <summary>
        /// The HTTP method and the path under <c>/api/iam/</c> for an operation. Only Get User is a GET (with the
        /// payload's organizationId as the query); every other operation POSTs the payload. Get User and Update
        /// User name the user in the URL by <paramref name="pathUserId"/>, already checked by <see cref="PathUserId"/>.
        /// Assign Roles' users/access replaces the user's roles in the organization with exactly these.
        /// </summary>
        private static (HttpMethod Method, string Path) GetUrl(IamUserOperation operation, JsonObject payload, string? pathUserId)
        {
            switch (operation)
            {
                case IamUserOperation.GetUsers: return (HttpMethod.Post, UsersPath);
                case IamUserOperation.GetUser:
                    var path = $"{UsersPath}/{Uri.EscapeDataString(pathUserId!)}";
                    var organizationId = TextOf(payload, OrganizationIdKey);
                    if (organizationId.Length > 0) path += $"?organizationId={Uri.EscapeDataString(organizationId)}";
                    return (HttpMethod.Get, path);
                case IamUserOperation.CreateUser: return (HttpMethod.Post, $"{UsersPath}/create");
                case IamUserOperation.UpdateUser: return (HttpMethod.Post, $"{UsersPath}/{Uri.EscapeDataString(pathUserId!)}");
                case IamUserOperation.ActivateUser: return (HttpMethod.Post, $"{UsersPath}/activate");
                case IamUserOperation.DeactivateUser: return (HttpMethod.Post, $"{UsersPath}/deactivate");
                case IamUserOperation.AssignRoles: return (HttpMethod.Post, $"{UsersPath}/access");
                case IamUserOperation.RevokeAccess: return (HttpMethod.Post, $"{UsersPath}/revoke-access");
                default: throw new ArgumentOutOfRangeException(nameof(operation));
            }
        }

        /// <summary>
        /// IAM's successful answer as output items. Get Users emits one item per user (or one empty summary);
        /// Get User emits the user (IAM's null <c>data</c> is not found, <c>{}</c> is out of scope); the mutations
        /// emit one success item.
        /// </summary>
        private static List<NodeOutputItem> BuildOutput(
            IamRun run, WorkflowItemExecutionEntity item, JsonObject payload, string? pathUserId, JsonObject root, int status)
        {
            switch (run.Parameters.Operation)
            {
                case IamUserOperation.GetUsers:
                    var page = IntOf(payload, PageKey, 0);
                    var pageSize = IntOf(payload, PageSizeKey, 10);
                    var totalCount = root["totalCount"] is JsonValue total && total.TryGetValue<long>(out var count) ? count : 0L;
                    var users = root["data"] as JsonArray ?? new JsonArray();
                    if (users.Count == 0)
                    {
                        var empty = new BsonDocument
                        {
                            { OperationKey, OperationName(run) },
                            { "users", new BsonArray() },
                            { "totalCount", totalCount },
                            { PageKey, page },
                            { PageSizeKey, pageSize },
                        };
                        return new List<NodeOutputItem> { OutputItem(run, item, empty) };
                    }
                    return users.Select(user =>
                    {
                        var document = user is JsonObject ? ToBson(user) : new BsonDocument("value", ToBsonValue(user));
                        document["_page"] = page;
                        document["_totalCount"] = totalCount;
                        return OutputItem(run, item, document);
                    }).ToList();

                case IamUserOperation.GetUser:
                    if (root["data"] is not JsonObject data)
                        throw new IamItemException(new IamFailure("user_not_found", "IAM found no user with this ID.", status));
                    if (data.Count == 0)
                        throw new IamItemException(new IamFailure("user_not_in_scope",
                            "The user is not in this organization, or the token cannot see it.", status));
                    return new List<NodeOutputItem> { OutputItem(run, item, ToBson(data)) };

                case IamUserOperation.CreateUser:
                    var createdId = root["itemId"] is JsonValue id && id.TryGetValue<string>(out var text) ? text : string.Empty;
                    var created = Success(run, createdId, payload, status);
                    created[EmailKey] = TextOf(payload, EmailKey);
                    return new List<NodeOutputItem> { OutputItem(run, item, created) };

                default:
                    // Update names the user by itemId (the URL ID); the others by the payload's userId.
                    var output = Success(run, pathUserId ?? TextOf(payload, UserIdKey), payload, status);
                    if (run.Parameters.Operation == IamUserOperation.AssignRoles)
                    {
                        var roles = payload[RolesKey] as JsonArray ?? new JsonArray();
                        output[RolesKey] = new BsonArray(roles
                            .OfType<JsonValue>()
                            .Where(role => role.GetValueKind() == JsonValueKind.String)
                            .Select(role => role.GetValue<string>()));
                    }
                    return new List<NodeOutputItem> { OutputItem(run, item, output) };
            }
        }

        // ---- HTTP -------------------------------------------------------------------------------------

        /// <summary>
        /// Sends one IAM request and maps every non-2xx answer to its error. A 401 under Client Credential gets
        /// one new token per run and one repeat of this request only; Blocks Authentication never repeats.
        /// </summary>
        private async Task<IamResponse> SendRequestAsync(IamRun run, HttpMethod method, string path, JsonObject? body, bool mutating)
        {
            var response = await SendOnceAsync(run, method, path, body, mutating);
            if (response.Status == 401
                && run.Parameters.AuthenticationType == IamUserAuthenticationType.ClientCredential
                && !run.RefreshUsed)
            {
                run.RefreshUsed = true;
                await RequestClientCredentialTokenAsync(run);
                run.Context.CancellationToken.ThrowIfCancellationRequested();
                response = await SendOnceAsync(run, method, path, body, mutating);
            }

            ThrowForStatus(response);
            return response;
        }

        private async Task<IamResponse> SendOnceAsync(IamRun run, HttpMethod method, string path, JsonObject? body, bool mutating)
        {
            var cancellation = run.Context.CancellationToken;
            cancellation.ThrowIfCancellationRequested();

            using var request = new HttpRequestMessage(method, new Uri($"{run.BaseUrl}/api/iam/{path}"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", run.Token);
            request.Headers.Add("x-blocks-key", run.Context.TenantId);
            if (body is not null)
                request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

            run.Client ??= _httpClientFactory.CreateClient(HttpClientName);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(run.Client.Timeout);

            run.RequestLog.Sending(run.ItemIndex);
            var started = Stopwatch.GetTimestamp();
            try
            {
                using var response = await run.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                var status = (int)response.StatusCode;
                var text = await ReadBodyAsync(response.Content, status, mutating, timeout.Token, cancellation);
                run.RequestLog.Response(run.ItemIndex, status, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                return new IamResponse(status, text);
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                throw new IamItemException(new IamFailure("iam_timeout", TimeoutMessage, OutcomeUnknown: mutating));
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or IamItemException))
            {
                // Connection or transport failure; never the raw text, which can name the host.
                throw new IamItemException(new IamFailure(UnreachableCode, UnreachableMessage, OutcomeUnknown: mutating));
            }
        }

        private static async Task<string> ReadBodyAsync(
            HttpContent content, int status, bool mutating, CancellationToken timeout, CancellationToken runCancellation)
        {
            // Only a lost 2xx answer to a mutation leaves the outcome unknown: any other status says what IAM did.
            var outcomeUnknown = mutating && IsSuccessStatus(status);
            try
            {
                return await WorkflowHttpResponseReader.ReadAsStringCappedAsync(content, WorkflowOutboundGuard.MaxResponseBytes, timeout);
            }
            catch (OperationCanceledException) when (!runCancellation.IsCancellationRequested)
            {
                throw new IamItemException(new IamFailure("iam_timeout", TimeoutMessage, status, OutcomeUnknown: outcomeUnknown));
            }
            catch (ResponseTooLargeException)
            {
                throw new IamItemException(new IamFailure("response_too_large", ResponseTooLargeException.DefaultMessage, status,
                    OutcomeUnknown: outcomeUnknown));
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException)
            {
                throw new IamItemException(new IamFailure(UnreachableCode, UnreachableMessage, status, OutcomeUnknown: outcomeUnknown));
            }
        }

        private static void ThrowForStatus(IamResponse response)
        {
            var status = response.Status;
            if (IsSuccessStatus(status)) return;

            var (code, message) = status switch
            {
                >= 300 and < 400 => (IamErrorCode, "IAM answered with a redirect, which this node does not follow."),
                400 => ("iam_bad_request", "IAM rejected the request."),
                401 => ("iam_unauthorized", "IAM did not accept the token."),
                403 => ("iam_forbidden", "IAM refused the request: the credential or user is not allowed to do this."),
                429 => ("iam_rate_limited", "IAM is limiting requests. Try again later."),
                _ => (IamErrorCode, "IAM returned an error."),
            };
            throw new IamItemException(new IamFailure(code, message, status, ErrorsFrom(response.Body)));
        }

        /// <summary>
        /// The 2xx body as a JSON object. Unreadable: <c>iam_error</c> (outcome unknown for a mutation). Non-empty
        /// <c>errors</c> or <c>isSuccess: false</c>: <c>iam_error</c> with those errors.
        /// </summary>
        private static JsonObject ReadSuccessBody(IamResponse response, bool mutating)
        {
            var root = TryParseObject(response.Body)
                ?? throw new IamItemException(new IamFailure(IamErrorCode, "IAM returned a response that could not be read.",
                    response.Status, OutcomeUnknown: mutating));

            var errors = ErrorsFrom(root);
            var refused = root["isSuccess"] is JsonValue success && success.TryGetValue<bool>(out var ok) && !ok;
            if (errors is not null || refused)
                throw new IamItemException(new IamFailure(IamErrorCode, "IAM reported an error.", response.Status, errors));
            return root;
        }

        private static JsonObject? TryParseObject(string text)
        {
            try
            {
                return JsonNode.Parse(text) as JsonObject;
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
            {
                return null;
            }
        }

        private static BsonDocument? ErrorsFrom(string body)
            => TryParseObject(body) is { } root ? ErrorsFrom(root) : null;

        /// <summary>IAM's <c>errors</c>, at most 10 entries of at most 300 characters; null when there are none.</summary>
        private static BsonDocument? ErrorsFrom(JsonObject root)
        {
            IEnumerable<KeyValuePair<string, JsonNode?>> entries = root[ErrorsKey] switch
            {
                JsonObject map => map,
                JsonArray list => list.Select((node, index) => new KeyValuePair<string, JsonNode?>(
                    index.ToString(CultureInfo.InvariantCulture), node)),
                JsonValue single when single.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) =>
                    new[] { new KeyValuePair<string, JsonNode?>("0", single) },
                _ => Array.Empty<KeyValuePair<string, JsonNode?>>(),
            };

            var errors = new BsonDocument();
            foreach (var (key, node) in entries.Take(MaxErrorEntries))
            {
                errors[Truncate(key)] = Truncate(node is JsonValue value && value.TryGetValue<string>(out var text)
                    ? text
                    : node?.ToJsonString() ?? string.Empty);
            }
            return errors.ElementCount > 0 ? errors : null;
        }

        private static string Truncate(string text) => text.Length <= MaxErrorLength ? text : text[..MaxErrorLength];

        private static bool IsSuccessStatus(int status) => status is >= 200 and < 300;

        // ---- output -----------------------------------------------------------------------------------

        private static BsonDocument Success(IamRun run, string userId, JsonObject payload, int status) => new()
        {
            { OperationKey, OperationName(run) },
            { "status", "success" },
            { UserIdKey, userId },
            { OrganizationIdKey, TextOf(payload, OrganizationIdKey) },
            { HttpStatusKey, status },
        };

        private static NodeOutputItem OutputItem(IamRun run, WorkflowItemExecutionEntity input, BsonDocument output, bool isError = false) => new()
        {
            Data = new NodeOutputItemData
            {
                Input = input.Data?.Output ?? new BsonDocument(),
                Output = output,
                // Saved parameters as written (clientId only, unresolved {{$VAR}} names): never a secret.
                Parameters = run.Context.Parameters,
            },
            Branch = SourceBranch,
            IsError = isError,
            ParentItemIds = string.IsNullOrEmpty(input.Id) ? new List<string>() : new List<string> { input.Id },
        };

        private static NodeOutputItem ErrorItem(IamRun run, WorkflowItemExecutionEntity input, IamFailure failure)
        {
            var output = new BsonDocument
            {
                { "error", true },
                { "message", failure.Message },
                { OperationKey, OperationName(run) },
                { "code", failure.Code },
            };
            if (failure.HttpStatus is { } status) output[HttpStatusKey] = status;
            if (failure.Errors is not null) output[ErrorsKey] = failure.Errors;
            if (failure.OutcomeUnknown) output["outcomeUnknown"] = true;
            return OutputItem(run, input, output, isError: true);
        }

        private static string OperationName(IamRun run)
        {
            var name = run.Parameters.Operation.ToString();
            return char.ToLowerInvariant(name[0]) + name[1..];
        }

        private static BsonDocument ToBson(JsonNode node) => BsonDocument.Parse(node.ToJsonString());

        private static BsonValue ToBsonValue(JsonNode? node)
            => node is null ? BsonNull.Value : BsonDocument.Parse($"{{\"v\":{node.ToJsonString()}}}")["v"];

        private static BsonDocument ErrorsOf(string key, string message) => new() { { key, message } };

        private static IamItemException Invalid(string key, string message)
            => new(new IamFailure("validation_failed", message, Errors: ErrorsOf(key, message)));

        private static WorkflowItemExecutionEntity StandaloneInputItem(NodeExecutionContext context) => new()
        {
            Id = string.Empty,
            WorkflowExecutionId = context.WorkflowExecutionId,
            TenantId = context.TenantId,
            NodeId = context.NodeId,
            NodeExecutionId = string.Empty,
            NodeName = string.Empty,
            Branch = SourceBranch,
            Data = new NodeOutputItemData(),
        };

        // ---- per-run state ----------------------------------------------------------------------------

        /// <summary>One run's state: token and request numbering. Never shared.</summary>
        private sealed class IamRun(NodeExecutionContext context, ActionIamUserV2Parameters parameters, PerItemRequestLog requestLog, string? baseUrl)
        {
            public NodeExecutionContext Context { get; } = context;
            public ActionIamUserV2Parameters Parameters { get; } = parameters;
            public PerItemRequestLog RequestLog { get; } = requestLog;
            public string? BaseUrl { get; } = baseUrl;
            public HttpClient? Client { get; set; }
            public int ItemIndex { get; set; }
            public string? Token { get; set; }
            public IamFailure? TokenFailure { get; set; }
            public bool RefreshUsed { get; set; }
        }

        private sealed record IamResponse(int Status, string Body);

        /// <summary>
        /// Why one item failed: its error code, a message without request values, and optionally IAM's HTTP
        /// status, IAM's (bounded) errors and whether a mutation's outcome is unknown.
        /// </summary>
        public sealed record IamFailure(
            string Code, string Message, int? HttpStatus = null, BsonDocument? Errors = null, bool OutcomeUnknown = false);

        /// <summary>Ends one item with an error item; the run continues with the next item. Never leaves the node.</summary>
        public sealed class IamItemException(IamFailure failure) : Exception(failure.Message)
        {
            public IamFailure Failure { get; } = failure;
        }
    }
}
