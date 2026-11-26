using System.Net;
using System.Text;
using Blocks.Genesis.Entities.Logic;
using FluentAssertions;
using Logic.TestSupport;
using Microsoft.Extensions.Configuration;
using MongoDB.Bson;
using Moq;
using Workflow.DomainService.Entities;
using Workflow.DomainService.Logging;
using Workflow.DomainService.Nodes;
using Workflow.DomainService.Nodes.ActionDataV1;
using Workflow.DomainService.Nodes.ActionHttpRequestV1;
using Workflow.DomainService.Services;

namespace Workflow.DomainService.Tests
{
    /// <summary>
    /// The Data Action node's REST mode end to end against a stub gateway: request shape (H6, H8–H11, H16, C12, C16),
    /// outputs (H7, C13), per-item failures (C3, C5–C8, C10, C11), the unchanged modes (C9, C14) and what the logs
    /// may hold (C15).
    /// </summary>
    public sealed class ActionDataV1RestNodeTests : IDisposable
    {
        private const string TenantId = "t1";
        private const string Base = "https://api.example";
        private const string Gateway = Base + "/data/v4/gateway";
        private const string Secret = "zz-secret-4711";

        private readonly Mock<IClientCredentialTokenService> _tokens = new();
        private readonly Mock<IWorkflowAuthService> _auth = new();
        private readonly Mock<IHttpClientFactory> _factory = new();
        private readonly CapturingLogger<ActionDataV1Node> _logger = new();
        private readonly CapturingLogger<WorkflowExecutionLogger> _executionLogger = new();
        private RestHandler _handler = new();
        private TimeSpan? _clientTimeout;

        public ActionDataV1RestNodeTests()
        {
            TestBlocksContext.Clear();
            _tokens.Setup(s => s.GetTokenAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync("cc-token");
            _auth.Setup(a => a.CreateBlocksAuthorizationTokenAsync(It.IsAny<CancellationToken>())).ReturnsAsync("delegated-token");
            _factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() =>
            {
                var client = new HttpClient(_handler, disposeHandler: false);
                if (_clientTimeout is { } timeout) client.Timeout = timeout;
                return client;
            });
        }

        public void Dispose()
        {
            TestBlocksContext.Clear();
            GC.SuppressFinalize(this);
        }

        private ActionDataV1Node Node(string? publicApiBase = Base, WorkflowOutboundGuard? guard = null) =>
            new(_factory.Object, _tokens.Object, _auth.Object,
                new ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string?> { [ActionDataV1Node.PublicApiBaseUrlSetting] = publicApiBase })
                    .Build(),
                _logger, guard ?? TestOutboundGuard.ResolvingTo());

        private static BsonDocument Rest(string method, string path, BsonDocument? query = null, string body = "", string auth = "") => new()
        {
            { "requestMode", "rest" },
            { "rawQueryMode", true },
            { "rawQuery", "" },
            { "restMethod", method },
            { "restPath", path },
            { "restQueryParams", query ?? new BsonDocument() },
            { "restBody", body },
            { "authenticationType", auth },
            { "clientId", auth == "clientCredential" ? "client-1" : "" },
        };

        private static WorkflowItemExecutionEntity Item(string id, BsonDocument output, Dictionary<string, string>? ancestors = null) => new()
        {
            Id = id,
            WorkflowExecutionId = "exec-1",
            TenantId = TenantId,
            NodeId = "upstream",
            NodeExecutionId = "ne-1",
            NodeName = "Upstream",
            Branch = "source",
            ParentItemIds = [],
            AncestorMap = ancestors ?? [],
            Data = new NodeOutputItemData { Input = new BsonDocument("in", id), Output = output },
        };

        private NodeExecutionContext Context(BsonDocument parameters, params BsonDocument[] outputs) =>
            Context(parameters, outputs.Select((o, i) => Item($"item-{i + 1}", o)).ToList());

