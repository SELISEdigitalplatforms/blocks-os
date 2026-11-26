using System.Net;
using System.Text;
using Blocks.Genesis;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using Moq;
using Proxy.DomainService.Services;
using Serilog;
using Serilog.Extensions.Logging;
using Workflow.DomainService.Entities;
using Workflow.DomainService.Logging;
using Workflow.DomainService.Nodes;
using Workflow.DomainService.Nodes.ActionHttpRequestV1;
using Workflow.DomainService.Services;
using Blocks.Genesis.Entities.Logic;

namespace Workflow.DomainService.Tests
{
    public class ActionHttpRequestV1NodeTests
    {
        private sealed class FakeVariableResolver : IProxyVariableResolver
        {
            public Task<IReadOnlyDictionary<string, string>> LookupIdsAsync(
                IReadOnlyCollection<string> names, string tenantId, CancellationToken ct = default) =>
                Task.FromResult<IReadOnlyDictionary<string, string>>(
                    names.ToDictionary(n => n, n => "id-" + n, StringComparer.Ordinal));

            public Task<IReadOnlyDictionary<string, string>> ResolveAsync(
                IReadOnlyCollection<string> names,
                string tenantId,
                IReadOnlyDictionary<string, string>? knownIds = null,
                CancellationToken ct = default)
            {
                IReadOnlyDictionary<string, string> values = names
                    .ToDictionary(name => name, name => name == "bbb" ? "resolved-bbb" : "");

                return Task.FromResult(values);
            }
        }

        private sealed class CaptureHandler : HttpMessageHandler
        {
            private readonly string _responseBody;

            public CaptureHandler(string responseBody = "{\"ok\":true}")
            {
                _responseBody = responseBody;
            }

