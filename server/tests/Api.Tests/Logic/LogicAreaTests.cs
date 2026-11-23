using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Api.Composition;
using Api.Composition.Logic;
using Blocks.Genesis.Entities.Logic;
using Blocks.Hosting.Routing;
using DomainService.Notification;
using DomainService.Shared;
using FluentAssertions;
using Functions.DomainService.Dtos.Requests;
using Functions.DomainService.Dtos.Responses;
using Functions.DomainService.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Moq;
using Workflow.DomainService.Logging;
using Workflow.DomainService.Services;

namespace Api.Tests.Logic;

/// <summary>
/// The logic area in the merged Api (design §7.3, §7.4): its response headers keep a function's own
/// <c>Content-Security-Policy: sandbox</c> and <c>Cache-Control</c>, webhooks take 50 MiB of files, its filters run on its
/// controllers only, the notifier's GET still reads a body, <c>Health/SaveHealth</c> still takes <c>Emails</c>, and
/// execution history is read from the merged service's collection and the two old ones.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class LogicAreaTests(ApiFactory api)
{
    private HttpClient UserClient()
    {
        var client = api.CreateTenantClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.TestToken());
        return client;
    }

    // ---- function and proxy answers keep their own headers (Review Focus) ----

    [Theory]
    [InlineData("/api/logic/fn/fn-1/page")]
    // The old path, rewritten to the logic area first.
    [InlineData("/api/fn/fn-1/page")]
    public async Task A_function_answering_HTML_keeps_its_CSP_sandbox_and_Cache_Control(string path)
    {
        var invocation = new Mock<IFunctionInvocationService>();
        invocation.Setup(s => s.InvokeHttpAsync(api.TenantId, "fn-1", It.IsAny<InvokeFunctionRequestDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new InvokeResultDto
            {
                RunId = "run-1",
                Status = "SUCCEEDED",
                RespondSynchronously = true,
                Result = """{"statusCode":200,"headers":{"content-type":"text/html; charset=utf-8","cache-control":"max-age=60","etag":"\"v1\""},"body":"<html><body>hi</body></html>"}""",
            });
        using var _ = TestOverrides.Use(invocation.Object);
        using var client = api.CreateTenantClient();
        client.DefaultRequestHeaders.Add("x-blocks-key", api.TenantId);

        using var response = await client.GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        response.Headers.GetValues("Content-Security-Policy").Should().Equal("sandbox");
        response.Headers.CacheControl!.ToString().Should().Be("max-age=60");
        response.Headers.ETag!.ToString().Should().Be("\"v1\"");
        response.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        // logic's /api headers are nosniff and HSTS only: no console framing or referrer headers on a function's answer.
        response.Headers.Contains("X-Frame-Options").Should().BeFalse();
        response.Headers.Contains("Referrer-Policy").Should().BeFalse();
        response.Headers.Contains("Pragma").Should().BeFalse();
        (await response.Content.ReadAsStringAsync()).Should().Be("<html><body>hi</body></html>");
    }

    /// <summary>
    /// Ported from the old logic <c>SecurityHeadersTests.Apply_ApiAndSwaggerGetNoSpaPolicyOrFrameBan</c> (its /api rows):
    /// on logic's /api paths no console policy, frame ban or cache header is added; nosniff is.
    /// </summary>
    [Theory]
    [InlineData("/api/logic/fn/abc")]
    [InlineData("/API/LOGIC/Workflow/Get")]
    [InlineData("/api/Workflow/Get")]
    [InlineData("/api/logic/NoSuchController/NoSuchAction")]
    public async Task Logic_api_paths_get_no_console_policy_or_frame_ban(string path)
    {
        using var client = api.CreateTenantClient();

        using var response = await client.GetAsync(path);

        response.Headers.Contains("Content-Security-Policy").Should().BeFalse(path);
        response.Headers.Contains("X-Frame-Options").Should().BeFalse(path);
        response.Headers.Contains("Cache-Control").Should().BeFalse(path);
        response.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
    }

    [Fact]
    public async Task Another_areas_api_path_still_gets_its_own_headers()
    {
        using var client = api.CreateTenantClient();

        using var response = await client.GetAsync("/api/os/NoSuchController/NoSuchAction");

        response.Headers.GetValues("X-Frame-Options").Should().Equal("DENY");
        response.Headers.GetValues("Referrer-Policy").Should().Equal("no-referrer");
    }

    [Theory]
    [InlineData("/api/logic/proxy/gateway/no-such-proxy/v1/items")]
    [InlineData("/api/proxy/gateway/no-such-proxy/v1/items")]
    public async Task The_proxy_gateway_is_served_under_the_logic_area_and_keeps_its_sandbox_headers(string path)
    {
        using var client = api.CreateTenantClient();
        client.DefaultRequestHeaders.Add("x-blocks-key", api.TenantId);

        using var response = await client.GetAsync(path);

        // An unknown slug under the default (token) policy: 401 before 404, from the gateway itself.
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Headers.GetValues("Content-Security-Policy").Should().Equal("sandbox");
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        body["code"]!.GetValue<string>().Should().StartWith("PROXY_");
        // Text returned to callers keeps the old path (bodies unchanged); the old URL still works through the rewrite.
        body["instance"]!.GetValue<string>().Should().Be("/api/proxy/gateway/no-such-proxy/v1/items");
    }

    [Fact]
    public void Paths_recorded_for_proxy_calls_use_the_logic_area_prefix()
    {
        global::Proxy.DomainService.ProxyGatewayPaths.Prefix.Should().Be("/api/logic/proxy/gateway");
        global::Proxy.DomainService.ProxyGatewayPaths.RequestPath("slug", "").Should().Be("/api/logic/proxy/gateway/slug");
        global::Proxy.DomainService.ProxyGatewayPaths.RequestPath("slug", "v1/items").Should().Be("/api/logic/proxy/gateway/slug/v1/items");
        LogicPaths.ForCaller("/api/logic/proxy/gateway/slug/x").Should().Be("/api/proxy/gateway/slug/x");
        LogicPaths.ForCaller("/api/LOGIC/fn/f/x").Should().Be("/api/fn/f/x");
        LogicPaths.ForCaller("/api/logical/x").Should().Be("/api/logical/x");
    }

    // ---- webhooks take 50 MiB of files ----

    /// <summary>Kestrel's body limit as a feature, enforced while the body is read (TestServer has none of its own).</summary>
    private sealed class BodyLimit(long limit) : IHttpMaxRequestBodySizeFeature
    {
        public bool IsReadOnly => false;
        public long? MaxRequestBodySize { get; set; } = limit;
    }

    private sealed class LimitedStream(Stream inner, BodyLimit limit) : Stream
    {
        private long _read;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Count(await inner.ReadAsync(buffer, cancellationToken));
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private int Count(int n)
        {
            _read += n;
            if (limit.MaxRequestBodySize is { } max && _read > max)
            {
                throw new Microsoft.AspNetCore.Http.BadHttpRequestException("Request body too large.", StatusCodes.Status413PayloadTooLarge);
            }

            return n;
        }
    }

    private const long KestrelDefaultLimit = 30_000_000;

    private async Task<(HttpContext Context, BodyLimit Limit)> SendAsync(string path, byte[] body, string contentType)
    {
        var limit = new BodyLimit(KestrelDefaultLimit);
        var context = await api.Server.SendAsync(c =>
        {
            c.Request.Method = HttpMethods.Post;
            c.Request.Host = new HostString(ApiFactory.TenantHost);
            c.Request.Path = path;
            c.Request.ContentType = contentType;
            c.Request.ContentLength = body.Length;
            c.Features.Set<IHttpMaxRequestBodySizeFeature>(limit);
            c.Request.Body = new LimitedStream(new MemoryStream(body), limit);
        });
        return (context, limit);
    }

    private static (byte[] Body, string ContentType) Multipart(int fileBytes)
    {
        using var form = new MultipartFormDataContent("webhook-boundary");
        form.Add(new StringContent("value"), "field");
        form.Add(new ByteArrayContent(new byte[fileBytes]), "file", "big.bin");
        using var buffer = new MemoryStream();
        form.CopyTo(buffer, null, CancellationToken.None);
        return (buffer.ToArray(), form.Headers.ContentType!.ToString());
    }

    [Theory]
    [InlineData("/api/logic/Workflow/Webhook/{0}/wf-1/hook-1")]
    [InlineData("/api/logic/Workflow/webhook-test/{0}/wf-1/hook-1")]
    // The old path: the legacy rewrite runs first, so the raise sees the area path.
    [InlineData("/api/Workflow/Webhook/{0}/wf-1/hook-1")]
    public async Task A_40_MiB_webhook_is_accepted(string template)
    {
        var (body, contentType) = Multipart(40 * 1024 * 1024);

        var (context, limit) = await SendAsync(string.Format(System.Globalization.CultureInfo.InvariantCulture, template, api.TenantId), body, contentType);

        limit.MaxRequestBodySize.Should().Be(WebhookIntakeLimits.RequestSizeLimitBytes, "the webhook limit is raised before anything reads the body");
        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK, "the 40 MiB request is accepted (the workflow does not exist: 200 with its status)");
    }

    [Fact]
    public async Task Other_logic_paths_keep_the_default_body_limit()
    {
        var (body, contentType) = Multipart(1024);

        var (_, limit) = await SendAsync("/api/logic/Workflow/GetAll", body, contentType);

        limit.MaxRequestBodySize.Should().Be(KestrelDefaultLimit);
    }

    [Theory]
    [InlineData("/api/logic/Workflow/Webhook/t/w/h", true)]
    [InlineData("/api/LOGIC/workflow/webhook/t/w/h", true)]
    [InlineData("/api/logic/Workflow/webhook-test/t/w/h", true)]
    [InlineData("/api/Workflow/Webhook/t/w/h", false)]
    [InlineData("/api/logic/Workflow/Gets", false)]
    [InlineData("/api/os/Workflow/Webhook/t/w/h", false)]
    public void The_webhook_path_constants_are_under_the_logic_area(string path, bool webhook) =>
        WebhookBodySizeLimit.IsWebhookPath(new PathString(path)).Should().Be(webhook);

    // ---- logic's filters run on logic's controllers only ----

    [Fact]
    public void Logic_filters_are_on_logic_controllers_only()
    {
        var actions = api.Services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items
            .OfType<Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor>()
            .ToList();

        static IEnumerable<Type> FilterTypes(Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor action) =>
            action.FilterDescriptors.Select(f => f.Filter).OfType<TypeFilterAttribute>().Select(t => t.ImplementationType);

        foreach (var action in actions)
        {
            var area = AreaRouteConvention.AreaFromNamespace(action.ControllerTypeInfo.Namespace);
            var hasFunctionFilter = FilterTypes(action).Contains(typeof(FunctionExceptionFilter));
            if (area == Areas.Logic)
            {
                FilterTypes(action).Should().Contain(LogicFiltersConvention.FilterTypes, action.DisplayName);
            }
            else
            {
                hasFunctionFilter.Should().BeFalse($"{action.DisplayName} is not a logic action");
            }
        }

        actions.Should().Contain(a => AreaRouteConvention.AreaFromNamespace(a.ControllerTypeInfo.Namespace) == Areas.Logic);
    }

    [Fact]
    public void No_logic_filter_is_global()
    {
        var mvc = api.Services.GetRequiredService<IOptions<MvcOptions>>().Value;
        mvc.Filters.OfType<TypeFilterAttribute>().Select(f => f.ImplementationType).Should().NotContain(LogicFiltersConvention.FilterTypes);
        mvc.Filters.OfType<ServiceFilterAttribute>().Select(f => f.ServiceType).Should().NotContain(LogicFiltersConvention.FilterTypes);
    }

    // ---- the notifier's GET still reads its body ----

    [Theory]
    [InlineData("/api/logic/Notifier/GetUnreadNotificationsBySubscriptionFilter")]
    [InlineData("/api/Notifier/GetUnreadNotificationsBySubscriptionFilter")]
    public async Task GetUnreadNotificationsBySubscriptionFilter_reads_its_body_on_GET(string path)
    {
        GetUnreadNotificationsRequestBySubscriptionFilter? received = null;
        var notifications = new Mock<INotificationService>();
        notifications.Setup(s => s.GetUnreadNotificationsBySubscriptionFilter(It.IsAny<GetUnreadNotificationsRequestBySubscriptionFilter>()))
            .Callback<GetUnreadNotificationsRequestBySubscriptionFilter>(r => received = r)
            .ReturnsAsync([]);
        using var _ = TestOverrides.Use(notifications.Object);
        using var client = UserClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, path)
        {
            Content = new StringContent("""{"userId":"user-7","subscriptionFilterData":{"context":"orders","actionName":"created","value":"42"}}""", Encoding.UTF8, "application/json"),
        };

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        received.Should().NotBeNull();
        received!.UserId.Should().Be("user-7");
        received.SubscriptionFilterData.Should().NotBeNull();
        received.SubscriptionFilterData.Context.Should().Be("orders");
    }

    // ---- Health/SaveHealth still takes Emails ----

    [Fact]
    public async Task Health_SaveHealth_still_accepts_Emails()
    {
        using var client = UserClient();
        using var content = new StringContent($$"""
            {"projectKey":"{{api.TenantId}}","name":"logic-health-{{Guid.NewGuid():N}}","isActive":true,"intervalInSeconds":60,
             "gracePeriodInSeconds":60,"monitorSourceType":"ExternalServices","emails":["ops@example.test","oncall@example.test"]}
            """, Encoding.UTF8, "application/json");

        using var response = await client.PostAsync("/api/logic/Health/SaveHealth", content);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var text = await response.Content.ReadAsStringAsync();
        JsonNode.Parse(text)!["isSuccess"]!.GetValue<bool>().Should().BeTrue(text);
        typeof(LogicSaveHealthConfigurationRequest).GetProperty(nameof(LogicSaveHealthConfigurationRequest.Emails)).Should().NotBeNull(
            "the request logic's route binds still declares Emails, as the old driver's request did");
    }

    // ---- registrations ----

    [Fact]
    public void Execution_history_is_read_from_the_merged_services_and_the_two_old_ones()
    {
        api.Services.GetRequiredService<IOptions<ExecutionLogOptions>>().Value.Collections
            .Should().Equal("blocks-os-net-react", "blocks-os-net-react-worker", "blocks-logic", "blocks-logic-worker");
    }

    [Fact]
    public void The_Api_runs_no_logic_worker_service()
    {
        var hosted = api.Services.GetServices<IHostedService>().Select(s => s.GetType().Name).ToList();
        hosted.Should().NotContain(name => name.StartsWith("Function", StringComparison.Ordinal), "function consumers run in the composed worker (logic part)");
        hosted.Should().NotContain(name => name.Contains("Schedule", StringComparison.Ordinal) || name.Contains("Hangfire", StringComparison.Ordinal), "the scheduler runs in the composed worker (scheduler part)");
        hosted.Should().NotContain(name => name.Contains("MailBoxSync", StringComparison.Ordinal), "mailbox sync runs in the composed worker (mailboxsync part)");
    }

    [Fact]
    public void Logic_does_not_replace_the_monitor_areas_heartbeat_services()
    {
        api.Services.GetRequiredService<global::Monitor.DomainService.Health.IHeartbeatStore>()
            .Should().BeOfType<global::Monitor.DomainService.Health.RedisHeartbeatStore>();
        api.Services.GetRequiredService<global::Monitor.DomainService.Health.Services.HealthCheckService>()
            .Should().BeOfType<global::Api.Composition.Monitor.SignallingHealthCheckService>();
    }
}
