using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Proxy.DomainService.Services;
using Scheduler.DomainService.Services;

namespace Scheduler.DomainService.Tests
{
    /// <summary>
    /// <c>{{$VAR.name}}</c> configuration variables in a webhook schedule's header values and JSON payload: resolved
    /// once per fire for the schedule's tenant, never sent partially, and never stored or logged as a value.
    /// </summary>
    public partial class SchedulePublisherServiceTests
    {
        private const string ApiKey = "sk_live_ABCDEFGH12";

        private sealed class StubResolver(
            IReadOnlyDictionary<string, string>? values = null,
            Exception? throws = null,
            bool hang = false) : IProxyVariableResolver
        {
            public List<(List<string> Names, string TenantId)> Calls { get; } = [];

            public async Task<IReadOnlyDictionary<string, string>> ResolveAsync(
                IReadOnlyCollection<string> names, string tenantId,
                IReadOnlyDictionary<string, string>? knownIds = null, CancellationToken ct = default)
            {
                Calls.Add((names.ToList(), tenantId));
                if (hang)
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }

                if (throws is not null)
                {
                    throw throws;
                }

                var known = values ?? new Dictionary<string, string>();
                var missing = names.Where(n => !known.ContainsKey(n)).ToList();
                if (missing.Count > 0)
                {
                    throw new ProxyVariableResolutionException(missing);
                }

                return names.ToDictionary(n => n, n => known[n], StringComparer.Ordinal);
            }

            public Task<IReadOnlyDictionary<string, string>> LookupIdsAsync(
                IReadOnlyCollection<string> names, string tenantId, CancellationToken ct = default) =>
                throw new NotSupportedException();
        }

