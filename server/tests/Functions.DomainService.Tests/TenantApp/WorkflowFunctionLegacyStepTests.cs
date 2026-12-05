using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
    /// Old (v1/v2) workflow function steps of a migrated project keep the old step: raw input, one signed call per item,
    /// output <c>{ Input, Output, Parameters }</c>, old failure messages, lone-step and resume rules. Cases ported from the
    /// old ActionFunctionNodeTests (OS origin/backup/dev-2026-12-02).
    /// </summary>
    public sealed class WorkflowFunctionLegacyStepTests
    {
        private const string Tenant = "TENANT-1";
        private const string Gateway = "http://fn-gateway.test";
        private const string FunctionId = "2f4b8f3e-8e0c-4a3e-9d1f-0c3c3f6b2a11";
        private static readonly byte[] Key = Enumerable.Repeat((byte)7, 32).ToArray();
        private static readonly string KeyText = Convert.ToBase64String(Key).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private readonly ShimHandler _handler = new();
        private readonly Mock<IWorkflowAuthService> _auth = new();
        private readonly Mock<IFunctionAppTenantRepository> _tenants = new();
        private readonly FixedTime _time = new(DateTimeOffset.Parse("2026-12-05T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));

        public WorkflowFunctionLegacyStepTests()
        {
            _auth.Setup(a => a.CreateBlocksAuthorizationTokenAsync(It.IsAny<CancellationToken>())).ReturnsAsync("user-token");
            Migrated(KeyText);
        }

        private void Migrated(string? key)
        {
            var config = key is null ? new Dictionary<string, string>() : new Dictionary<string, string> { [ClassicWorkflowSignature.KeyConfig] = key };
            _tenants.Setup(t => t.GetAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(new FunctionAppTenantEntity { TenantId = Tenant, Config = config });
        }

        private ActionFunctionLegacyNode Node()
        {
            var factory = new Mock<IHttpClientFactory>();
            factory.Setup(f => f.CreateClient(FunctionGatewayCall.HttpClientName)).Returns(() => new HttpClient(_handler));
            var options = Options.Create(new FunctionAppOptions { Gateway = { BaseUrl = Gateway } });
            return new ActionFunctionLegacyNode(factory.Object, _auth.Object, options, _tenants.Object, _time);
        }

        private static WorkflowItemExecutionEntity Item(string id, BsonValue output) => new()
        {
            Id = id, WorkflowExecutionId = "exec-1", TenantId = Tenant, NodeId = "up", NodeExecutionId = "ne-1",
            NodeName = "Up", Branch = "source", ParentItemIds = [], AncestorMap = [],
            Data = new NodeOutputItemData { Output = output },
        };

        private static NodeExecutionContext Context(List<WorkflowItemExecutionEntity> items, string inputMode = "item", string? expression = null,
            bool hasUpstream = true, List<WorkflowItemExecutionEntity>? previous = null, string functionId = FunctionId) => new()
        {
            WorkflowExecutionId = "exec-1",
            TenantId = Tenant,
            Parameters = new BsonDocument { { "functionId", functionId }, { "inputMode", inputMode }, { "inputExpression", expression ?? string.Empty } },
            InputItems = items,
            IterationCount = items.Count,
            HasUpstream = hasUpstream,
            WorkflowContext = [],
            PreviousAttemptItems = previous ?? [],
        };

        private static string Run(string status, string? result = null, string? errorCode = null, string? message = null, string runId = "run_1")
            => JsonSerializer.Serialize(new { runId, status, result, errorCode, errorMessage = message, buildId = (string?)null, buildStatus = (string?)null });

        [Fact]
        public async Task An_item_is_sent_raw_and_signed_and_the_old_output_comes_back()
        {
            _handler.Reply = _ => (HttpStatusCode.OK, Run("SUCCEEDED", "{\"total\":7}"), true);

            var result = await Node().RunAsync(Context([Item("i1", new BsonDocument { { "orderId", 42 }, { "at", new BsonDateTime(new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc)) } })]));

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var sent = _handler.Requests.Should().ContainSingle().Subject;
            sent.Url.Should().Be($"{Gateway}/api/fn/{FunctionId}");
            sent.Body.Should().Be("{ \"orderId\" : 42, \"at\" : { \"$date\" : \"2026-01-02T00:00:00Z\" } }", "old: relaxed extended JSON of the item");
            sent.Headers["Authorization"].Should().Be("Bearer user-token");
            sent.Headers["x-blocks-key"].Should().Be(Tenant);
            sent.Headers[ClassicWorkflowSignature.ExecutionHeader].Should().Be("exec-1");
            sent.Headers[ClassicWorkflowSignature.TimeHeader].Should().Be(_time.GetUtcNow().ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
            sent.Headers[ClassicWorkflowSignature.SignatureHeader].Should().Be(ExpectedCallSignature(sent));
            var output = result.OutputItems.Should().ContainSingle().Subject;
            output.Data.Output["total"].AsInt32.Should().Be(7);
            output.Data.Input["orderId"].AsInt32.Should().Be(42);
            output.Data.Parameters.Should().Be(new BsonDocument { { "FunctionId", FunctionId }, { "InputMode", "item" }, { "InputExpression", string.Empty }, { "WaitTimeoutSec", BsonNull.Value } });
            output.ParentItemIds.Should().Equal("i1");
        }

        [Fact]
        public async Task Expression_input_is_filled_blank_or_null_sends_none_and_bad_json_fails_the_item()
        {
            _handler.Reply = _ => (HttpStatusCode.OK, Run("SUCCEEDED", "1"), true);

            (await Node().RunAsync(Context([Item("i1", new BsonDocument("email", "a\"b@x.io"))], "expression", "{{$json.email}}"))).IsSuccess.Should().BeTrue();
            _handler.Requests[^1].Body.Should().Be("\"a\\\"b@x.io\"");
            await Node().RunAsync(Context([Item("i1", new BsonDocument())], "expression", "  "));
            _handler.Requests[^1].Body.Should().BeNull();
            await Node().RunAsync(Context([Item("i1", new BsonDocument())], "expression", "null"));
            _handler.Requests[^1].Body.Should().BeNull();

            // Item 1 fills to {"a": 15} (valid); item 2 to {"a": 1"x"} (invalid).
            var bad = await Node().RunAsync(Context([Item("i1", new BsonDocument("v", 5)), Item("i2", new BsonDocument("v", "x"))], "expression", "{\"a\": 1{{$json.v}}}"));
            bad.IsSuccess.Should().BeFalse();
            bad.ErrorMessage.Should().Contain("Input is not valid JSON").And.EndWith("(item 2)");
            bad.OutputItems.Should().ContainSingle().Which.ParentItemIds.Should().Equal("i1");
            _handler.Requests[^1].Body.Should().Be("{\"a\": 15}");
        }

        [Fact]
        public async Task A_failed_run_stops_the_step_at_that_item_with_the_old_message_keeping_the_items_before()
        {
            var calls = 0;
            _handler.Reply = _ => ++calls == 3 ? (HttpStatusCode.OK, Run("FAILED", null, "UserRuntimeError", "card declined", "run_9"), true) : (HttpStatusCode.OK, Run("SUCCEEDED", "{}"), true);
            var items = Enumerable.Range(1, 4).Select(i => Item($"i{i}", new BsonDocument("n", i))).ToList();

            var result = await Node().RunAsync(Context(items));

            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Be("function run run_9 did not succeed (item 3 of 4; items before it succeeded): card declined");
            result.OutputItems.Select(o => o.ParentItemIds![0]).Should().Equal("i1", "i2");
            _handler.Requests.Should().HaveCount(3);
        }

        [Fact]
        public async Task A_refusal_from_the_function_fails_with_the_old_text()
        {
            _handler.Reply = _ => (HttpStatusCode.OK, "{\"refused\":\"this function cannot be invoked from a workflow\"}", true);

            var result = await Node().RunAsync(Context([Item("i1", new BsonDocument())]));

            result.ErrorMessage.Should().Be("this function cannot be invoked from a workflow");
        }

        [Theory]
        [InlineData(HttpStatusCode.NotFound, "{\"code\":\"FN_NOT_FOUND\"}", "function '" + FunctionId + "' was not found")]
        [InlineData(HttpStatusCode.ServiceUnavailable, "{\"code\":\"FN_FUNCTION_PAUSED\"}", "function '" + FunctionId + "' is not deployed")]
        [InlineData(HttpStatusCode.Unauthorized, "{\"code\":\"FN_NO_TOKEN\"}", "this function requires authentication")]
        public async Task Platform_refusals_use_the_old_step_texts(HttpStatusCode status, string body, string message)
        {
            _handler.Reply = _ => (status, body, false);

            (await Node().RunAsync(Context([Item("i1", new BsonDocument())]))).ErrorMessage.Should().Be(message);
        }

        [Fact]
        public async Task An_answer_without_the_shims_signature_is_not_read_as_an_old_run()
        {
            _handler.Reply = _ => (HttpStatusCode.OK, Run("SUCCEEDED", "{\"forged\":true}"), false);

            var result = await Node().RunAsync(Context([Item("i1", new BsonDocument())]));

            result.IsSuccess.Should().BeTrue();
            var output = result.OutputItems[0].Data.Output.AsBsonDocument;
            output.Contains("forged").Should().BeFalse();
            output["status"].AsInt32.Should().Be(200, "read like a v3 step (the function is not the migration shim)");
        }

        [Fact]
        public async Task A_lone_step_runs_once_with_the_empty_item_and_an_untaken_branch_runs_nothing()
        {
            _handler.Reply = _ => (HttpStatusCode.OK, Run("SUCCEEDED", null), true);

            var lone = await Node().RunAsync(Context([], hasUpstream: false));
            lone.IsSuccess.Should().BeTrue();
            _handler.Requests.Should().ContainSingle().Which.Body.Should().Be("{ }");
            lone.OutputItems.Should().ContainSingle().Which.ParentItemIds.Should().BeEmpty();
            lone.OutputItems[0].Data.Output.Should().Be(BsonNull.Value);

            var untaken = await Node().RunAsync(Context([], hasUpstream: true));
            untaken.IsSuccess.Should().BeTrue();
            untaken.OutputItems.Should().BeEmpty();
            _handler.Requests.Should().HaveCount(1);
        }

        [Fact]
        public async Task A_resumed_step_does_not_run_items_that_succeeded_on_the_failed_attempt()
        {
            _handler.Reply = _ => (HttpStatusCode.OK, Run("SUCCEEDED", "{}"), true);
            var done = Item("old-1", new BsonDocument("charged", "before"));
            done.ParentItemIds = ["i1"];
            done.Data = new NodeOutputItemData { Output = new BsonDocument("charged", "before") };

            var result = await Node().RunAsync(Context([Item("i1", new BsonDocument()), Item("i2", new BsonDocument())], previous: [done]));

            result.IsSuccess.Should().BeTrue();
            _handler.Requests.Should().ContainSingle();
            result.OutputItems[0].Data.Output["charged"].AsString.Should().Be("before");
        }

        [Fact]
        public async Task No_function_selected_or_a_bad_id_fail_like_the_old_step()
        {
            (await Node().RunAsync(Context([Item("i1", new BsonDocument())], functionId: " "))).ErrorMessage.Should().Be(ActionFunctionLegacyNode.NoFunctionMessage);
            (await Node().RunAsync(Context([Item("i1", new BsonDocument())], functionId: "Fn_1"))).ErrorMessage.Should().Be("function 'Fn_1' was not found");
            _handler.Requests.Should().BeEmpty();
        }

        [Fact]
        public async Task A_project_without_the_workflow_key_runs_the_step_like_v3_without_signature()
        {
            Migrated(null);
            _handler.Reply = _ => (HttpStatusCode.OK, "{\"x\":1}", false);

            var result = await Node().RunAsync(Context([Item("i1", new BsonDocument("orderId", 7))]));

            result.IsSuccess.Should().BeTrue();
            _handler.Requests[0].Headers.Keys.Should().NotContain(ClassicWorkflowSignature.SignatureHeader);
            _handler.Requests[0].Body.Should().Contain("orderId", "the v3 body of the item");
            result.OutputItems[0].Data.Output["status"].AsInt32.Should().Be(200);
        }

        [Fact]
        public void A_short_or_malformed_key_is_no_key()
        {
            ClassicWorkflowSignature.KeyOf(new Dictionary<string, string> { [ClassicWorkflowSignature.KeyConfig] = "c2hvcnQ" }).Should().BeNull();
            ClassicWorkflowSignature.KeyOf(new Dictionary<string, string> { [ClassicWorkflowSignature.KeyConfig] = KeyText + "+" }).Should().BeNull();
            ClassicWorkflowSignature.KeyOf(new Dictionary<string, string> { [ClassicWorkflowSignature.KeyConfig] = KeyText }).Should().Equal(Key);
        }

        private static string ExpectedCallSignature(SentRequest sent)
        {
            var bodyHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sent.Body ?? string.Empty)));
            var text = string.Join('\n', "v1", Tenant, FunctionId, sent.Headers[ClassicWorkflowSignature.TimeHeader], sent.Headers[ClassicWorkflowSignature.NonceHeader], "exec-1", bodyHash);
            return B64Url(HMACSHA256.HashData(Key, Encoding.UTF8.GetBytes(text)));
        }

        private static string B64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private sealed class FixedTime(DateTimeOffset now) : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => now;
        }

        private sealed record SentRequest(string Url, Dictionary<string, string> Headers, string? Body);

        /// <summary>Answers like the migration shim: when <c>signed</c>, the answer carries the shim's signature for the call's nonce.</summary>
        private sealed class ShimHandler : HttpMessageHandler
        {
            public List<SentRequest> Requests { get; } = [];
            public Func<SentRequest, (HttpStatusCode Status, string Body, bool Signed)> Reply { get; set; } = _ => (HttpStatusCode.OK, "{}", false);

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
                var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
                var sent = new SentRequest(request.RequestUri!.AbsoluteUri, headers, body);
                Requests.Add(sent);
                var (status, answer, signed) = Reply(sent);
                var response = new HttpResponseMessage(status) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
                if (signed && headers.TryGetValue(ClassicWorkflowSignature.NonceHeader, out var nonce))
                {
                    var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(answer)));
                    response.Headers.TryAddWithoutValidation(ClassicWorkflowSignature.SignatureHeader, B64Url(HMACSHA256.HashData(Key, Encoding.UTF8.GetBytes(string.Join('\n', "v1-answer", nonce, hash)))));
                }
                return response;
            }
        }
    }
}
