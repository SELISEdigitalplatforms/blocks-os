using System.Net;
using System.Net.WebSockets;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using MongoDB.Bson;
using Workflow.DomainService.Entities;
using Workflow.DomainService.Nodes;
using Workflow.DomainService.Nodes.ActionAIAgentV1;
using Blocks.Genesis.Entities.Logic;
using Blocks.Billing;
using Moq;

namespace Workflow.DomainService.Tests
{
    /// <summary>
    /// AI Agent node: an agent failure is an error item with the real cause (like the HTTP Request node).
    /// It used to be swallowed (Console.WriteLine + empty JsonElement) and the item only said
    /// "Operation is not valid due to the current state of the object."
    /// </summary>
    public class ActionAIAgentV1NodeTests
    {
        private const string Session = """{"sessionId":"s-1","conversationId":"c-1","agentId":"a-1","token":"widget-token"}""";

        /// <summary>Replays queued text frames, then closes (as the server does when it drops the socket).</summary>
        private sealed class FakeSocket : WebSocket
        {
            private readonly Queue<string> _frames;
            private WebSocketState _state = WebSocketState.Open;

            public FakeSocket(IEnumerable<string> frames) => _frames = new Queue<string>(frames);

            public bool Closed { get; private set; }
            public override WebSocketCloseStatus? CloseStatus => null;
            public override string? CloseStatusDescription => null;
            public override WebSocketState State => _state;
            public override string? SubProtocol => null;

            public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
            {
                if (_frames.Count == 0)
                    return Task.FromResult(new WebSocketReceiveResult(0, WebSocketMessageType.Close, true, WebSocketCloseStatus.PolicyViolation, "Authentication failed"));
                var bytes = Encoding.UTF8.GetBytes(_frames.Dequeue());
                bytes.CopyTo(buffer.Array!, buffer.Offset);
                return Task.FromResult(new WebSocketReceiveResult(bytes.Length, WebSocketMessageType.Text, true));
            }

            public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
            {
                Closed = true;
                _state = WebSocketState.Closed;
                return Task.CompletedTask;
            }

            public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => CloseAsync(closeStatus, statusDescription, cancellationToken);
            public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken) => Task.CompletedTask;
            public override void Abort() => _state = WebSocketState.Aborted;
            public override void Dispose() { }
        }

        private sealed class FakeAgentNode : ActionAIAgentV1Node
        {
            private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
            private readonly Func<FakeSocket> _socket;
            public List<HttpRequestMessage> Requests { get; } = new();
            public List<string> RequestBodies { get; } = new();
            public Uri? SocketUri { get; private set; }
            public string? SocketToken { get; private set; }
            public FakeSocket? Socket { get; private set; }

            public FakeAgentNode(Func<HttpRequestMessage, HttpResponseMessage> respond, params string[] frames)
                : this(respond, () => new FakeSocket(frames)) { }

            public FakeAgentNode(IBillingGuardClient billingGuard, Func<HttpRequestMessage, HttpResponseMessage> respond, params string[] frames)
                : this(respond, () => new FakeSocket(frames), billingGuard: billingGuard) { }

            public FakeAgentNode(
                Func<HttpRequestMessage, HttpResponseMessage> respond,
                Func<FakeSocket> socket,
                string? agentsBaseUrl = "https://agent.test",
                string? widgetBaseUrl = "https://widget.test",
                IBillingGuardClient? billingGuard = null)
                : base(Configuration(agentsBaseUrl, widgetBaseUrl), billingGuard)
            {
                _respond = respond;
                _socket = socket;
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, HttpCompletionOption completion)
            {
                Requests.Add(request);
                RequestBodies.Add(request.Content == null ? "" : await request.Content.ReadAsStringAsync());
                return _respond(request);
            }

            protected override Task<WebSocket> ConnectAsync(Uri uri, string token, CancellationToken cancellationToken)
            {
                SocketUri = uri;
                SocketToken = token;
                Socket = _socket();
                return Task.FromResult<WebSocket>(Socket);
            }
        }