        private static Dictionary<string, string> Values(params (string Name, string Value)[] pairs) =>
            pairs.ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);

        [Fact]
        public async Task Publish_HeaderValueToken_SendsResolvedValue()
        {
            var resolver = new StubResolver(Values(("crm-key", ApiKey)));
            var schedule = WebhookSchedule(headers: new Dictionary<string, string>
            {
                ["Authorization"] = "Bearer {{$VAR.crm-key}}",
                ["X-Plain"] = "plain",
            });
            SetupSchedule(schedule);

            CreateService(HttpStatusCode.OK, resolver: resolver);
            await _service.Publish(schedule.ItemId, "tenant-1");

            var request = _sent.Should().ContainSingle().Subject;
            request.Headers.Should().Contain(h => h.Name == "Authorization" && h.Value == $"Bearer {ApiKey}");
            request.Headers.Should().Contain(h => h.Name == "X-Plain" && h.Value == "plain");
            var call = resolver.Calls.Should().ContainSingle().Subject;
            call.Names.Should().Equal("crm-key");
            call.TenantId.Should().Be("tenant-1");
        }

        [Fact]
        public async Task Publish_PayloadStringToken_SendsEscapedValueAndSignsSentBytes()
        {
            var resolver = new StubResolver(Values(("tok", "a\"b\\c")));
            var schedule = WebhookSchedule(payload: "{ \"token\": \"{{$VAR.tok}}\", \"n\": 1 }", signingSecret: "s3cret");
            SetupSchedule(schedule);

            CreateService(HttpStatusCode.OK, resolver: resolver);
            await _service.Publish(schedule.ItemId, "tenant-1");

            var request = _sent.Single();
            request.Body.Should().Be("{\"token\":\"a\\\"b\\\\c\",\"n\":1}");
            JsonDocument.Parse(request.Body!).RootElement.GetProperty("token").GetString().Should().Be("a\"b\\c");
            request.Headers.Should().Contain(h => h.Name == "x-signature-sha256" &&
                h.Value == SchedulePublisherService.ComputeSignature("s3cret", request.Body!));
        }

        [Fact]
        public async Task Publish_TokensInHeadersAndPayload_ResolvesOnceWithDistinctNames()
        {
            var resolver = new StubResolver(Values(("a", "value-of-a-123"), ("b", "value-of-b-123")));
            var schedule = WebhookSchedule(
                payload: "{\"x\":\"{{$VAR.a}}-{{$VAR.b}}\",\"list\":[\"{{$VAR.a}}\"]}",
                headers: new Dictionary<string, string> { ["X-A"] = "{{$VAR.a}}" });
            SetupSchedule(schedule);

            CreateService(HttpStatusCode.OK, resolver: resolver);
            await _service.Publish(schedule.ItemId, "tenant-1");

            resolver.Calls.Should().ContainSingle().Which.Names.Should().Equal("a", "b");
            _sent.Single().Body.Should().Be("{\"x\":\"value-of-a-123-value-of-b-123\",\"list\":[\"value-of-a-123\"]}");
        }

        [Fact]
        public async Task Publish_NoTokens_SendsPayloadVerbatimWithoutResolving()
        {
            var resolver = new StubResolver();
            var schedule = WebhookSchedule(payload: "{ \"a\" : 1 }", headers: new Dictionary<string, string> { ["X-Key"] = "k" });
            SetupSchedule(schedule);

            CreateService(HttpStatusCode.OK, resolver: resolver);
            await _service.Publish(schedule.ItemId, "tenant-1");

            _sent.Single().Body.Should().Be("{ \"a\" : 1 }");
            resolver.Calls.Should().BeEmpty();
        }

        [Fact]
        public async Task Publish_UnknownVariable_DoesNotSendAndRecords422WithNamesOnly()
        {
            var resolver = new StubResolver(Values(("known", ApiKey)));
            var schedule = WebhookSchedule(headers: new Dictionary<string, string>
            {
                ["X-Known"] = "{{$VAR.known}}",
                ["X-Gone"] = "{{$VAR.gone}}",
            });
            SetupSchedule(schedule);

            CreateService(HttpStatusCode.OK, resolver: resolver);
            await _service.Publish(schedule.ItemId, "tenant-1");

            _sent.Should().BeEmpty();
            var row = SingleRow();
            StatusOf(row).Should().Be(422);
            BodyOf(row).Should().Be("Could not resolve configuration variable(s): gone");
        }

        [Fact]
        public async Task Publish_ResolverFails_DoesNotSendAndRecordsGeneric422()
        {
            var resolver = new StubResolver(throws: new InvalidOperationException($"vault said {ApiKey}"));
            var schedule = WebhookSchedule(headers: new Dictionary<string, string> { ["X-Key"] = "{{$VAR.k}}" });
            SetupSchedule(schedule);

            CreateService(HttpStatusCode.OK, resolver: resolver);
            var act = () => _service.Publish(schedule.ItemId, "tenant-1");

            await act.Should().NotThrowAsync();
            _sent.Should().BeEmpty();
            var row = SingleRow();
            StatusOf(row).Should().Be(422);
            BodyOf(row).Should().Be("Could not resolve configuration variables.");
        }

        [Fact]
        public async Task Publish_ResolveTimesOut_DoesNotSendAndRecords422()
        {
            var resolver = new StubResolver(hang: true);
            var schedule = WebhookSchedule(headers: new Dictionary<string, string> { ["X-Key"] = "{{$VAR.k}}" });
            SetupSchedule(schedule);

            CreateService(HttpStatusCode.OK, resolver: resolver).VariableResolutionTimeout = TimeSpan.FromMilliseconds(50);
            await _service.Publish(schedule.ItemId, "tenant-1");

            _sent.Should().BeEmpty();
            BodyOf(SingleRow()).Should().Be("Could not resolve configuration variables.");
        }

        [Fact]
        public async Task Publish_NoResolverRegistered_TokenScheduleRecords422()
        {
            var schedule = WebhookSchedule(headers: new Dictionary<string, string> { ["X-Key"] = "{{$VAR.k}}" });
            SetupSchedule(schedule);

            CreateService(HttpStatusCode.OK);
            await _service.Publish(schedule.ItemId, "tenant-1");

            _sent.Should().BeEmpty();
            var row = SingleRow();
            StatusOf(row).Should().Be(422);
            BodyOf(row).Should().Be("No configuration variable resolver is available.");
        }

        [Fact]
        public async Task Publish_NoResolverRegistered_PlainScheduleStillSends()
        {
            var schedule = WebhookSchedule();
            SetupSchedule(schedule);

            CreateService(HttpStatusCode.OK);
            await _service.Publish(schedule.ItemId, "tenant-1");

            _sent.Should().ContainSingle();
            StatusOf(SingleRow()).Should().Be(200);
        }

        [Fact]
        public async Task Publish_PayloadWithTokenButInvalidJson_DoesNotSend()
        {
            var resolver = new StubResolver(Values(("n", "12345678")));
            var schedule = WebhookSchedule(payload: "{\"n\": {{$VAR.n}} }");
            SetupSchedule(schedule);

            CreateService(HttpStatusCode.OK, resolver: resolver);
            await _service.Publish(schedule.ItemId, "tenant-1");

            _sent.Should().BeEmpty();
            resolver.Calls.Should().BeEmpty();
            BodyOf(SingleRow()).Should().Be("Payload references configuration variables but is not valid JSON.");
        }

        [Fact]
        public async Task Publish_HeaderResolvesToNewline_DoesNotSendAndNamesHeaderOnly()
        {
            var resolver = new StubResolver(Values(("evil", "abc\r\nX-Injected: 1")));
            var schedule = WebhookSchedule(headers: new Dictionary<string, string> { ["X-Key"] = "{{$VAR.evil}}" });
            SetupSchedule(schedule);

            CreateService(HttpStatusCode.OK, resolver: resolver);
            await _service.Publish(schedule.ItemId, "tenant-1");

            _sent.Should().BeEmpty();
            var body = BodyOf(SingleRow());
            body.Should().Be("Header 'X-Key' resolved to an invalid value.");
            body.Should().NotContain("Injected");
        }

        [Fact]
        public async Task Publish_ResponseEchoesSecret_StoresItMasked()
        {
            var resolver = new StubResolver(Values(("crm-key", ApiKey)));
            var schedule = WebhookSchedule(headers: new Dictionary<string, string> { ["Authorization"] = "{{$VAR.crm-key}}" });
            SetupSchedule(schedule);

            CreateService(HttpStatusCode.OK, resolver: resolver, respond: () => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"you sent {ApiKey}", Encoding.UTF8, "text/plain"),
            });
            await _service.Publish(schedule.ItemId, "tenant-1");

            var row = SingleRow();
            BodyOf(row).Should().Be("you sent ***");
            row.Snapshot.Should().NotContain(ApiKey);
        }

        [Fact]
        public async Task Publish_SnapshotKeepsTokensNotValues()
        {
            var resolver = new StubResolver(Values(("tok", ApiKey)));
            var schedule = WebhookSchedule(payload: "{\"t\":\"{{$VAR.tok}}\"}");
            SetupSchedule(schedule);

            CreateService(HttpStatusCode.OK, resolver: resolver);
            await _service.Publish(schedule.ItemId, "tenant-1");

            var snapshot = SingleRow().Snapshot;
            snapshot.Should().Contain("{{$VAR.tok}}").And.NotContain(ApiKey);
        }

        [Theory]
        [InlineData("{{$var.k}}")]
        [InlineData("{{ $VAR.k }}")]
        [InlineData("{{$VAR.a b}}")]
        public async Task Publish_TextOutsideTheGrammar_IsSentLiterally(string value)
        {
            var resolver = new StubResolver();
            var schedule = WebhookSchedule(headers: new Dictionary<string, string> { ["X-Key"] = value });
            SetupSchedule(schedule);

            CreateService(HttpStatusCode.OK, resolver: resolver);
            await _service.Publish(schedule.ItemId, "tenant-1");

            _sent.Single().Headers.Should().Contain(h => h.Name == "X-Key" && h.Value == value);
            resolver.Calls.Should().BeEmpty();
        }

        [Fact]
        public async Task Publish_TokenInHeaderNameOrPropertyName_IsNotResolved()
        {
            var resolver = new StubResolver();
            var schedule = WebhookSchedule(
                payload: "{\"{{$VAR.k}}\":1}",
                headers: new Dictionary<string, string> { ["X-{{$VAR.k}}"] = "v" });
            SetupSchedule(schedule);

            CreateService(HttpStatusCode.OK, resolver: resolver);
            await _service.Publish(schedule.ItemId, "tenant-1");

            var request = _sent.Single();
            request.Body.Should().Be("{\"{{$VAR.k}}\":1}");
            resolver.Calls.Should().BeEmpty();
        }
    }
}