        private NodeExecutionContext Context(BsonDocument parameters, List<WorkflowItemExecutionEntity> items,
            CancellationToken cancellationToken = default) => new()
        {
            WorkflowExecutionId = "exec-1",
            WorkflowId = "wf-1",
            NodeId = "data-action",
            TenantId = TenantId,
            Parameters = parameters,
            InputItems = items,
            IterationCount = items.Count,
            WorkflowContext = new BsonDocument(),
            CancellationToken = cancellationToken,
            Log = new WorkflowExecutionLogger(_executionLogger).For(new WorkflowExecutionEntity
            {
                Id = "exec-1",
                TenantId = TenantId,
                WorkflowId = "wf-1",
                WorkflowName = "wf",
                WorkflowSnapshot = new WorkflowEntity { ItemId = "wf-1", Name = "wf", TenantId = TenantId },
                TriggerMetadata = new TriggerMetadata(),
                TraceId = "0af7651916cd43dd8448eb211c80319c",
            }).ForNode("data-action", 1),
        };

        private static BsonDocument Output(NodeOutputItem item) => item.Data.Output.AsBsonDocument;

        private void NoTokenMade()
        {
            _tokens.Verify(s => s.GetTokenAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            _auth.Verify(a => a.CreateBlocksAuthorizationTokenAsync(It.IsAny<CancellationToken>()), Times.Never);
        }

        // ── Happy path ────────────────────────────────────────────────────────────────────────────

        [Fact]
        public async Task Example1_list_GET_sends_query_without_body_and_returns_the_response_as_one_item()
        {
            const string list = """{"items":[{"ItemId":"a"},{"ItemId":"b"}],"pageNo":1,"pageSize":2,"hasPreviousPage":false}""";
            _handler = new RestHandler(_ => (HttpStatusCode.OK, list));

            var result = await Node().RunAsync(Context(
                Rest("GET", "/Orders", new BsonDocument { { "pageNo", "1" }, { "pageSize", "2" } }, body: """{"x":1}"""),
                new BsonDocument("a", 1)));

            result.IsSuccess.Should().BeTrue();
            var request = _handler.Requests.Should().ContainSingle().Subject;
            request.Method.Should().Be("GET");
            request.Uri.Should().Be(Gateway + "/Orders?pageNo=1&pageSize=2");
            request.Body.Should().BeNull();
            request.ContentType.Should().BeNull();
            request.Headers.Should().BeEquivalentTo(new[] { "x-blocks-key: t1" });

            var item = result.OutputItems.Should().ContainSingle().Subject;
            item.IsError.Should().BeFalse();
            Output(item).Should().BeEquivalentTo(BsonDocument.Parse(list));
            item.ParentItemIds.Should().Equal("item-1");
            item.Branch.Should().Be("source");
            item.Data.Input.Should().BeEquivalentTo(new BsonDocument("in", "item-1"));
        }

        [Fact]
        public async Task Example2_insert_fills_the_body_per_item_with_JSON_semantics()
        {
            var n = 0;
            _handler = new RestHandler(_ => (HttpStatusCode.Created, $$"""{"acknowledged":true,"itemId":"o{{++n}}"}"""));

            var result = await Node().RunAsync(Context(
                Rest("POST", "/Orders", body: """{"Title": "{{$json.name}}", "Qty": {{$json.qty}}}"""),
                new BsonDocument { { "name", "A \"q\" b" }, { "qty", 3 } },
                new BsonDocument { { "name", "C" }, { "qty", "7" } }));

            _handler.Requests.Select(r => r.Body).Should().Equal(
                """{"Title": "A \"q\" b", "Qty": 3}""",
                """{"Title": "C", "Qty": "7"}""");
            _handler.Requests.Should().OnlyContain(r => r.ContentType == "application/json; charset=utf-8");
            result.OutputItems.Select(i => Output(i)["itemId"].AsString).Should().Equal("o1", "o2");
            result.OutputItems.Select(i => i.ParentItemIds!.Single()).Should().Equal("item-1", "item-2");
        }

        [Fact]
        public async Task Body_missing_value_outside_a_string_is_null()
        {
            await Node().RunAsync(Context(Rest("POST", "/Orders", body: """{"Qty": {{$json.missing}}}"""), new BsonDocument()));

            _handler.Requests.Single().Body.Should().Be("""{"Qty": null}""");
        }

        [Theory]
        [InlineData("GET", "/Orders")]
        [InlineData("POST", "/Orders:query")]
        [InlineData("GET", "/Orders/o1")]
        [InlineData("POST", "/Orders")]
        [InlineData("POST", "/Orders:insertMany")]
        [InlineData("PATCH", "/Orders/o1")]
        [InlineData("PUT", "/Orders/o1")]
        [InlineData("DELETE", "/Orders/o1")]
        [InlineData("POST", "/Orders:updateMany")]
        [InlineData("POST", "/Orders:deleteMany")]
        public async Task H9_each_operation_sends_its_method_and_path_unchanged(string method, string path)
        {
            await Node().RunAsync(Context(Rest(method, path, body: method == "GET" ? "" : """{"where":{"a":{"eq":1}}}"""), new BsonDocument()));

            var request = _handler.Requests.Should().ContainSingle().Subject;
            request.Method.Should().Be(method);
            request.Uri.Should().Be(Gateway + path);
        }

        [Fact]
        public async Task Method_is_case_insensitive()
        {
            await Node().RunAsync(Context(Rest(" delete ", "/Orders/o1"), new BsonDocument()));

            _handler.Requests.Single().Method.Should().Be("DELETE");
        }

        [Fact]
        public async Task H10_hard_delete_only_with_the_row()
        {
            await Node().RunAsync(Context(Rest("DELETE", "/Orders/{{$json.id}}"), new BsonDocument("id", "a b/c")));
            await Node().RunAsync(Context(Rest("DELETE", "/Orders/{{$json.id}}", new BsonDocument("hardDelete", "true")),
                new BsonDocument("id", "a b/c")));

            _handler.Requests.Select(r => r.Uri).Should().Equal(
                Gateway + "/Orders/a%20b%2Fc",
                Gateway + "/Orders/a%20b%2Fc?hardDelete=true");
        }

        [Theory]
        [InlineData("clientCredential", "Bearer cc-token")]
        [InlineData("blocksAuthentication", "Bearer delegated-token")]
        [InlineData("", null)]
        public async Task H11_authentication_token_per_request_and_one_token_log_line_per_run(string auth, string? expected)
        {
            await Node().RunAsync(Context(Rest("GET", "/Orders", auth: auth),
                new BsonDocument(), new BsonDocument(), new BsonDocument()));

            _handler.Requests.Should().HaveCount(3).And.OnlyContain(r => r.Authorization == expected);
            if (auth == "clientCredential")
                _tokens.Verify(s => s.GetTokenAsync("client-1", TenantId), Times.Exactly(3));
            if (auth == "blocksAuthentication")
                _auth.Verify(a => a.CreateBlocksAuthorizationTokenAsync(It.IsAny<CancellationToken>()), Times.Exactly(3));
            _executionLogger.Lines.Count(l => l.Contains("[wf:node.data.token]", StringComparison.Ordinal))
                .Should().Be(expected is null ? 0 : 1);
        }

        [Fact]
        public async Task H16_path_names_values_and_body_resolve_per_item_with_node_and_context()
        {
            var seed = Item("seed-1", new BsonDocument { { "entity", "Orders" }, { "key", "select" } });
            seed.NodeName = "Seed";
            var items = new List<WorkflowItemExecutionEntity>
            {
                Item("item-1", new BsonDocument("id", "x1"), new Dictionary<string, string> { ["Seed"] = "seed-1" }),
                Item("item-2", new BsonDocument("id", "x2"), new Dictionary<string, string> { ["Seed"] = "seed-1" }),
            };
            var context = Context(
                Rest("PATCH", "/{{$node[\"Seed\"].json.output.entity}}/{{$json.id}}",
                    new BsonDocument { { "{{$node[\"Seed\"].json.output.key}}", "{{$context.fields}}" } },
                    body: """{"Ref": "{{$json.id}}"}"""),
                items);
            context.AncestorNodeOutputs = new Dictionary<string, List<WorkflowItemExecutionEntity>> { ["Seed"] = [seed] };
            context.WorkflowContext["fields"] = "Title";

            await Node().RunAsync(context);

            _handler.Requests.Select(r => (r.Uri, r.Body)).Should().Equal(
                (Gateway + "/Orders/x1?select=Title", """{"Ref": "x1"}"""),
                (Gateway + "/Orders/x2?select=Title", """{"Ref": "x2"}"""));
        }

        [Fact]
        public async Task Zero_input_items_send_nothing()
        {
            var result = await Node().RunAsync(Context(Rest("GET", "/Orders")));

            result.IsSuccess.Should().BeTrue();
            result.OutputItems.Should().BeEmpty();
            _factory.Verify(f => f.CreateClient(It.IsAny<string>()), Times.Never);
        }

        // ── Critical path ─────────────────────────────────────────────────────────────────────────

        [Theory]
        [InlineData("/Orders/../Users", "dot-segment")]
        [InlineData("https://evil.example/x", "not-relative")]
        [InlineData("//evil.example/x", "double-slash")]
        [InlineData("/Orders/%2e%2e/Users", "dot-segment")]
        [InlineData("/Orders?pageNo=1", "query-or-fragment")]
        [InlineData("", "not-relative")]
        public async Task C3_refused_path_requests_no_token_and_sends_nothing(string path, string refusal)
        {
            var result = await Node().RunAsync(Context(Rest("GET", path, auth: "blocksAuthentication"), new BsonDocument()));

            result.IsSuccess.Should().BeTrue();
            var item = result.OutputItems.Should().ContainSingle().Subject;
            item.IsError.Should().BeTrue();
            Output(item).Should().BeEquivalentTo(ActionDataV1Rest.PathRefused(refusal));
            _factory.Verify(f => f.CreateClient(It.IsAny<string>()), Times.Never);
            NoTokenMade();
        }

        [Fact]
        public async Task C3_a_refused_item_does_not_stop_the_next_one()
        {
            var result = await Node().RunAsync(Context(Rest("GET", "/Orders/{{$json.id}}"),
                new BsonDocument("id", ".."), new BsonDocument("id", "ok")));

            result.OutputItems.Select(i => i.IsError).Should().Equal(true, false);
            Output(result.OutputItems[0])["refusal"].AsString.Should().Be("dot-segment");
            _handler.Requests.Should().ContainSingle().Which.Uri.Should().Be(Gateway + "/Orders/ok");
        }

        [Theory]
        [InlineData("/{{$json.v}}", "Orders:deleteMany")]
        [InlineData("/Orders{{$json.v}}", ":deleteMany")]
        public async Task C4_a_value_cannot_choose_a_verb(string path, string value)
        {
            var result = await Node().RunAsync(Context(Rest("POST", path, body: """{"where":{"a":{"eq":1}}}"""),
                new BsonDocument("v", value)));

            Output(result.OutputItems.Single()).Should().BeEquivalentTo(ActionDataV1Rest.PathRefused("scheme"));
            _handler.Requests.Should().BeEmpty();
        }

        [Fact]
        public async Task C4_injection_in_values_stays_inside_one_segment_and_one_parameter()
        {
            await Node().RunAsync(Context(
                Rest("DELETE", "/Orders/{{$json.id}}", new BsonDocument("select", "{{$json.s}}")),
                new BsonDocument { { "id", "../Users?x" }, { "s", "Title&hardDelete=true" } }));

            _handler.Requests.Single().Uri.Should().Be(Gateway + "/Orders/..%2FUsers%3Fx?select=Title%26hardDelete%3Dtrue");
        }

        [Fact]
        public async Task C5_Example5_problem_becomes_one_error_item_and_the_other_item_still_runs()
        {
            const string problem = """{"type":"about:blank","title":"Bad Request","status":400,"code":"VALIDATION_ERROR","detail":"A 'where' with at least one condition is required; a delete of every record is refused.","traceId":"t"}""";
            _handler = new RestHandler(r => r.Body!.Contains("\"Status\"", StringComparison.Ordinal)
                ? (HttpStatusCode.OK, """{"acknowledged":true,"totalImpactedData":4}""")
                : (HttpStatusCode.BadRequest, problem));

            var result = await Node().RunAsync(Context(
                Rest("POST", "/Orders:deleteMany", body: """{"where": {{$json.where}}}"""),
                new BsonDocument("where", new BsonDocument()),
                new BsonDocument("where", BsonDocument.Parse("""{"Status":{"eq":"old"}}"""))));

            result.IsSuccess.Should().BeTrue();
            _handler.Requests.Should().HaveCount(2);
            var error = result.OutputItems[0];
            error.IsError.Should().BeTrue();
            Output(error)["status"].AsInt32.Should().Be(400);
            Output(error)["code"].AsString.Should().Be("VALIDATION_ERROR");
            Output(error)["message"].AsString.Should().Be(
                "Data gateway returned HTTP 400 VALIDATION_ERROR: A 'where' with at least one condition is required; a delete of every record is refused.");
            error.Data.Input.Should().BeEquivalentTo(new BsonDocument("where", new BsonDocument()));
            error.ParentItemIds.Should().Equal("item-1");
            Output(result.OutputItems[1])["totalImpactedData"].AsInt32.Should().Be(4);
            _executionLogger.All.Should().Contain("1 succeeded, 1 failed");
        }

        [Theory]
        [InlineData(HttpStatusCode.Unauthorized, "", "Unauthorized")]
        [InlineData(HttpStatusCode.BadGateway, "<html>proxy " + Secret + "</html>", "Bad Gateway")]
        public async Task C6_C16_non_JSON_error_is_not_copied_and_not_retried(HttpStatusCode status, string body, string reason)
        {
            _handler = new RestHandler(_ => (status, body));

            var result = await Node().RunAsync(Context(Rest("POST", "/Orders", body: """{"a":1}""", auth: "clientCredential"),
                new BsonDocument()));

            _handler.Requests.Should().ContainSingle();
            var output = Output(result.OutputItems.Single());
            output["status"].AsInt32.Should().Be((int)status);
            output["code"].AsString.Should().BeEmpty();
            output["detail"].AsString.Should().Be(reason);
            output.ToJson().Should().NotContain(Secret);
        }

        [Fact]
        public async Task C7_invalid_body_fails_only_that_item()
        {
            var result = await Node().RunAsync(Context(Rest("POST", "/Orders", body: """{"a": {{$json.v}}"""),
                new BsonDocument("v", 1), new BsonDocument("v", 2)));

            result.IsSuccess.Should().BeTrue();
            result.OutputItems.Should().HaveCount(2).And.OnlyContain(i => i.IsError);
            Output(result.OutputItems[0])["code"].AsString.Should().Be("INVALID_JSON_BODY");
            Output(result.OutputItems[0])["message"].AsString.Should().StartWith("Body is not valid JSON after filling in values");
            _handler.Requests.Should().BeEmpty();
            NoTokenMade();
        }

        [Fact]
        public async Task C8_Example9_no_delegated_token_fails_each_item_and_sends_nothing()
        {
            _auth.Setup(a => a.CreateBlocksAuthorizationTokenAsync(It.IsAny<CancellationToken>())).ReturnsAsync((string?)null);

            var result = await Node().RunAsync(Context(Rest("GET", "/Orders", auth: "blocksAuthentication"),
                new BsonDocument(), new BsonDocument(), new BsonDocument()));

            result.IsSuccess.Should().BeTrue();
            result.OutputItems.Should().HaveCount(3).And.OnlyContain(i => i.IsError
                && i.Data.Output["message"].AsString == NoDelegatedTokenException.ForCurrentRun().Message);
            _handler.Requests.Should().BeEmpty();
            _executionLogger.Lines.Count(l => l.Contains("[wf:node.data.tokenFailed]", StringComparison.Ordinal)).Should().Be(1);
        }

        [Fact]
        public async Task C9_missing_base_url_fails_the_node_in_REST_mode()
        {
            var result = await Node(publicApiBase: null).RunAsync(Context(Rest("GET", "/Orders"), new BsonDocument()));

            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Be(ActionDataV1Node.MissingPublicApiBaseUrlMessage);
            _handler.Requests.Should().BeEmpty();
        }

        [Fact]
        public async Task C10_outbound_guard_refusal_is_an_error_item_without_a_token()
        {
            var guard = TestOutboundGuard.ResolvingTo(IPAddress.Parse("10.1.2.3"));

            var result = await Node(guard: guard).RunAsync(Context(Rest("GET", "/Orders", auth: "clientCredential"), new BsonDocument()));

            Output(result.OutputItems.Single())["message"].AsString.Should().Be(WorkflowOutboundBlockedException.DefaultMessage);
            _handler.Requests.Should().BeEmpty();
            NoTokenMade();
        }

        [Fact]
        public async Task C10_response_over_the_cap_is_an_error_item()
        {
            _handler = new RestHandler(_ => (HttpStatusCode.OK, "{}"), declaredLength: WorkflowOutboundGuard.MaxResponseBytes + 1);

            var result = await Node().RunAsync(Context(Rest("GET", "/Orders"), new BsonDocument(), new BsonDocument()));

            result.OutputItems.Should().HaveCount(2).And.OnlyContain(i => i.IsError
                && i.Data.Output["message"].AsString == ResponseTooLargeException.DefaultMessage);
        }

        [Fact]
        public async Task C10_timeout_is_an_error_item_and_the_next_item_runs()
        {
            _clientTimeout = TimeSpan.FromMilliseconds(100);
            var calls = 0;
            _handler = new RestHandler(_ => (HttpStatusCode.OK, "{}"), delay: () => ++calls == 1 ? TimeSpan.FromSeconds(30) : TimeSpan.Zero);

            var result = await Node().RunAsync(Context(Rest("GET", "/Orders"), new BsonDocument(), new BsonDocument()));

            result.IsSuccess.Should().BeTrue();
            result.OutputItems.Select(i => i.IsError).Should().Equal(true, false);
        }

        [Fact]
        public async Task C10_connection_failure_is_an_error_item()
        {
            _handler = new RestHandler(_ => throw new HttpRequestException("Connection refused"));

            var result = await Node().RunAsync(Context(Rest("GET", "/Orders"), new BsonDocument()));

            Output(result.OutputItems.Single())["message"].AsString.Should().Be("Connection refused");
        }

        [Fact]
        public async Task C10_cancelling_the_run_stops_and_rethrows()
        {
            using var cancel = new CancellationTokenSource();
            _handler = new RestHandler(_ => (HttpStatusCode.OK, "{}"), delay: () =>
            {
                cancel.Cancel();
                return TimeSpan.FromSeconds(30);
            });

            var run = () => Node().RunAsync(Context(Rest("GET", "/Orders"),
                [Item("item-1", new BsonDocument()), Item("item-2", new BsonDocument())], cancel.Token));

            await run.Should().ThrowAsync<OperationCanceledException>();
            _handler.Requests.Should().ContainSingle();
        }

        [Theory]
        [InlineData("HEAD")]
        [InlineData("options")]
        [InlineData("")]
        public async Task C11_unsupported_method_fails_each_item_and_sends_nothing(string method)
        {
            var result = await Node().RunAsync(Context(Rest(method, "/Orders", auth: "clientCredential"),
                new BsonDocument(), new BsonDocument()));

            result.IsSuccess.Should().BeTrue();
            result.OutputItems.Should().HaveCount(2).And.OnlyContain(i => i.IsError
                && i.Data.Output["code"].AsString == "UNSUPPORTED_METHOD");
            _handler.Requests.Should().BeEmpty();
            NoTokenMade();
        }

        [Fact]
        public async Task C12_empty_names_are_dropped_and_duplicates_kept()
        {
            await Node().RunAsync(Context(
                Rest("GET", "/Orders", new BsonDocument { { "{{$json.none}}", "x" }, { "pageNo", "1" }, { "{{$json.dup}}", "2" } }),
                new BsonDocument("dup", "pageNo")));

            _handler.Requests.Single().Uri.Should().Be(Gateway + "/Orders?pageNo=1&pageNo=2");
        }

        [Theory]
        [InlineData("POST", "")]
        [InlineData("DELETE", "   ")]
        [InlineData("GET", """{"a":1}""")]
        public async Task C12_no_body_and_no_content_type_for_GET_or_a_blank_body(string method, string body)
        {
            await Node().RunAsync(Context(Rest(method, "/Orders/o1", body: body), new BsonDocument()));

            var request = _handler.Requests.Single();
            request.Body.Should().BeNull();
            request.ContentType.Should().BeNull();
        }

        [Fact]
        public async Task C13_blank_2xx_is_an_empty_object_and_a_non_object_is_unexpected()
        {
            var answers = new Queue<string>(["", "[1,2]"]);
            _handler = new RestHandler(_ => (HttpStatusCode.OK, answers.Dequeue()));

            var result = await Node().RunAsync(Context(Rest("GET", "/Orders"), new BsonDocument(), new BsonDocument()));

            Output(result.OutputItems[0]).Should().BeEquivalentTo(new BsonDocument());
            result.OutputItems[0].IsError.Should().BeFalse();
            Output(result.OutputItems[1]).Should().BeEquivalentTo(ActionDataV1Rest.UnexpectedResponse());
            result.OutputItems[1].IsError.Should().BeTrue();
        }

        [Theory]
        [InlineData(null)]
        [InlineData("graphql")]
        [InlineData("guided")]
        public async Task C14_without_rest_a_raw_query_node_sends_the_same_GraphQL_request(string? requestMode)
        {
            _handler = new RestHandler(_ => (HttpStatusCode.OK, """{"data":{"getOrders":{"items":[]}}}"""));
            var parameters = Rest("GET", "/Orders");
            parameters["rawQuery"] = "{ getOrders { items { ItemId } } }";
            if (requestMode is null) parameters.Remove("requestMode");
            else parameters["requestMode"] = requestMode;

            var result = await Node().RunAsync(Context(parameters, new BsonDocument()));

            var request = _handler.Requests.Should().ContainSingle().Subject;
            request.Method.Should().Be("POST");
            request.Uri.Should().Be(Gateway);
            request.Body.Should().Be("""{"query":"{ getOrders { items { ItemId } } }","variables":{}}""");
            Output(result.OutputItems.Single()).Should().BeEquivalentTo(BsonDocument.Parse("""{"getOrders":{"items":[]}}"""));
        }

        [Fact]
        public async Task C14_without_rest_and_raw_query_mode_off_runs_guided()
        {
            _handler = new RestHandler(_ => (HttpStatusCode.OK, """{"data":{"getTasks":{"items":[],"totalCount":0}}}"""));
            var parameters = Rest("GET", "/Orders");
            parameters.Remove("requestMode");
            parameters["rawQueryMode"] = false;
            parameters["actionType"] = "getData";
            parameters["schemaName"] = "Task";

            await Node().RunAsync(Context(parameters, new BsonDocument()));

            var request = _handler.Requests.Should().ContainSingle().Subject;
            request.Uri.Should().Be(Gateway);
            request.Body.Should().Contain("getTasks");
        }

        [Fact]
        public async Task C15_logs_hold_no_token_path_query_body_or_detail()
        {
            _tokens.Setup(s => s.GetTokenAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync("tok-" + Secret);
            var answers = new Queue<(HttpStatusCode, string)>([
                (HttpStatusCode.BadRequest, $$"""{"code":"VALIDATION_ERROR","detail":"detail-{{Secret}}"}"""),
                (HttpStatusCode.OK, "[]"),
            ]);
            _handler = new RestHandler(_ => answers.Dequeue());

            var result = await Node().RunAsync(Context(
                Rest("POST", "/Orders/{{$json.id}}", new BsonDocument("q-" + Secret, "{{$json.id}}"),
                    body: """{"v": "{{$json.id}}"}""", auth: "clientCredential"),
                new BsonDocument("id", "path-" + Secret),
                new BsonDocument("id", "path2-" + Secret),
                new BsonDocument("id", "..")));

            result.OutputItems.Should().HaveCount(3).And.OnlyContain(i => i.IsError);
            _logger.All.Should().NotContain(Secret);
            _executionLogger.All.Should().NotContain(Secret);
            _logger.Lines.Should().HaveCount(3).And.OnlyContain(l => l.Contains("REST request", StringComparison.Ordinal));
            _logger.Lines[0].Should().Contain("Code=VALIDATION_ERROR").And.Contain("Status=400").And.Contain("Method=POST");
            _logger.Lines[1].Should().Contain("Code=UNEXPECTED_RESPONSE");
            _logger.Lines[2].Should().Contain("Code=PATH_REFUSED");
            foreach (var item in result.OutputItems)
            {
                var json = item.Data.Output.ToJson();
                json.Should().NotContain("tok-").And.NotContain("path-" + Secret).And.NotContain("q-" + Secret);
            }
        }

        [Fact]
        public async Task C16_body_is_sent_exactly_as_filled_without_a_mock_data_tag()
        {
            const string body = """{"Title": "{{$json.t}}", "Tags": ["x"]}""";

            await Node().RunAsync(Context(Rest("POST", "/Orders:insertMany", body: "  " + body + "\n"), new BsonDocument("t", "A")));

            Encoding.UTF8.GetBytes(_handler.Requests.Single().Body!)
                .Should().Equal(Encoding.UTF8.GetBytes("""{"Title": "A", "Tags": ["x"]}"""));
        }

        [Fact]
        public async Task H11_client_credential_without_a_token_sends_no_authorization_and_logs_the_failure_once()
        {
            _tokens.Setup(s => s.GetTokenAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync((string?)null);

            var result = await Node().RunAsync(Context(Rest("GET", "/Orders", auth: "clientCredential"),
                new BsonDocument(), new BsonDocument()));

            result.OutputItems.Should().HaveCount(2).And.OnlyContain(i => !i.IsError);
            _handler.Requests.Should().HaveCount(2).And.OnlyContain(r => r.Authorization == null);
            _executionLogger.Lines.Count(l => l.Contains("[wf:node.data.tokenFailed]", StringComparison.Ordinal)).Should().Be(1);
        }

        [Fact]
        public async Task C15_a_token_that_is_not_a_valid_header_value_never_reaches_the_error_item()
        {
            _tokens.Setup(s => s.GetTokenAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync("bad\r\n" + Secret);

            var result = await Node().RunAsync(Context(Rest("GET", "/Orders", auth: "clientCredential"), new BsonDocument()));

            var output = Output(result.OutputItems.Single());
            output["message"].AsString.Should().Be("The access token is not a valid header value.");
            output.ToJson().Should().NotContain(Secret);
            _handler.Requests.Should().BeEmpty();
        }

        /// <summary>Records every request (method, URL, headers, body) before it is disposed and answers from a function.</summary>
        private sealed class RestHandler : HttpMessageHandler
        {
            private readonly Func<CapturedRequest, (HttpStatusCode Status, string Body)> _answer;
            private readonly long? _declaredLength;
            private readonly Func<TimeSpan>? _delay;

            public RestHandler(
                Func<CapturedRequest, (HttpStatusCode Status, string Body)>? answer = null,
                long? declaredLength = null,
                Func<TimeSpan>? delay = null)
            {
                _answer = answer ?? (_ => (HttpStatusCode.OK, """{"acknowledged":true}"""));
                _declaredLength = declaredLength;
                _delay = delay;
            }

            public List<CapturedRequest> Requests { get; } = [];

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var captured = new CapturedRequest(
                    request.Method.Method,
                    request.RequestUri!.AbsoluteUri,
                    request.Headers.Select(h => $"{h.Key}: {string.Join(",", h.Value)}")
                        .Where(h => !h.StartsWith("Authorization", StringComparison.Ordinal)).ToList(),
                    request.Headers.Authorization?.ToString(),
                    request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken),
                    request.Content?.Headers.ContentType?.ToString());
                Requests.Add(captured);

                if (_delay?.Invoke() is { } wait && wait > TimeSpan.Zero)
                    await Task.Delay(wait, cancellationToken);

                var (status, body) = _answer(captured);
                var content = new StringContent(body, Encoding.UTF8, "application/json");
                if (_declaredLength is not null) content.Headers.ContentLength = _declaredLength;
                return new HttpResponseMessage(status) { Content = content };
            }
        }

        private sealed record CapturedRequest(
            string Method, string Uri, List<string> Headers, string? Authorization, string? Body, string? ContentType);
    }
}