        private static IConfiguration Configuration(string? agentsBaseUrl, string? widgetBaseUrl) => new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FrontendRuntime:BLOCKS_AGENTS_BASE_URL"] = agentsBaseUrl,
                ["FrontendRuntime:BLOCKS_AGENTS_WIDGET_BASE_URL"] = widgetBaseUrl,
            })
            .Build();

        private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) => new(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };

        private static Func<HttpRequestMessage, HttpResponseMessage> Agent(string session = Session, HttpStatusCode sendStatus = HttpStatusCode.OK)
            => request => request.RequestUri!.AbsolutePath.EndsWith("/collab/session")
                ? Json(session)
                : Json("{}", sendStatus);

        private static string Frame(string type, string? data = null, string conversationId = "c-1", string? error = null, string? reason = null)
        {
            var streaming = new Dictionary<string, object?> { ["type"] = type };
            if (data != null) streaming["data"] = data;
            if (error != null) streaming["error"] = error;
            if (reason != null) streaming["reason"] = reason;
            return System.Text.Json.JsonSerializer.Serialize(new
            {
                type = "ASSISTANT_STREAMED_RESPONSE",
                response = new { conversationId },
                streamingResponse = streaming,
            });
        }

        private static NodeExecutionContext Context(string widgetId = "w-1", string? savedApiBaseUrl = null) => new()
        {
            WorkflowExecutionId = "exec-1",
            TenantId = "tenant-1",
            Parameters = new BsonDocument
            {
                { "widgetId", widgetId },
                { "input", "hello" },
                { "ApiBaseUrl", savedApiBaseUrl, savedApiBaseUrl != null },
            },
            InputItems = new List<WorkflowItemExecutionEntity>
            {
                new()
                {
                    Id = "item-1", WorkflowExecutionId = "exec-1", TenantId = "tenant-1", NodeId = "t",
                    NodeExecutionId = "ne-1", NodeName = "Trigger", Branch = "source",
                    ParentItemIds = new List<string>(), AncestorMap = new Dictionary<string, string>(),
                    Data = new NodeOutputItemData { Output = new BsonDocument() },
                },
            },
            IterationCount = 1,
            WorkflowContext = new BsonDocument(),
        };

        private static string ErrorMessage(NodeExecutionResult result)
        {
            result.IsSuccess.Should().BeTrue("a failed item is kept as an error item and the step still succeeds (C-9 reversed in 166b9d1e; kept by the user 2026-10-18)");
            var output = result.OutputItems.Should().ContainSingle().Subject.Data.Output.AsBsonDocument;
            output["error"].AsBoolean.Should().BeTrue();
            return output["message"].AsString;
        }

        private static Mock<IBillingGuardClient> Guard(GuardOutcome outcome)
        {
            var guard = new Mock<IBillingGuardClient>(MockBehavior.Strict);
            guard.Setup(g => g.CheckTenantAsync("tenant-1", BillingOperations.AiUse, 1, null, It.IsAny<CancellationToken>())).ReturnsAsync(outcome);
            return guard;
        }

        [Fact]
        public async Task Billing_denial_fails_the_node_before_any_agent_call()
        {
            var denied = new BillingGuardDecision(false, "plan_limit", BillingOperations.AiUse, Feature: "ai_credits", Limit: 100, Used: 100, Requested: 1,
                Message: "Your plan's AI credits for this month are used up.", UpgradeHint: "growth");
            var guard = Guard(GuardOutcome.Deny(denied));
            var node = new FakeAgentNode(guard.Object, Agent(), Frame("LLM_ANSWER", "ok"), Frame("END_OF_STREAM"));

            var result = await node.RunAsync(Context());

            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Be("Your plan's AI credits for this month are used up.");
            node.Requests.Should().BeEmpty("no agent call is made once billing refused");
            node.Socket.Should().BeNull();
            guard.VerifyAll();
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Billing_allowing_or_failing_open_lets_the_agent_run(bool billingAnswered)
        {
            var guard = Guard(billingAnswered
                ? GuardOutcome.Allow(new BillingGuardDecision(true, "allowed", BillingOperations.AiUse))
                : GuardOutcome.Proceed);
            var node = new FakeAgentNode(guard.Object, Agent(), Frame("LLM_ANSWER", "ok"), Frame("END_OF_STREAM"));

            var result = await node.RunAsync(Context());

            result.IsSuccess.Should().BeTrue();
            result.OutputItems.Should().ContainSingle().Which.Data.Output.AsString.Should().Be("ok");
            node.Requests.Should().HaveCount(2);
            guard.VerifyAll();
        }

        [Fact]
        public async Task Answer_chunks_until_end_of_stream_become_the_output()
        {
            var node = new FakeAgentNode(Agent(),
                """{"type":"PONG"}""",
                Frame("ASSISTANT_REQUEST_PROCESSING_STARTED"),
                Frame("LLM_THINKING", "thinking"),
                Frame("LLM_ANSWER", "hi "),
                Frame("LLM_ANSWER", "there"),
                Frame("END_OF_STREAM"),
                Frame("LLM_ANSWER", "never read"));

            var result = await node.RunAsync(Context());

            result.IsSuccess.Should().BeTrue();
            var item = result.OutputItems.Should().ContainSingle().Subject;
            item.Data.Output.AsString.Should().Be("hi there");
            item.Branch.Should().Be("source");
            node.Socket!.Closed.Should().BeTrue();
        }

        [Fact]
        public async Task Calls_the_widget_session_then_the_reply_stream_then_sends_the_message()
        {
            var node = new FakeAgentNode(Agent(), Frame("LLM_ANSWER", "ok"), Frame("END_OF_STREAM"));

            await node.RunAsync(Context());

            node.Requests.Should().HaveCount(2);
            var session = node.Requests[0];
            session.Method.Should().Be(HttpMethod.Post);
            session.RequestUri!.ToString().Should().Be("https://widget.test/api/collab/session");
            session.Headers.GetValues("X-Blocks-Key").Should().ContainSingle("tenant-1");
            session.Headers.GetValues("X-Widget-Origin").Should().ContainSingle("https://widget.test");
            session.Headers.Authorization.Should().BeNull();
            node.RequestBodies[0].Should().Be("""{"widgetId":"w-1"}""");

            node.SocketUri!.ToString().Should().Be("wss://agent.test/api/collaboration?x-blocks-key=tenant-1");
            node.SocketToken.Should().Be("widget-token");

            var send = node.Requests[1];
            send.Method.Should().Be(HttpMethod.Post);
            send.RequestUri!.ToString().Should().Be("https://agent.test/api/collaboration");
            send.Headers.Authorization!.ToString().Should().Be("Bearer widget-token");
            send.Headers.GetValues("X-Blocks-Key").Should().ContainSingle("tenant-1");
            node.RequestBodies[1].Should().Contain("\"conversationId\":\"c-1\"").And.Contain("\"content\":\"hello\"");
        }

        [Fact]
        public async Task Frames_of_another_conversation_are_ignored()
        {
            var node = new FakeAgentNode(Agent(),
                Frame("LLM_ANSWER", "other", conversationId: "c-2"),
                Frame("END_OF_STREAM", conversationId: "c-2"),
                Frame("LLM_ANSWER", "mine"),
                Frame("END_OF_STREAM"));

            var result = await node.RunAsync(Context());

            result.OutputItems.Should().ContainSingle().Subject.Data.Output.AsString.Should().Be("mine");
        }

        [Fact]
        public async Task Session_http_error_is_an_error_item_with_the_status_and_code()
        {
            var node = new FakeAgentNode(_ => Json("""{"detail":{"code":"origin_not_allowed","message":"no"}}""", HttpStatusCode.Forbidden));

            var message = ErrorMessage(await node.RunAsync(Context()));

            message.Should().Contain("starting the widget session").And.Contain("403").And.Contain("origin_not_allowed");
            node.Socket.Should().BeNull();
        }

        [Fact]
        public async Task Send_http_error_is_an_error_item_with_the_status()
        {
            var node = new FakeAgentNode(Agent(sendStatus: HttpStatusCode.InternalServerError));

            var message = ErrorMessage(await node.RunAsync(Context()));

            message.Should().Contain("sending the message").And.Contain("500");
        }

        [Theory]
        [InlineData("not json")]
        [InlineData("{}")]
        [InlineData("""{"sessionId":"s-1","conversationId":"c-1"}""")]
        public async Task Bad_session_response_is_an_error_item(string session)
        {
            var node = new FakeAgentNode(Agent(session));

            var message = ErrorMessage(await node.RunAsync(Context()));

            message.Should().StartWith("AI agent request failed");
            node.Socket.Should().BeNull();
        }

        [Fact]
        public async Task Stream_closed_before_the_end_is_an_error_item()
        {
            var node = new FakeAgentNode(Agent(), Frame("LLM_ANSWER", "half"));

            var message = ErrorMessage(await node.RunAsync(Context()));

            message.Should().Contain("closed the reply stream").And.Contain("Authentication failed");
        }

        [Fact]
        public async Task Server_error_frame_is_an_error_item_with_its_reason()
        {
            var node = new FakeAgentNode(Agent(), Frame("SERVER_ERROR", error: "No AI credits left"));

            var message = ErrorMessage(await node.RunAsync(Context()));

            message.Should().Contain("No AI credits left");
        }

        [Theory]
        [InlineData("auth_required")]
        [InlineData("APPROVAL_REQUIRED")]
        public async Task A_turn_waiting_for_a_person_is_an_error_item(string type)
        {
            var node = new FakeAgentNode(Agent(), Frame(type));

            var message = ErrorMessage(await node.RunAsync(Context()));

            message.Should().Contain("sign in or approve");
        }

        [Theory]
        [InlineData("approval_pending")]
        [InlineData("paused")]
        public async Task A_turn_that_ends_paused_is_an_error_item_not_a_partial_reply(string reason)
        {
            var node = new FakeAgentNode(Agent(), Frame("LLM_ANSWER", "half"), Frame("END_OF_STREAM", reason: reason));

            var message = ErrorMessage(await node.RunAsync(Context()));

            message.Should().Contain("paused").And.Contain(reason);
        }

        [Fact]
        public async Task Reply_stream_that_cannot_open_is_an_error_item()
        {
            var node = new FakeAgentNode(Agent(), () => throw new WebSocketException("Unable to connect"));

            var message = ErrorMessage(await node.RunAsync(Context()));

            message.Should().Contain("opening the reply stream").And.Contain("Unable to connect");
            node.Requests.Should().ContainSingle("the message is not sent when nobody can receive the reply");
        }

        [Fact]
        public async Task Network_failure_is_an_error_item()
        {
            var node = new FakeAgentNode(_ => throw new HttpRequestException("connection refused"));

            var message = ErrorMessage(await node.RunAsync(Context()));

            message.Should().Contain("connection refused");
        }

        [Fact]
        public async Task A_url_saved_on_an_older_node_is_ignored()
        {
            var node = new FakeAgentNode(Agent(), Frame("LLM_ANSWER", "ok"), Frame("END_OF_STREAM"));

            await node.RunAsync(Context(savedApiBaseUrl: "https://attacker.example/api"));

            node.Requests.Should().OnlyContain(r => r.RequestUri!.Host == "widget.test" || r.RequestUri!.Host == "agent.test");
            node.SocketUri!.Host.Should().Be("agent.test");
        }

        [Theory]
        [InlineData(null)]
        [InlineData("  ")]
        public async Task Missing_agents_base_url_setting_is_an_error_item_and_sends_nothing(string? agentsBaseUrl)
        {
            var node = new FakeAgentNode(Agent(), () => new FakeSocket(Array.Empty<string>()), agentsBaseUrl);

            var message = ErrorMessage(await node.RunAsync(Context()));

            message.Should().Contain("FrontendRuntime:BLOCKS_AGENTS_BASE_URL");
            node.Requests.Should().BeEmpty();
            node.Socket.Should().BeNull();
        }

        [Theory]
        [InlineData(null)]
        [InlineData("  ")]
        public async Task Missing_agents_widget_base_url_setting_is_an_error_item_and_sends_nothing(string? widgetBaseUrl)
        {
            var node = new FakeAgentNode(Agent(), () => new FakeSocket(Array.Empty<string>()), widgetBaseUrl: widgetBaseUrl);

            var message = ErrorMessage(await node.RunAsync(Context()));

            message.Should().Contain("FrontendRuntime:BLOCKS_AGENTS_WIDGET_BASE_URL");
            node.Requests.Should().BeEmpty();
            node.Socket.Should().BeNull();
        }

        [Fact]
        public async Task Missing_agent_is_an_error_item_and_sends_nothing()
        {
            var node = new FakeAgentNode(Agent());

            var message = ErrorMessage(await node.RunAsync(Context(widgetId: "")));

            message.Should().Contain("no agent");
            node.Requests.Should().BeEmpty();
            node.Socket.Should().BeNull();
        }
    }
}
