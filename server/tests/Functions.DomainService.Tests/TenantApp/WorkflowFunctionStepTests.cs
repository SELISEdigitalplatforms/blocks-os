using System.Net;
using System.Text;
using Blocks.Genesis.Entities.Logic;
using FluentAssertions;
using Functions.DomainService.Nodes;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Tenants;
using Microsoft.Extensions.Options;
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
        private string _gateway = Gateway;

        private ActionFunctionNode Node()
        {
            var factory = new Mock<IHttpClientFactory>();
            factory.Setup(f => f.CreateClient(FunctionGatewayCall.HttpClientName)).Returns(() => new HttpClient(_handler));
            var options = Options.Create(new FunctionAppOptions { Gateway = { BaseUrl = _gateway } });
            return new ActionFunctionNode(factory.Object, _auth.Object, options, _tenants.Object);
        }

        private void SignedIn(string? token) =>
            _auth.Setup(a => a.CreateBlocksAuthorizationTokenAsync(It.IsAny<CancellationToken>())).ReturnsAsync(token);

        private static NodeExecutionContext Context(BsonDocument parameters, BsonDocument? item = null) => new()
        {
            WorkflowExecutionId = "exec-1",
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
            sent.Url.Should().Be($"{Gateway}/api/fn/{FunctionId}");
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
            sent.Url.Should().Be($"{Gateway}/api/fn/orders/a%20b%2F7?full=yes%20%26%20more");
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
            foreach (var name in new[] { "x-fn-route", "Cookie", "Host" })
            {
                var act = () => FunctionCallRequestBuilder.Headers(new Dictionary<string, string> { [name] = "v" });
                act.Should().Throw<FunctionCallSetupException>(name);
            }
        }

        [Fact]
        public void The_project_key_is_always_the_workflow_project_even_if_a_header_tries_to_change_it()
        {
            var call = new FunctionCallRequest(new Uri(Gateway + "/api/fn/x"), "POST",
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
        public async Task A_runtime_timeout_answer_gives_the_wait_message()
        {
            SignedIn(null);
            _handler.Answer(HttpStatusCode.GatewayTimeout, "{\"code\":\"FN_TIMEOUT\",\"message\":\"Too slow.\"}");

            var result = await Node().RunAsync(Context(ById()));

            result.ErrorMessage.Should().Be(FunctionCallResponse.Timeout(60));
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
        public void The_url_keeps_only_the_gateway_host()
        {
            var url = FunctionCallRequestBuilder.Url("http://fn-gateway.test/ignored/path", new FunctionCallTarget("POST", "/a"), string.Empty);

            url.ToString().Should().Be("http://fn-gateway.test/api/fn/a");
        }

        [Fact]
        public void The_node_runs_steps_saved_as_v3_and_the_legacy_node_v1_v2()
        {
            ((INodeExecutor)Node()).Versions.Should().BeEquivalentTo("v3");
            var factory = new Mock<IHttpClientFactory>();
            ((INodeExecutor)new ActionFunctionLegacyNode(factory.Object, _auth.Object, Options.Create(new FunctionAppOptions()), _tenants.Object)).Versions
                .Should().BeEquivalentTo("v1", "v2");
        }

        private sealed record SentRequest(string Method, string Url, Dictionary<string, string> Headers, string? Body);

        private sealed class FakeHandler : HttpMessageHandler
        {
            private HttpStatusCode _status = HttpStatusCode.OK;
            private string _body = "{}";
            private (string Name, string Value)[] _headers = [];

            public List<SentRequest> Requests { get; } = [];
            public TimeSpan Delay { get; set; } = TimeSpan.Zero;

            public void Answer(HttpStatusCode status, string body, params (string Name, string Value)[] headers)
            {
                _status = status;
                _body = body;
                _headers = headers;
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
                var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
                Requests.Add(new SentRequest(request.Method.Method, request.RequestUri!.AbsoluteUri, headers, body));
                if (Delay > TimeSpan.Zero) await Task.Delay(Delay, cancellationToken);

                var response = new HttpResponseMessage(_status) { Content = new StringContent(_body, Encoding.UTF8, JsonType) };
                foreach (var (name, value) in _headers) response.Headers.TryAddWithoutValidation(name, value);
                return response;
            }
        }
    }
}