            public string? Content { get; private set; }

            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request,
                CancellationToken cancellationToken)
            {
                Content = request.Content == null
                    ? null
                    : await request.Content.ReadAsStringAsync(cancellationToken);

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(_responseBody)
                };
            }
        }

        private sealed class TestHttpClientFactory : IHttpClientFactory
        {
            private readonly HttpMessageHandler _handler;

            public TestHttpClientFactory(HttpMessageHandler handler)
            {
                _handler = handler;
            }

            public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
        }

        private static WorkflowItemExecutionEntity Item() => new()
        {
            Id = "item-1",
            WorkflowExecutionId = "exec-1",
            TenantId = "tenant-1",
            NodeId = "node-1",
            NodeExecutionId = "ne-1",
            NodeName = "Trigger",
            Branch = "source",
            ParentItemIds = new List<string>(),
            AncestorMap = new Dictionary<string, string>(),
            Data = new NodeOutputItemData { Output = new BsonDocument() },
        };

        [Fact]
        public async Task RunAsync_LowercaseHaveBody_SendsResolvedVariableBody()
        {
            var handler = new CaptureHandler();
            var services = new ServiceCollection()
                .AddSingleton<IProxyVariableResolver, FakeVariableResolver>()
                .BuildServiceProvider();
            var parameters = new BsonDocument
            {
                { "httpMethod", "POST" },
                { "url", "https://example.test/post" },
                { "haveQueryParameters", false },
                { "queryParameters", new BsonDocument() },
                { "haveHeaders", false },
                { "headers", new BsonDocument() },
                { "haveBody", false },
                { "bodyContentType", "json" },
                { "body", "{\"data\":\"{{$VAR.bbb}}\"}" },
                { "havebody", true },
            };
            var context = new NodeExecutionContext
            {
                WorkflowExecutionId = "exec-1",
                TenantId = "tenant-1",
                Parameters = parameters,
                InputItems = new List<WorkflowItemExecutionEntity> { Item() },
                IterationCount = 1,
                WorkflowContext = new BsonDocument(),
                ServiceProvider = services,
            };
            var node = new ActionHttpRequestV1Node(
                new TestHttpClientFactory(handler),
                Mock.Of<IWorkflowAuthService>(),
                Mock.Of<IClientCredentialTokenService>(),
                NullLogger<ActionHttpRequestV1Node>.Instance,
                TestOutboundGuard.ResolvingTo(),
                Mock.Of<IWorkflowFileResolver>());

            var result = await node.RunAsync(context);

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            handler.Content.Should().Be("{\"data\":\"resolved-bbb\"}");
        }

        [Fact]
        public async Task RunAsync_RootJsonArray_SplitsIntoOneItemPerElement()
        {
            var result = await RunWithResponse("[{\"id\":1},{\"id\":2}]");

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            result.OutputItems.Should().HaveCount(2);
            result.OutputItems[0].Data.Output["id"].ToInt32().Should().Be(1);
            result.OutputItems[1].Data.Output["id"].ToInt32().Should().Be(2);
        }

        [Theory]
        [InlineData("47092838")]
        [InlineData("true")]
        [InlineData("\"hello\"")]
        public async Task RunAsync_RootJsonScalar_StoresThatValue(string responseBody)
        {
            var result = await RunWithResponse(responseBody);

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            result.OutputItems.Should().ContainSingle();
            var output = result.OutputItems[0].Data.Output;
            output.IsBsonDocument.Should().BeFalse();
            output.ToString().Should().Be(responseBody == "\"hello\"" ? "hello" : responseBody);
        }

        [Fact]
        public async Task RunAsync_NonJsonBody_ProducesErrorItem()
        {
            var result = await RunWithResponse("not-json");

            result.OutputItems.Should().ContainSingle();
            var output = result.OutputItems[0].Data.Output.AsBsonDocument;
            output["error"].AsBoolean.Should().BeTrue();
            output.Contains("message").Should().BeTrue();
        }

        // ----- Body is a JSON template (PKG-20 / PKG-23) ------------------------------------

        private static WorkflowItemExecutionEntity ItemWith(string id, BsonDocument output)
        {
            var item = Item();
            item.Id = id;
            item.Data = new NodeOutputItemData { Output = output };
            return item;
        }

        private static async Task<(NodeExecutionResult Result, List<string?> Sent)> RunWithBody(
            string bodyContentType, string body, params WorkflowItemExecutionEntity[] items)
        {
            var sent = new List<string?>();
            var handler = new RecordingHandler(sent);
            var context = new NodeExecutionContext
            {
                WorkflowExecutionId = "exec-1",
                TenantId = "tenant-1",
                Parameters = new BsonDocument
                {
                    { "httpMethod", "POST" },
                    { "url", "https://example.test/post" },
                    { "bodyContentType", bodyContentType },
                    { "body", body },
                    { "havebody", true },
                },
                InputItems = items.Length > 0 ? items.ToList() : new List<WorkflowItemExecutionEntity> { Item() },
                IterationCount = items.Length > 0 ? items.Length : 1,
                WorkflowContext = new BsonDocument(),
            };
            var node = new ActionHttpRequestV1Node(
                new TestHttpClientFactory(handler),
                Mock.Of<IWorkflowAuthService>(),
                Mock.Of<IClientCredentialTokenService>(),
                NullLogger<ActionHttpRequestV1Node>.Instance,
                TestOutboundGuard.ResolvingTo(),
                Mock.Of<IWorkflowFileResolver>());
            return (await node.RunAsync(context), sent);
        }

        private sealed class RecordingHandler(List<string?> sent) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                sent.Add(request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken));
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"ok\":true}") };
            }
        }

        [Fact]
        public async Task RunAsync_JsonBodyInvalidAfterFill_FailsTheStepAndSendsNothing()
        {
            // Was: an error item on a successful step.
            var (result, sent) = await RunWithBody("json", "{\"a\": {{$json.name}} {{$json.name}}}",
                ItemWith("i1", new BsonDocument("name", "Bob")));

            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().StartWith("Body is not valid JSON after filling in values:")
                .And.Contain("(line 1, position").And.EndWith("(item 1)");
            result.ErrorMessage.Should().NotContain("Bob", "the filled body can carry secrets and is never echoed");
            sent.Should().BeEmpty();
        }

        [Fact]
        public async Task RunAsync_JsonBodyValuesWithQuotes_AreEscaped()
        {
            var (result, sent) = await RunWithBody("json",
                "{\"slug\": \"{{$json.output.slug}}\", \"name\": {{$json.name}}, \"u\": \"{{$json.u}}\"}",
                ItemWith("i1", new BsonDocument { { "slug", "\"my-post\"" }, { "name", "Bob \"B\" Smith" }, { "u", "日本 ✓" } }));

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            using var doc = System.Text.Json.JsonDocument.Parse(sent.Single()!);
            doc.RootElement.GetProperty("slug").GetString().Should().Be("\"my-post\"");
            doc.RootElement.GetProperty("name").GetString().Should().Be("Bob \"B\" Smith");
            doc.RootElement.GetProperty("u").GetString().Should().Be("日本 ✓");
        }

        [Fact]
        public async Task RunAsync_TextBody_IsFilledRawAsBefore()
        {
            var (result, sent) = await RunWithBody("text", "say \"{{$json.q}}\"",
                ItemWith("i1", new BsonDocument("q", "a\"b")));

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            sent.Single().Should().Be("say \"a\"b\"");
        }

        [Fact]
        public async Task RunAsync_BlankJsonBody_SendsNoBody()
        {
            var (result, sent) = await RunWithBody("json", "   ");

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            sent.Single().Should().BeNull();
        }

        [Fact]
        public async Task RunAsync_InvalidJsonBodyOnALaterItem_FailsTheStepAndKeepsEarlierItems()
        {
            var (result, sent) = await RunWithBody("json", "{\"a\": 1{{$json.v}}}",
                ItemWith("i1", new BsonDocument("v", 5)),
                ItemWith("i2", new BsonDocument("v", "x")));

            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().EndWith("(item 2)");
            sent.Should().ContainSingle().Which.Should().Be("{\"a\": 15}");
            result.OutputItems.Should().ContainSingle();
        }

        private static async Task<NodeExecutionResult> RunWithResponse(string responseBody)
        {
            var services = new ServiceCollection()
                .AddSingleton<IProxyVariableResolver, FakeVariableResolver>()
                .BuildServiceProvider();
            var context = new NodeExecutionContext
            {
                WorkflowExecutionId = "exec-1",
                TenantId = "tenant-1",
                Parameters = new BsonDocument
                {
                    { "httpMethod", "GET" },
                    { "url", "https://example.test/items" },
                },
                InputItems = new List<WorkflowItemExecutionEntity> { Item() },
                IterationCount = 1,
                WorkflowContext = new BsonDocument(),
                ServiceProvider = services,
            };
            var node = new ActionHttpRequestV1Node(
                new TestHttpClientFactory(new CaptureHandler(responseBody)),
                Mock.Of<IWorkflowAuthService>(),
                Mock.Of<IClientCredentialTokenService>(),
                NullLogger<ActionHttpRequestV1Node>.Instance,
                TestOutboundGuard.ResolvingTo(),
                Mock.Of<IWorkflowFileResolver>());

            return await node.RunAsync(context);
        }
    }

    /// <summary>
    /// The step with every body type end to end: a fake Storage (driver and download server) and a recording
    /// endpoint. Covers the legacy and tolerant reads (H11, H15, C17), the spec examples, step failure for
    /// E2–E13 (A1, C13), the outbound guard before files (C14), temp files (C10) and what is logged or kept
    /// (C9).
    /// </summary>
    public sealed class ActionHttpRequestV1NodeBodyTests : IDisposable
    {
        private static readonly byte[] TextFile = "hello world"u8.ToArray();
        private readonly FakeStorage _storage = new();
        private readonly Endpoint _endpoint = new();
        private readonly RecordingResolver _resolver;

        public ActionHttpRequestV1NodeBodyTests()
        {
            _storage.Add("f1", "a.pdf", TextFile).Add("f2", "b.png", [1, 2, 3]);
            _resolver = new RecordingResolver(_storage.Resolver());
        }

        public void Dispose() => BlocksContext.SetContext(null, false);

        private static WorkflowItemExecutionEntity Item(string id, BsonDocument output) => new()
        {
            Id = id,
            WorkflowExecutionId = "exec-1",
            TenantId = "tenant-1",
            NodeId = "node-1",
            NodeExecutionId = "ne-1",
            NodeName = "Trigger",
            Branch = "source",
            ParentItemIds = new List<string>(),
            AncestorMap = new Dictionary<string, string>(),
            Data = new NodeOutputItemData { Output = output },
        };

        private static BsonDocument Example1Input() => new()
        {
            { "files", new BsonArray { new BsonDocument { { "fileId", "f1" }, { "name", "a.pdf" }, { "contentType", "application/pdf" }, { "size", 11 } } } },
            { "body", new BsonDocument("title", "Q3") },
        };

        private static BsonDocument Parameters(BsonValue? bodyContentType, BsonValue? body, BsonDocument? headers = null, string url = "https://example.test/post")
        {
            var parameters = new BsonDocument
            {
                { "httpMethod", "POST" },
                { "url", url },
                { "havebody", true },
            };
            if (bodyContentType is not null) parameters["bodyContentType"] = bodyContentType;
            if (body is not null) parameters["body"] = body;
            if (headers is not null)
            {
                parameters["haveHeaders"] = true;
                parameters["headers"] = headers;
            }
            return parameters;
        }

        private async Task<NodeExecutionResult> Run(
            BsonDocument parameters,
            BsonDocument[]? inputs = null,
            IWorkflowOutboundGuard? guard = null,
            NodeExecutionLog? log = null,
            CancellationToken ct = default)
        {
            var items = (inputs ?? [new BsonDocument()]).Select((output, i) => Item($"i{i + 1}", output)).ToList();
            var context = new NodeExecutionContext
            {
                WorkflowExecutionId = "exec-1",
                TenantId = "tenant-1",
                OrganizationId = "org-1",
                Parameters = parameters,
                InputItems = items,
                IterationCount = items.Count,
                WorkflowContext = new BsonDocument(),
                CancellationToken = ct,
                Log = log ?? NodeExecutionLog.Null,
            };
            var node = new ActionHttpRequestV1Node(
                new NamedClientFactory().Otherwise(_endpoint),
                Mock.Of<IWorkflowAuthService>(),
                Mock.Of<IClientCredentialTokenService>(),
                NullLogger<ActionHttpRequestV1Node>.Instance,
                guard ?? TestOutboundGuard.ResolvingTo(),
                _resolver);
            return await node.RunAsync(context);
        }

        private static BsonArray Rows(params (string Key, string Type, BsonValue Value)[] rows) =>
            new(rows.Select(r => new BsonDocument { { "key", r.Key }, { "type", r.Type }, { "value", r.Value } }));

        // ----- Legacy and tolerant reads (H11, H15, C17) -------------------------------------------------------

        [Theory]
        [InlineData("")]
        [InlineData("json")]
        [InlineData("JSON")]
        [InlineData("application/vnd.x")]
        [InlineData(null)]
        public async Task H11_H15_a_legacy_or_unknown_body_type_sends_json(string? bodyContentType)
        {
            var result = await Run(Parameters(bodyContentType is null ? null : (BsonValue)bodyContentType, "{\"a\":1}"));

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var sent = _endpoint.Requests.Should().ContainSingle().Subject;
            Encoding.UTF8.GetString(sent.Body!).Should().Be("{\"a\":1}");
            sent.ContentType!.ToString().Should().Be("application/json; charset=utf-8");
            _storage.Calls.Should().BeEmpty();
        }

        [Theory]
        [InlineData(3)]
        [InlineData(true)]
        public async Task H15_a_body_type_that_is_not_text_sends_json(object bodyContentType)
        {
            var result = await Run(Parameters(BsonValue.Create(bodyContentType), "{\"a\":1}"));

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            _endpoint.Requests.Single().ContentType!.MediaType.Should().Be("application/json");
        }

        [Fact]
        public async Task H15_an_object_body_type_sends_json()
        {
            var result = await Run(Parameters(new BsonDocument("x", 1), "{\"a\":1}"));

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            _endpoint.Requests.Single().ContentType!.MediaType.Should().Be("application/json");
        }

        [Fact]
        public async Task C17_E13_a_text_body_for_multipart_fails_the_step_and_sends_nothing()
        {
            var result = await Run(Parameters("multipart", "hello"));

            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Be("Body does not match the body type 'multipart': expected a list of parts. (item 1)");
            _endpoint.Requests.Should().BeEmpty();
        }

        [Fact]
        public async Task C17_an_object_or_array_body_loads_and_a_mismatch_fails_with_E13()
        {
            var objectForText = await Run(Parameters("text", new BsonDocument("a", "1")));
            var arrayForJson = await Run(Parameters("json", new BsonArray { 1 }));

            objectForText.ErrorMessage.Should().Be("Body does not match the body type 'text': expected text. (item 1)");
            arrayForJson.ErrorMessage.Should().Be("Body does not match the body type 'json': expected text. (item 1)");
            _endpoint.Requests.Should().BeEmpty();
        }

        [Fact]
        public async Task H11_iso_date_text_in_a_text_body_or_form_value_is_sent_as_written()
        {
            var text = await Run(Parameters("text", "2024-05-01T10:00:00Z"));
            var form = await Run(Parameters("formUrlEncoded", new BsonDocument("at", "2024-05-01T10:00:00Z")));

            text.IsSuccess.Should().BeTrue(text.ErrorMessage);
            form.IsSuccess.Should().BeTrue(form.ErrorMessage);
            Encoding.UTF8.GetString(_endpoint.Requests[0].Body!).Should().Be("2024-05-01T10:00:00Z");
            Encoding.UTF8.GetString(_endpoint.Requests[1].Body!).Should().Be("at=2024-05-01T10%3A00%3A00Z");
        }

        // ----- Spec examples -----------------------------------------------------------------------------------

        [Fact]
        public async Task Example1_multipart_sends_the_text_part_and_the_storage_file()
        {
            var body = Rows(("title", "text", "{{$json.body.title}}"), ("doc", "file", "{{$json.files[0].fileId}}"));

            var result = await Run(Parameters("multipart", body), [Example1Input()]);

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var sent = _endpoint.Requests.Single();
            sent.ContentType!.MediaType.Should().Be("multipart/form-data");
            sent.Parts.Select(p => p.Name).Should().Equal("title", "doc");
            Encoding.UTF8.GetString(sent.Parts[0].Bytes).Should().Be("Q3");
            sent.Parts[1].FileName.Should().Be("a.pdf");
            sent.Parts[1].ContentType.Should().Be("application/pdf");
            sent.Parts[1].Bytes.Should().Equal(TextFile);
        }

        [Fact]
        public async Task H6_a_file_value_that_resolves_to_an_array_of_ids_sends_each_file()
        {
            var input = new BsonDocument("ids", new BsonArray { "f1", "f2" });

            var result = await Run(Parameters("multipart", Rows(("pics", "file", "{{$json.ids}}"))), [input]);

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            _endpoint.Requests.Single().Parts.Select(p => (p.Name, p.FileName)).Should().Equal(("pics", "a.pdf"), ("pics", "b.png"));
        }

        [Fact]
        public async Task Example2_base64_data_uri_sends_the_decoded_bytes_with_its_type()
        {
            var result = await Run(Parameters("binaryBase64", "data:text/plain;base64,aGVsbG8="));

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var sent = _endpoint.Requests.Single();
            sent.Body.Should().Equal("hello"u8.ToArray());
            sent.ContentType!.ToString().Should().Be("text/plain");
            _storage.Calls.Should().BeEmpty();
        }

        [Fact]
        public async Task Example3_form_is_url_encoded()
        {
            var result = await Run(Parameters("formUrlEncoded", new BsonDocument { { "q", "a b&c" }, { "n", "1" } }));

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var sent = _endpoint.Requests.Single();
            Encoding.UTF8.GetString(sent.Body!).Should().Be("q=a+b%26c&n=1");
            sent.ContentType!.MediaType.Should().Be("application/x-www-form-urlencoded");
        }

        [Fact]
        public async Task Example4_a_missing_file_fails_the_step_with_E7_and_sends_nothing()
        {
            var result = await Run(Parameters("multipart", Rows(("doc", "file", "missing-id"))));

            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Be(
                "File 'missing-id' in 'doc' could not be read. It is missing, or this workflow run has no access to it. (item 1)");
            _endpoint.Requests.Should().BeEmpty();
        }

        [Fact]
        public async Task Example6_eleven_file_ids_fail_with_E8_before_any_storage_call()
        {
            var ids = new BsonArray(Enumerable.Range(0, 11).Select(_ => "f1"));

            var result = await Run(Parameters("multipart", Rows(("doc", "file", ids))));

            result.ErrorMessage.Should().Be("The request has 11 files; at most 10 are allowed. (item 1)");
            _storage.Calls.Should().BeEmpty();
            _endpoint.Requests.Should().BeEmpty();
        }

        [Fact]
        public async Task H7_H10_a_binary_file_with_a_content_type_header_sends_that_type()
        {
            var result = await Run(Parameters("binary", "f1", new BsonDocument("Content-Type", "text/plain")));

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            var sent = _endpoint.Requests.Single();
            sent.Body.Should().Equal(TextFile);
            sent.ContentType!.ToString().Should().Be("text/plain");
        }

        [Fact]
        public async Task H9_a_run_without_a_caller_reads_as_the_service_principal_with_the_workflows_organization()
        {
            BlocksContext.SetContext(null, false);

            var result = await Run(Parameters("binary", "f1"));

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            _storage.Calls.Should().ContainSingle().Which.Should().Be(new FakeStorage.Call("f1", "blocks-workflow-service", "tenant-1", "org-1"));
        }

        [Fact]
        public async Task A_content_type_header_without_a_body_is_not_sent_and_no_longer_fails()
        {
            var parameters = Parameters(null, null, new BsonDocument { { "Content-Type", "text/plain" }, { "X-Trace", "t1" } });
            parameters["havebody"] = false;

            var result = await Run(parameters);

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            result.OutputItems.Should().ContainSingle().Which.IsError.Should().BeFalse();
            var sent = _endpoint.Requests.Single();
            sent.Body.Should().BeNull();
            sent.Headers.GetValues("X-Trace").Should().Equal("t1");
        }

        // ----- Step failure and earlier items (A1, C13) -------------------------------------------------------

        [Fact]
        public async Task C13_a_body_error_on_a_later_item_fails_the_step_and_keeps_the_earlier_items()
        {
            var body = Rows(("doc", "file", "{{$json.id}}"));

            var result = await Run(Parameters("multipart", body), [new BsonDocument("id", "f1"), new BsonDocument("id", "  ")]);

            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Be("Multipart part 'doc' has no file ID. (item 2)");
            result.OutputItems.Should().ContainSingle();
            _endpoint.Requests.Should().ContainSingle();
        }

        [Fact]
        public async Task C14_a_refused_url_is_an_error_item_and_reads_no_file()
        {
            var result = await Run(Parameters("binary", "f1", url: "http://127.0.0.1/x"), guard: TestOutboundGuard.ResolvingTo(IPAddress.Loopback));

            result.IsSuccess.Should().BeTrue();
            result.OutputItems.Should().ContainSingle().Which.IsError.Should().BeTrue();
            _storage.Calls.Should().BeEmpty();
            _endpoint.Requests.Should().BeEmpty();
        }

        // ----- Temp files (C10) --------------------------------------------------------------------------------

        [Fact]
        public async Task C10_temp_files_are_deleted_after_a_successful_send()
        {
            var result = await Run(Parameters("multipart", Rows(("a", "file", "f1"), ("b", "file", "f2"))));

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            _resolver.TempPaths.Should().HaveCount(2).And.OnlyContain(path => !File.Exists(path));
        }

        [Fact]
        public async Task C10_temp_files_are_deleted_after_a_failed_send()
        {
            _endpoint.Status = HttpStatusCode.InternalServerError;

            var result = await Run(Parameters("binary", "f1"));

            result.OutputItems.Should().ContainSingle().Which.IsError.Should().BeTrue();
            _resolver.TempPaths.Should().ContainSingle().Which.Should().Match(path => !File.Exists(path));
        }

        [Fact]
        public async Task C10_temp_files_are_deleted_after_a_failure_while_reading_files()
        {
            _storage.Server.Failures["f2"] = HttpStatusCode.NotFound;

            var result = await Run(Parameters("multipart", Rows(("a", "file", "f1"), ("b", "file", "f2"))));

            result.ErrorMessage.Should().Be("File 'f2' could not be downloaded (status 404). (item 1)");
            _resolver.TempPaths.Should().ContainSingle().Which.Should().Match(path => !File.Exists(path));
        }

        [Fact]
        public async Task C10_temp_files_are_deleted_when_the_run_is_cancelled_while_files_are_read()
        {
            // f1 is on disk when the run is cancelled during f2's download.
            _storage.Server.Stalls.Add("f2");
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

            var result = await Run(Parameters("multipart", Rows(("a", "file", "f1"), ("b", "file", "f2"))), ct: cts.Token);

            result.OutputItems.Should().ContainSingle().Which.IsError.Should().BeTrue();
            _endpoint.Requests.Should().BeEmpty();
            _resolver.TempPaths.Should().ContainSingle().Which.Should().Match(path => !File.Exists(path));
        }

        // ----- What is logged and kept (C9) --------------------------------------------------------------------

        [Fact]
        public async Task C9_logs_errors_and_outputs_never_carry_the_body_base64_or_a_url()
        {
            var sink = new LogSink();
            using var factory = new SerilogLoggerFactory(
                new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(sink).CreateLogger(), dispose: true);
            var execution = new WorkflowExecutionEntity
            {
                Id = "exec-1",
                TenantId = "tenant-1",
                WorkflowId = "wf-1",
                WorkflowName = "wf",
                WorkflowSnapshot = new WorkflowEntity { ItemId = "wf-1", Name = "wf", TenantId = "tenant-1" },
                TriggerMetadata = new TriggerMetadata(),
                TraceId = "0af7651916cd43dd8448eb211c80319c",
            };
            var log = new WorkflowExecutionLogger(factory.CreateLogger<WorkflowExecutionLogger>()).For(execution).ForNode("n1", 1);
            const string Secret = "c2VjcmV0LWJvZHktenotNDcxMQ=="; // "secret-body-zz-4711"
            _storage.Server.Failures["f2"] = HttpStatusCode.Forbidden;

            var ok = await Run(Parameters("binaryBase64", Secret), log: log);
            var failed = await Run(Parameters("multipart", Rows(("t", "text", "zz-text-4711"), ("doc", "file", "f2"))), log: log);

            var data = ok.OutputItems.Single().Data;
            var everything = string.Join("\n", sink.Lines)
                + data.Input.ToJson() + data.Output.ToJson()
                + failed.ErrorMessage;
            everything.Should().NotContain(Secret).And.NotContain("secret-body").And.NotContain("zz-text-4711")
                .And.NotContain(FakeStorage.UrlPrefix);
            // Parameters are the configured ones (the base64 text as saved), never the decoded bytes.
            data.Parameters.Should().Be(Parameters("binaryBase64", Secret));
            data.Parameters.ToJson().Should().NotContain("secret-body");
            sink.Lines.Should().Contain(line => line.Contains("FileDownloadFailed"));
        }

        private sealed class LogSink : Serilog.Core.ILogEventSink
        {
            public List<string> Lines { get; } = new();

            public void Emit(Serilog.Events.LogEvent logEvent) =>
                Lines.Add(logEvent.RenderMessage() + " " + string.Join(" ", logEvent.Properties.Select(p => p.Value.ToString())));
        }
    }
}
