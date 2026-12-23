using System.Net;
using System.Text;
using Blocks.Genesis.Entities.Logic;
using FluentAssertions;
using Functions.DomainService.Nodes;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Tenants;
using Microsoft.Extensions.Configuration;
using MongoDB.Bson;
using Moq;
using Workflow.DomainService.Nodes;
using Workflow.DomainService.Services;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>
    /// The workflow "function" step: an HTTP call to the Function App Gateway. The project key is always the workflow's
    /// project, the user token goes only when the run has one, step headers cannot replace either, and a refused or
    /// slow call fails the step with a plain message.
    /// </summary>
    public sealed class WorkflowFunctionStepTests
    {
        private const string Tenant = "TENANT-1";
        private const string Gateway = "http://fn-gateway.test";
        private const string UserToken = "user-token-value";
        private const string FunctionId = "orders";
        private const string JsonType = "application/json";
        private const string OrdersRoute = "GET /orders/:id";
        private const string HeadersKey = "headers";

        private readonly FakeHandler _handler = new();
        private readonly Mock<IWorkflowAuthService> _auth = new();
        private readonly Mock<IFunctionAppTenantRepository> _tenants = new();
        private readonly Mock<IClientCredentialTokenService> _clientTokens = new();
        private readonly List<TimeSpan> _pauses = [];
        private string _gateway = Gateway;

        private ActionFunctionNode Node()
        {
            var factory = new Mock<IHttpClientFactory>();
            factory.Setup(f => f.CreateClient(FunctionGatewayCall.HttpClientName)).Returns(() => new HttpClient(_handler));
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { [ActionFunctionNode.PublicApiBaseUrlSetting] = _gateway })
                .Build();
            return new ActionFunctionNode(factory.Object, _auth.Object, configuration, _tenants.Object, _clientTokens.Object, (time, _) =>
            {
                _pauses.Add(time);
                return Task.CompletedTask;
            });
        }

        private void SignedIn(string? token) =>
            _auth.Setup(a => a.CreateBlocksAuthorizationTokenAsync(It.IsAny<CancellationToken>())).ReturnsAsync(token);

        private static NodeExecutionContext Context(BsonDocument parameters, BsonDocument? item = null) => new()
        {
            WorkflowExecutionId = "exec-1",
            NodeId = "node-1",
            TenantId = Tenant,
            Parameters = parameters,
            InputItems =
            [
                new WorkflowItemExecutionEntity
                {
                    Id = "item-1", WorkflowExecutionId = "exec-1", TenantId = Tenant, NodeId = "up", NodeExecutionId = "ne-1",
                    NodeName = "Up", Branch = "source", ParentItemIds = [], AncestorMap = [],
                    Data = new NodeOutputItemData { Output = item ?? new BsonDocument("orderId", 7) },
                },
            ],
            IterationCount = 1,
            WorkflowContext = [],
        };

        private static BsonDocument ById(string body = "item") => new() { { "functionId", FunctionId }, { "inputMode", body } };

        // ---- project switch ----

        [Fact]
        public async Task A_step_fails_without_calling_the_function_when_the_project_turned_function_steps_off()
        {
            SignedIn(null);
            _tenants.Setup(t => t.GetAsync(Tenant, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new FunctionAppTenantEntity { TenantId = Tenant, WorkflowStepEnabled = false });

            var result = await Node().RunAsync(Context(ById()));

            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Be(ActionFunctionNode.StepsOffMessage);
            _handler.Requests.Should().BeEmpty();
        }

        [Fact]
        public async Task A_step_runs_when_the_switch_is_on_or_the_project_has_no_record_yet()
        {
            SignedIn(null);
            _handler.Answer(HttpStatusCode.OK, "{}");
            _tenants.Setup(t => t.GetAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync((FunctionAppTenantEntity?)null);

            (await Node().RunAsync(Context(ById()))).IsSuccess.Should().BeTrue();
            _tenants.Setup(t => t.GetAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(new FunctionAppTenantEntity { TenantId = Tenant });
            (await Node().RunAsync(Context(ById()))).IsSuccess.Should().BeTrue();

            _handler.Requests.Should().HaveCount(2);
        }

        [Fact]
        public async Task A_step_fails_closed_when_the_switch_cannot_be_read()
        {
            SignedIn(null);
            _tenants.Setup(t => t.GetAsync(Tenant, It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("db down at secret-host"));

            var result = await Node().RunAsync(Context(ById()));

            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Be(ActionFunctionNode.StepSwitchUnreadableMessage).And.NotContain("secret-host");
            _handler.Requests.Should().BeEmpty();
        }

        // ---- request building ----

        [Fact]
        public async Task A_step_saved_before_v3_posts_the_input_item_to_the_function_id()
        {
            SignedIn(null);
            _handler.Answer(HttpStatusCode.OK, "{\"ok\":true}");

            var result = await Node().RunAsync(Context(new BsonDocument("functionId", FunctionId)));

            result.IsSuccess.Should().BeTrue();
            var sent = _handler.Requests.Single();
            sent.Method.Should().Be("POST");
            sent.Url.Should().Be($"{Gateway}/fn/v4/{FunctionId}");
            BsonDocument.Parse(sent.Body!)["orderId"].AsInt32.Should().Be(7);
        }

        [Fact]
        public async Task A_route_call_uses_the_route_method_and_fills_and_escapes_path_values()
        {
            SignedIn(null);
            _handler.Answer(HttpStatusCode.OK, "{}");
            var parameters = new BsonDocument
            {
                { "functionId", FunctionId }, { "route", OrdersRoute },
                { "pathParameters", new BsonDocument("id", "a b/{{$json.orderId}}") },
                { "queryParameters", new BsonDocument("full", "yes & more") },
            };

            await Node().RunAsync(Context(parameters));

            var sent = _handler.Requests.Single();
            sent.Method.Should().Be("GET");
            sent.Url.Should().Be($"{Gateway}/fn/v4/orders/a%20b%2F7?full=yes%20%26%20more");
            sent.Body.Should().BeNull("GET sends no body");
        }

        [Fact]
        public void A_path_value_that_would_climb_out_of_the_route_is_refused()
        {
            var act = () => FunctionCallRequestBuilder.Target(FunctionId, OrdersRoute, null, new Dictionary<string, string> { ["id"] = ".." });

            act.Should().Throw<FunctionCallSetupException>();
        }

        [Fact]
        public void A_missing_path_value_is_refused_with_its_name()
        {
            var act = () => FunctionCallRequestBuilder.Target(FunctionId, OrdersRoute, null, new Dictionary<string, string>());

            act.Should().Throw<FunctionCallSetupException>().WithMessage("*\"id\"*");
        }

        [Fact]
        public async Task The_step_cannot_set_the_project_key_or_the_token_header()
        {
            SignedIn(null);
            foreach (var name in new[] { FunctionCallRequestBuilder.KeyHeader, FunctionCallRequestBuilder.AuthorizationHeader })
            {
                var parameters = ById();
                parameters[HeadersKey] = new BsonDocument(name, "other");

                var result = await Node().RunAsync(Context(parameters));

                result.IsSuccess.Should().BeFalse();
                result.ErrorMessage.Should().Contain("set by Blocks");
            }
            _handler.Requests.Should().BeEmpty("nothing is sent with a refused header");
        }

        [Fact]
        public void Platform_and_cookie_headers_are_refused()
        {
            foreach (var name in new[] { "x-fn-route", "Cookie", "Host", "Origin", "Referer", "Sec-Fetch-Site", "sec-fetch-mode" })
            {
                var act = () => FunctionCallRequestBuilder.Headers(new Dictionary<string, string> { [name] = "v" });
                act.Should().Throw<FunctionCallSetupException>(name);
            }
        }

        [Fact]
        public void The_project_key_is_always_the_workflow_project_even_if_a_header_tries_to_change_it()
        {
            var call = new FunctionCallRequest(new Uri(Gateway + "/fn/v4/x"), "POST",
                new Dictionary<string, string> { ["X-Blocks-Key"] = "OTHER", [FunctionCallRequestBuilder.AuthorizationHeader] = "Bearer stolen" }, null, null, Tenant, 60);

            using var request = FunctionGatewayCall.Build(call);

            request.Headers.GetValues(FunctionCallRequestBuilder.KeyHeader).Should().Equal(Tenant);
            request.Headers.Contains(FunctionCallRequestBuilder.AuthorizationHeader).Should().BeFalse("no user token means no Authorization header");
        }

        [Fact]
        public async Task Extra_headers_are_sent_and_the_project_key_is_the_workflow_tenant()
        {
            SignedIn(null);
            _handler.Answer(HttpStatusCode.OK, "{}");
            var parameters = ById();
            parameters[HeadersKey] = new BsonDocument("x-trace", "t-1");

            await Node().RunAsync(Context(parameters));

            var sent = _handler.Requests.Single();
            sent.Headers["x-trace"].Should().Be("t-1");
            sent.Headers[FunctionCallRequestBuilder.KeyHeader].Should().Be(Tenant);
        }

        // ---- user token ----

        [Fact]
        public async Task The_starting_users_token_goes_as_bearer()
        {
            SignedIn(UserToken);
            _handler.Answer(HttpStatusCode.OK, "{}");

            await Node().RunAsync(Context(ById()));

            _handler.Requests.Single().Headers[FunctionCallRequestBuilder.AuthorizationHeader].Should().Be("Bearer " + UserToken);
        }

        [Fact]
        public async Task A_run_without_a_signed_in_user_sends_no_token()
        {
            SignedIn(null);
            _handler.Answer(HttpStatusCode.OK, "{}");

            await Node().RunAsync(Context(ById()));

            _handler.Requests.Single().Headers.Should().NotContainKey(FunctionCallRequestBuilder.AuthorizationHeader);
        }

        // ---- client credential (runs started by an event or a schedule) ----

        private const string ClientId = "client-1";
        private const string ClientToken = "client-token-value";

        private static BsonDocument ByClient(string clientId = ClientId) => new()
        {
            { "functionId", FunctionId }, { "authenticationType", ActionFunctionNode.ClientCredentialMode }, { "clientId", clientId },
        };

        [Fact]
        public async Task Client_mode_sends_the_client_token_for_every_item_and_asks_once()
        {
            SignedIn(null);
            _clientTokens.Setup(c => c.GetTokenAsync(ClientId, Tenant)).ReturnsAsync(ClientToken);
            _handler.Answers(Answer(HttpStatusCode.OK), Answer(HttpStatusCode.OK));
            var one = Context(ByClient());
            var two = new NodeExecutionContext
            {
                WorkflowExecutionId = "exec-1", NodeId = "node-1", TenantId = Tenant, Parameters = one.Parameters,
                InputItems = [one.InputItems[0], one.InputItems[0]], IterationCount = 2, WorkflowContext = [],
            };

            (await Node().RunAsync(two)).IsSuccess.Should().BeTrue();

            _handler.Requests.Select(r => r.Headers[FunctionCallRequestBuilder.AuthorizationHeader]).Should().Equal("Bearer " + ClientToken, "Bearer " + ClientToken);
            _clientTokens.Verify(c => c.GetTokenAsync(ClientId, Tenant), Times.Once);
        }

        [Fact]
        public async Task Client_mode_without_a_client_fails_and_sends_nothing()
        {
            SignedIn(UserToken);

            var result = await Node().RunAsync(Context(ByClient(" ")));

            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Be(ActionFunctionNode.NoClientMessage);
            _handler.Requests.Should().BeEmpty();
        }

        [Fact]
        public async Task Client_mode_without_a_token_fails_and_never_falls_back_to_no_token_or_the_user()
        {
            SignedIn(UserToken);
            _clientTokens.Setup(c => c.GetTokenAsync(ClientId, Tenant)).ReturnsAsync((string?)null);

            var result = await Node().RunAsync(Context(ByClient()));

            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Be(ActionFunctionNode.NoClientTokenMessage);
            _handler.Requests.Should().BeEmpty();
        }

        [Fact]
        public async Task Client_mode_FN_ACCESS_CHANGED_retries_once_with_a_fresh_client_token()
        {
            _clientTokens.SetupSequence(c => c.GetTokenAsync(ClientId, Tenant)).ReturnsAsync(ClientToken).ReturnsAsync("fresh-client-token");
            _handler.Answers(Answer(HttpStatusCode.Unauthorized, AccessChangedBody), Answer(HttpStatusCode.OK));

            (await Node().RunAsync(Context(ByClient()))).IsSuccess.Should().BeTrue();

            _auth.Verify(a => a.InvalidateDelegatedToken(), Times.Never);
            _handler.Requests.Select(r => r.Headers[FunctionCallRequestBuilder.AuthorizationHeader]).Should().Equal("Bearer " + ClientToken, "Bearer fresh-client-token");
        }

        [Fact]
        public async Task User_mode_never_asks_for_a_client_token()
        {
            SignedIn(UserToken);
            _handler.Answer(HttpStatusCode.OK, "{}");
            var parameters = ById();
            parameters.Add("clientId", ClientId);

            await Node().RunAsync(Context(parameters));

            _handler.Requests.Single().Headers[FunctionCallRequestBuilder.AuthorizationHeader].Should().Be("Bearer " + UserToken);
            _clientTokens.VerifyNoOtherCalls();
        }

        // ---- answers ----

        [Fact]
        public async Task A_2xx_answer_gives_status_safe_headers_and_the_parsed_body()
        {
            SignedIn(null);
            _handler.Answer(HttpStatusCode.Created, "{\"id\":5}", ("x-request-id", "r-1"), ("set-cookie", "s=1"));

            var result = await Node().RunAsync(Context(ById()));

            var output = result.OutputItems.Single().Data.Output.AsBsonDocument;
            output["status"].AsInt32.Should().Be(201);
            output["body"]["id"].AsInt32.Should().Be(5);
            output[HeadersKey].AsBsonDocument.Names.Should().Contain("x-request-id").And.NotContain("set-cookie");
        }

        [Fact]
        public async Task A_text_answer_is_kept_as_text()
        {
            SignedIn(null);
            _handler.Answer(HttpStatusCode.OK, "plain words");

            var result = await Node().RunAsync(Context(ById()));

            result.OutputItems.Single().Data.Output["body"].AsString.Should().Be("plain words");
        }

        [Fact]
        public async Task A_function_error_fails_the_step_with_its_message_code_and_fix()
        {
            SignedIn(UserToken);
            _handler.Answer(HttpStatusCode.BadRequest, "{\"code\":\"BAD_ORDER\",\"message\":\"Order is closed.\",\"fix\":\"Open it first.\"}");

            var result = await Node().RunAsync(Context(ById()));

            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Be("The function answered 400. Order is closed. (BAD_ORDER). Fix: Open it first.");
        }

        [Fact]
        public async Task A_401_without_a_signed_in_user_says_the_function_needs_one()
        {
            SignedIn(null);
            _handler.Answer(HttpStatusCode.Unauthorized, "{\"code\":\"FN_NO_TOKEN\",\"message\":\"This function needs a login token.\"}");

            var result = await Node().RunAsync(Context(ById()));

            result.ErrorMessage.Should().Be(FunctionCallResponse.NeedsSignedInCaller(401));
        }

        [Fact]
        public async Task A_403_for_a_signed_in_user_says_a_role_or_permission_is_missing()
        {
            SignedIn(UserToken);
            _handler.Answer(HttpStatusCode.Forbidden, "{\"code\":\"FN_FORBIDDEN\",\"message\":\"Missing permission.\"}");

            var result = await Node().RunAsync(Context(ById()));

            result.ErrorMessage.Should().StartWith(FunctionCallResponse.MissingAccess);
        }

        [Fact]
        public async Task A_function_timeout_answer_names_the_functions_own_limit_and_is_not_retried()
        {
            SignedIn(null);
            _handler.Answer(HttpStatusCode.GatewayTimeout, "{\"code\":\"FN_TIMEOUT\",\"message\":\"The call did not finish within 30 s.\"}");

            var result = await Node().RunAsync(Context(ById()));

            result.ErrorMessage.Should().StartWith("The function stopped after its own limit (30 s).").And.NotContain("did not answer within");
            _handler.Requests.Should().ContainSingle("the work may have run, so a timeout is never retried");
        }

        [Fact]
        public async Task A_function_timeout_answer_without_a_number_says_its_own_time_limit()
        {
            SignedIn(null);
            _handler.Answer(HttpStatusCode.GatewayTimeout, "{\"code\":\"FN_TIMEOUT\",\"message\":\"Too slow.\"}");

            var result = await Node().RunAsync(Context(ById()));

            result.ErrorMessage.Should().StartWith("The function stopped after its own time limit.");
        }

        [Fact]
        public async Task No_answer_within_the_wait_time_fails_with_the_wait_message()
        {
            SignedIn(null);
            _handler.Delay = TimeSpan.FromSeconds(10);
            var parameters = ById();
            parameters["timeoutSeconds"] = 1;

            var result = await Node().RunAsync(Context(parameters));

            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Be(FunctionCallResponse.Timeout(1)).And.Contain("ctx.queue.add");
        }

        // ---- idempotency key ----

        [Fact]
        public async Task Every_call_carries_an_idempotency_key_of_run_node_and_item_index()
        {
            SignedIn(null);
            _handler.Answer(HttpStatusCode.OK, "{}");
            await Node().RunAsync(Context(ById()));

            _handler.Requests.Single().Headers[FunctionGatewayCall.IdempotencyKeyHeader].Should().Be("exec-1:node-1:0");
        }

        [Fact]
        public async Task The_key_is_the_same_on_every_try_and_a_step_header_cannot_replace_it()
        {
            SignedIn(null);
            _handler.Answers(Answer(HttpStatusCode.ServiceUnavailable), Answer(HttpStatusCode.OK));
            var parameters = ById();
            parameters[HeadersKey] = new BsonDocument("Idempotency-Key", "mine");

            var result = await Node().RunAsync(Context(parameters));

            result.IsSuccess.Should().BeTrue();
            _handler.Requests.Select(r => r.Headers[FunctionGatewayCall.IdempotencyKeyHeader]).Should().Equal("exec-1:node-1:0", "exec-1:node-1:0");
        }

        [Fact]
        public async Task Each_input_item_gets_its_own_key()
        {
            SignedIn(null);
            _handler.Answer(HttpStatusCode.OK, "{}");
            var first = Context(ById());
            var second = new WorkflowItemExecutionEntity
            {
                Id = "item-2", WorkflowExecutionId = "exec-1", TenantId = Tenant, NodeId = "up", NodeExecutionId = "ne-1",
                NodeName = "Up", Branch = "source", ParentItemIds = [], AncestorMap = [], Data = new NodeOutputItemData { Output = new BsonDocument("orderId", 8) },
            };
            var two = new NodeExecutionContext
            {
                WorkflowExecutionId = "exec-1", NodeId = "node-1", TenantId = Tenant, Parameters = first.Parameters,
                InputItems = [first.InputItems[0], second], IterationCount = 2, WorkflowContext = [],
            };

            await Node().RunAsync(two);

            _handler.Requests.Select(r => r.Headers[FunctionGatewayCall.IdempotencyKeyHeader]).Should().Equal("exec-1:node-1:0", "exec-1:node-1:1");
        }

        // ---- retries ----

        private static (HttpStatusCode Status, string Body, (string Name, string Value)[] Headers) Answer(
            HttpStatusCode status, string body = "{}", params (string Name, string Value)[] headers) => (status, body, headers);

        [Theory]
        [InlineData(HttpStatusCode.TooManyRequests)]
        [InlineData(HttpStatusCode.BadGateway)]
        [InlineData(HttpStatusCode.ServiceUnavailable)]
        public async Task A_short_outage_is_retried_with_a_1_s_then_2_s_pause_and_the_step_then_succeeds(HttpStatusCode outage)
        {
            SignedIn(null);
            _handler.Answers(Answer(outage), Answer(outage), Answer(HttpStatusCode.OK, "{\"ok\":true}"));

            var result = await Node().RunAsync(Context(ById()));

            result.IsSuccess.Should().BeTrue();
            _handler.Requests.Should().HaveCount(3);
            _pauses.Should().Equal(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2));
        }

        [Fact]
        public async Task A_waking_function_504_is_retried()
        {
            SignedIn(null);
            _handler.Answers(Answer(HttpStatusCode.GatewayTimeout, "{\"code\":\"FN_WAKING\"}"), Answer(HttpStatusCode.OK));

            (await Node().RunAsync(Context(ById()))).IsSuccess.Should().BeTrue();
            _handler.Requests.Should().HaveCount(2);
        }

        [Fact]
        public async Task It_stops_after_three_tries_and_the_step_fails_with_the_last_answer()
        {
            SignedIn(null);
            _handler.Answer(HttpStatusCode.BadGateway, "{\"code\":\"X\",\"message\":\"Bad gateway.\"}");

            var result = await Node().RunAsync(Context(ById()));

            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().StartWith("The function answered 502.");
            _handler.Requests.Should().HaveCount(3);
            _pauses.Should().Equal(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2));
        }

        [Theory]
        [InlineData(HttpStatusCode.BadRequest)]
        [InlineData(HttpStatusCode.Unauthorized)]
        [InlineData(HttpStatusCode.Forbidden)]
        [InlineData(HttpStatusCode.NotFound)]
        [InlineData(HttpStatusCode.Conflict)]
        [InlineData(HttpStatusCode.InternalServerError)]
        public async Task Other_failures_are_never_retried(HttpStatusCode status)
        {
            SignedIn(UserToken);
            _handler.Answer(status, "{}");

            var result = await Node().RunAsync(Context(ById()));

            result.IsSuccess.Should().BeFalse();
            _handler.Requests.Should().ContainSingle();
            _pauses.Should().BeEmpty();
        }

        [Fact]
        public async Task Retry_After_in_seconds_sets_the_pause()
        {
            SignedIn(null);
            _handler.Answers(Answer(HttpStatusCode.TooManyRequests, "{}", ("Retry-After", "7")), Answer(HttpStatusCode.OK));

            (await Node().RunAsync(Context(ById()))).IsSuccess.Should().BeTrue();

            _pauses.Should().Equal(TimeSpan.FromSeconds(7));
        }

        [Fact]
        public async Task A_Retry_After_that_does_not_fit_in_the_step_wait_time_ends_the_step_without_waiting()
        {
            SignedIn(null);
            _handler.Answer(HttpStatusCode.ServiceUnavailable, "{}", ("Retry-After", "30"));
            var parameters = ById();
            parameters["timeoutSeconds"] = 10;

            var result = await Node().RunAsync(Context(parameters));

            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().StartWith("The function answered 503.");
            _handler.Requests.Should().ContainSingle();
            _pauses.Should().BeEmpty();
        }

        [Fact]
        public async Task The_pauses_together_stay_inside_the_step_wait_time()
        {
            SignedIn(null);
            _handler.Answer(HttpStatusCode.ServiceUnavailable, "{}", ("Retry-After", "4"));
            var parameters = ById();
            parameters["timeoutSeconds"] = 10;

            await Node().RunAsync(Context(parameters));

            _handler.Requests.Should().HaveCount(3, "4 s + 4 s do not fill the 10 s wait, so the third try may start");
            _pauses.Should().Equal(TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(4));
            var tight = ById();
            tight["timeoutSeconds"] = 8;
            _handler.Requests.Clear();
            _pauses.Clear();

            await Node().RunAsync(Context(tight));

            _handler.Requests.Should().HaveCount(2, "after 4 s a second pause of 4 s would use up the whole 8 s wait");
        }

        [Fact]
        public void The_pause_follows_Retry_After_as_a_date_and_falls_back_to_1_2_4_seconds()
        {
            var answer = new FunctionCallAnswer(503, new Dictionary<string, string>(), string.Empty);

            FunctionGatewayCall.PauseBefore(answer, 1).Should().Be(TimeSpan.FromSeconds(1));
            FunctionGatewayCall.PauseBefore(answer, 2).Should().Be(TimeSpan.FromSeconds(2));
            FunctionGatewayCall.PauseBefore(answer, 3).Should().Be(TimeSpan.FromSeconds(4));
            var past = new FunctionCallAnswer(503, new Dictionary<string, string> { ["retry-after"] = "Wed, 21 Oct 2015 07:28:00 GMT" }, string.Empty);
            FunctionGatewayCall.PauseBefore(past, 1).Should().Be(TimeSpan.Zero);
            var junk = new FunctionCallAnswer(503, new Dictionary<string, string> { ["retry-after"] = "soon" }, string.Empty);
            FunctionGatewayCall.PauseBefore(junk, 2).Should().Be(TimeSpan.FromSeconds(2));
        }

        // ---- access changed during the run ----

        private const string AccessChangedBody = "{\"code\":\"FN_ACCESS_CHANGED\",\"message\":\"The user's access changed after this token was issued.\"}";

        [Fact]
        public async Task FN_ACCESS_CHANGED_drops_the_cached_token_and_retries_once_with_a_fresh_one()
        {
            _auth.SetupSequence(a => a.CreateBlocksAuthorizationTokenAsync(It.IsAny<CancellationToken>())).ReturnsAsync(UserToken).ReturnsAsync("fresh-token");
            _handler.Answers(Answer(HttpStatusCode.Unauthorized, AccessChangedBody), Answer(HttpStatusCode.OK, "{\"ok\":1}"));

            var result = await Node().RunAsync(Context(ById()));

            result.IsSuccess.Should().BeTrue();
            _auth.Verify(a => a.InvalidateDelegatedToken(), Times.Once);
            _handler.Requests.Select(r => r.Headers[FunctionCallRequestBuilder.AuthorizationHeader]).Should().Equal("Bearer " + UserToken, "Bearer fresh-token");
            _pauses.Should().BeEmpty("a token refresh needs no pause");
        }

        [Fact]
        public async Task A_fresh_token_is_used_for_the_next_items_too()
        {
            _auth.SetupSequence(a => a.CreateBlocksAuthorizationTokenAsync(It.IsAny<CancellationToken>())).ReturnsAsync(UserToken).ReturnsAsync("fresh-token");
            _handler.Answers(Answer(HttpStatusCode.Unauthorized, AccessChangedBody), Answer(HttpStatusCode.OK), Answer(HttpStatusCode.OK));
            var first = Context(ById());
            var two = new NodeExecutionContext
            {
                WorkflowExecutionId = "exec-1", NodeId = "node-1", TenantId = Tenant, Parameters = first.Parameters,
                InputItems = [first.InputItems[0], first.InputItems[0]], IterationCount = 2, WorkflowContext = [],
            };

            (await Node().RunAsync(two)).IsSuccess.Should().BeTrue();

            _handler.Requests.Select(r => r.Headers[FunctionCallRequestBuilder.AuthorizationHeader]).Should().Equal("Bearer " + UserToken, "Bearer fresh-token", "Bearer fresh-token");
        }

        [Fact]
        public async Task When_IAM_gives_no_fresh_token_the_step_fails_with_the_plain_access_text()
        {
            _auth.SetupSequence(a => a.CreateBlocksAuthorizationTokenAsync(It.IsAny<CancellationToken>())).ReturnsAsync(UserToken).ReturnsAsync((string?)null);
            _handler.Answer(HttpStatusCode.Unauthorized, AccessChangedBody);

            var result = await Node().RunAsync(Context(ById()));

            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Be("The user's access changed; the step can't run as that user any more.");
            _handler.Requests.Should().ContainSingle();
        }

        [Fact]
        public async Task When_the_fresh_token_is_refused_too_the_step_fails_with_the_plain_access_text_after_one_retry()
        {
            _auth.SetupSequence(a => a.CreateBlocksAuthorizationTokenAsync(It.IsAny<CancellationToken>())).ReturnsAsync(UserToken).ReturnsAsync("fresh-token").ReturnsAsync("third");
            _handler.Answer(HttpStatusCode.Unauthorized, AccessChangedBody);

            var result = await Node().RunAsync(Context(ById()));

            result.ErrorMessage.Should().Be(FunctionCallResponse.AccessChanged);
            _handler.Requests.Should().HaveCount(2, "one retry with a fresh token, never more");
        }

        [Fact]
        public async Task A_run_without_a_user_does_not_try_to_refresh_a_token()
        {
            SignedIn(null);
            _handler.Answer(HttpStatusCode.Unauthorized, AccessChangedBody);

            var result = await Node().RunAsync(Context(ById()));

            result.ErrorMessage.Should().Be(FunctionCallResponse.NeedsSignedInCaller(401));
            _auth.Verify(a => a.InvalidateDelegatedToken(), Times.Never);
            _handler.Requests.Should().ContainSingle();
        }

        [Fact]
        public void The_wait_time_defaults_to_60_and_allows_1_to_120_seconds()
        {
            FunctionCallRequestBuilder.TimeoutOf(null).Should().Be(60);
            FunctionCallRequestBuilder.TimeoutOf(120).Should().Be(120);
            ((Action)(() => FunctionCallRequestBuilder.TimeoutOf(121))).Should().Throw<FunctionCallSetupException>();
            ((Action)(() => FunctionCallRequestBuilder.TimeoutOf(0))).Should().Throw<FunctionCallSetupException>();
        }

        [Fact]
        public async Task Without_a_gateway_address_the_step_fails_and_sends_nothing()
        {
            _gateway = string.Empty;

            var result = await Node().RunAsync(Context(ById()));

            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Contain("not set up");
            _handler.Requests.Should().BeEmpty();
        }

        [Fact]
        public void The_url_is_the_public_api_host_plus_fn_v4()
        {
            var url = FunctionCallRequestBuilder.Url("http://fn-gateway.test/ignored/path", new FunctionCallTarget("POST", "/a"), string.Empty);

            url.ToString().Should().Be("http://fn-gateway.test/fn/v4/a");
        }

        [Fact]
        public void The_node_runs_steps_saved_as_v1_v2_and_v3()
            => ((INodeExecutor)Node()).Versions.Should().BeEquivalentTo("v1", "v2", "v3");

        private sealed record SentRequest(string Method, string Url, Dictionary<string, string> Headers, string? Body);

        private sealed class FakeHandler : HttpMessageHandler
        {
            private HttpStatusCode _status = HttpStatusCode.OK;
            private string _body = "{}";
            private (string Name, string Value)[] _headers = [];

            public List<SentRequest> Requests { get; } = [];
            public TimeSpan Delay { get; set; } = TimeSpan.Zero;

            private readonly Queue<(HttpStatusCode Status, string Body, (string Name, string Value)[] Headers)> _queue = new();

            public void Answer(HttpStatusCode status, string body, params (string Name, string Value)[] headers)
            {
                _status = status;
                _body = body;
                _headers = headers;
            }

            /// <summary>The next answers, one per call; the last one repeats once the list is used up.</summary>
            public void Answers(params (HttpStatusCode Status, string Body, (string Name, string Value)[] Headers)[] answers)
            {
                foreach (var answer in answers) _queue.Enqueue(answer);
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
                var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
                Requests.Add(new SentRequest(request.Method.Method, request.RequestUri!.AbsoluteUri, headers, body));
                if (Delay > TimeSpan.Zero) await Task.Delay(Delay, cancellationToken);

                if (_queue.Count > 0) (_status, _body, _headers) = _queue.Count == 1 ? _queue.Peek() : _queue.Dequeue();
                var response = new HttpResponseMessage(_status) { Content = new StringContent(_body, Encoding.UTF8, JsonType) };
                foreach (var (name, value) in _headers) response.Headers.TryAddWithoutValidation(name, value);
                return response;
            }
        }
    }
}
