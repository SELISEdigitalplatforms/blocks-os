using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Monitor.DomainService.Shared.Services;
using Blocks.Genesis.Entities.Monitor;
using Monitor.DomainService.Monitor.Models;
using Monitor.DomainService.Monitor.MonitorIncidentService;
using Monitor.DomainService.Monitor.Services;
using Monitor.DomainService.Tests.AlertRecipients;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;

namespace Monitor.DomainService.Tests.Monitor
{
    public class MonitorPingServiceTests
    {
        private readonly Mock<IMonitorConfigurationRepoService> _configRepo = new();
        private readonly Mock<IHttpHelperServices> _http = new();
        private readonly Mock<IMonitorQueueManager> _queue = new();
        private readonly Mock<IMonitorIncidentService> _incident = new();
        private readonly Mock<ILogger<MonitorPingService>> _logger = new();

        private MonitorPingService CreateSut() =>
            new(_configRepo.Object, _http.Object, _queue.Object, _incident.Object, _logger.Object);

        private void SetupHttp(object? response, HttpResponseMessage httpResponse, Action<HttpMethod>? captureMethod = null)
        {
            _http.Setup(h => h.MakeHttpRequest<object>(
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<HttpMethod>(),
                    It.IsAny<object>(), It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Callback<string, string, HttpMethod, object, Dictionary<string, string>, string, CancellationToken>(
                    (_, _, method, _, _, _, _) => captureMethod?.Invoke(method))
                .ReturnsAsync((response, httpResponse));
        }

        [Fact]
        public async Task MonitorPingAsync_SuccessResponse_PopulatesLogAndPassesItToIncidentHandler()
        {
            var config = new MonitorConfiguration { ItemId = "m1", Url = "http://svc", HttpMethodType = HttpMethodTypes.GET };
            SetupHttp(null, new HttpResponseMessage(HttpStatusCode.OK) { ReasonPhrase = "OK" });
            var sut = CreateSut();

            var log = await sut.MonitorPingAsync(config);

            log.StatusCode.Should().Be(200);
            log.IsSuccess.Should().BeTrue();
            log.MonitorId.Should().Be("m1");
            log.Url.Should().Be("http://svc");
            // H1: no ping log is written (no writer exists). H2: the probe result still reaches HandleIncidentAsync.
            _incident.Verify(i => i.HandleIncidentAsync(config,
                It.Is<MonitorPingLog>(l => l.StatusCode == 200 && l.IsSuccess && l.ResponseTimeMs >= 0)), Times.Once);
        }

        [Fact]
        public async Task MonitorPingAsync_SuccessResponse_WritesNoInformationLog()
        {
            var config = new MonitorConfiguration { ItemId = "m1", Url = "http://svc", HttpMethodType = HttpMethodTypes.GET };
            SetupHttp(null, new HttpResponseMessage(HttpStatusCode.OK));

            await CreateSut().MonitorPingAsync(config);

            // One line per check is Debug, so routine checks do not fill the stored (Information+) logs.
            _logger.Verify(l => l.Log(It.Is<LogLevel>(x => x >= LogLevel.Information), It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Never);
        }

        [Fact]
        public async Task MonitorPingAsync_WhenResponseBodyPresent_ReadsContentIntoResponseMessage()
        {
            var config = new MonitorConfiguration { ItemId = "m1", Url = "http://svc" };
            var httpResponse = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("hello-body")
            };
            SetupHttp(new object(), httpResponse);
            var sut = CreateSut();

            var log = await sut.MonitorPingAsync(config);

            log.ResponseMessage.Should().Be("hello-body");
        }

        [Theory]
        [InlineData(HttpMethodTypes.HEAD, "HEAD")]
        [InlineData(HttpMethodTypes.POST, "POST")]
        [InlineData(HttpMethodTypes.GET, "GET")]
        public async Task MonitorPingAsync_MapsHttpMethodTypeToHttpMethod(HttpMethodTypes type, string expected)
        {
            var config = new MonitorConfiguration { ItemId = "m1", Url = "http://svc", HttpMethodType = type };
            HttpMethod? captured = null;
            SetupHttp(null, new HttpResponseMessage(HttpStatusCode.OK), m => captured = m);
            var sut = CreateSut();

            await sut.MonitorPingAsync(config);

            captured!.Method.Should().Be(expected);
        }

        [Fact]
        public async Task MonitorPingAsync_WhenHttpMethodTypeNull_DefaultsToGet()
        {
            var config = new MonitorConfiguration { ItemId = "m1", Url = "http://svc", HttpMethodType = null };
            HttpMethod? captured = null;
            SetupHttp(null, new HttpResponseMessage(HttpStatusCode.OK), m => captured = m);
            var sut = CreateSut();

            await sut.MonitorPingAsync(config);

            captured!.Method.Should().Be("GET");
        }

        [Fact]
        public async Task MonitorPingAsync_ParsesCustomPayloadAndHeaders()
        {
            var config = new MonitorConfiguration
            {
                ItemId = "m1",
                Url = "http://svc",
                HttpMethodType = HttpMethodTypes.POST,
                CustomPayload = "{\"a\":1}",
                CustomHttpHeaders = "{\"X-Test\":\"v\"}"
            };
            object? capturedPayload = null;
            Dictionary<string, string>? capturedHeaders = null;
            _http.Setup(h => h.MakeHttpRequest<object>(
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<HttpMethod>(),
                    It.IsAny<object>(), It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Callback<string, string, HttpMethod, object, Dictionary<string, string>, string, CancellationToken>(
                    (_, _, _, payload, headers, _, _) => { capturedPayload = payload; capturedHeaders = headers; })
                .ReturnsAsync((null, new HttpResponseMessage(HttpStatusCode.OK)));
            var sut = CreateSut();

            await sut.MonitorPingAsync(config);

            capturedPayload.Should().NotBeNull();
            capturedHeaders.Should().ContainKey("X-Test").WhoseValue.Should().Be("v");
        }

        [Fact]
        public async Task MonitorPingAsync_WhenHttpThrows_RecordsErrorWithStatusMinusOne()
        {
            var config = new MonitorConfiguration { ItemId = "m1", Url = "http://svc" };
            _http.Setup(h => h.MakeHttpRequest<object>(
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<HttpMethod>(),
                    It.IsAny<object>(), It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("boom"));
            var sut = CreateSut();

            var log = await sut.MonitorPingAsync(config);

            log.StatusCode.Should().Be(-1);
            log.IsSuccess.Should().BeFalse();
            log.ResponseMessage.Should().Contain("boom");
            // Even on failure the incident pipeline gets the failed result.
            _incident.Verify(i => i.HandleIncidentAsync(config,
                It.Is<MonitorPingLog>(l => l.StatusCode == -1 && !l.IsSuccess)), Times.Once);
        }

        [Fact]
        public async Task MonitorPingAsync_CancelledByTheTerm_RaisesNothing()
        {
            // The scheduler's term ended (lease lost) mid-request: the next leader checks this monitor; this one must
            // not report it down.
            var config = new MonitorConfiguration { ItemId = "m1", Url = "http://svc", HttpMethodType = HttpMethodTypes.GET };
            using var cts = new CancellationTokenSource();
            _http.Setup(h => h.MakeHttpRequest<object>(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<HttpMethod>(),
                    It.IsAny<object>(), It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns<string, string, HttpMethod, object, Dictionary<string, string>, string, CancellationToken>(async (_, _, _, _, _, _, token) =>
                {
                    await Task.Delay(Timeout.Infinite, token);
                    return (null, new HttpResponseMessage(HttpStatusCode.OK));
                });
            var sut = CreateSut();

            var ping = sut.MonitorPingAsync(config, cts.Token);
            await cts.CancelAsync();

            await FluentActions.Invoking(() => ping).Should().ThrowAsync<OperationCanceledException>();
            _incident.Verify(i => i.HandleIncidentAsync(It.IsAny<MonitorConfiguration>(), It.IsAny<MonitorPingLog>()), Times.Never);
        }

        [Fact]
        public async Task InitializeQueueAsync_EnqueuesEachActiveConfiguration()
        {
            _configRepo.Setup(r => r.GetAllConfigurationListAsync()).ReturnsAsync(new List<MonitorConfiguration>
            {
                new() { ItemId = "a", Url = "http://a" },
                new() { ItemId = "b", Url = "http://b" }
            });
            var sut = CreateSut();

            await sut.InitializeQueueAsync();

            _queue.Verify(q => q.Enqueue(It.IsAny<MonitorQueueTask>()), Times.Exactly(2));
        }

        [Fact]
        public async Task GetPingLogsByDateRangeAsync_WhenMonitorIdEmpty_ReturnsFailure()
        {
            var sut = CreateSut();
            var result = await sut.GetPingLogsByDateRangeAsync("  ", null, null);

            result.IsSuccess.Should().BeFalse();
            result.Message.Should().Contain("MonitorId");
        }

        [Fact]
        public async Task GetPingLogsByDateRangeAsync_WhenEndBeforeStart_ReturnsFailure()
        {
            var sut = CreateSut();
            var result = await sut.GetPingLogsByDateRangeAsync("m1", "2024-01-10T00:00:00Z", "2024-01-01T00:00:00Z");

            result.IsSuccess.Should().BeFalse();
            result.Message.Should().Contain("earlier");
        }

        [Fact]
        public async Task GetPingLogsByDateRangeAsync_WhenConfigNotFound_ReturnsFailure()
        {
            _configRepo.Setup(r => r.GetConfigurationAsync("m1")).ReturnsAsync((MonitorConfiguration?)null);
            var sut = CreateSut();

            var result = await sut.GetPingLogsByDateRangeAsync("m1", null, null);

            result.IsSuccess.Should().BeFalse();
            result.Message.Should().Contain("not found");
        }

        [Fact]
        public async Task GetPingLogsByDateRangeAsync_WhenNoLogs_ReturnsSuccessWithEmptyList()
        {
            // Ping logs are no longer written (MonitorPingLogs is not read either): the answer is the old
            // "no logs in range" response.
            _configRepo.Setup(r => r.GetConfigurationAsync("m1")).ReturnsAsync(new MonitorConfiguration { ItemId = "m1" });
            var sut = CreateSut();

            var result = await sut.GetPingLogsByDateRangeAsync("m1", null, null);

            result.IsSuccess.Should().BeTrue();
            result.Message.Should().Be("No ping logs found for the given date range.");
            result.Data.Should().BeAssignableTo<List<MonitorPingLogSummary>>().Which.Should().BeEmpty();
        }

        [Fact]
        public void The_dead_MonitorPingLogs_reader_is_gone()
        {
            // Nothing writes MonitorPingLogs since the collection cut; reading it could only ever return nothing.
            var types = typeof(MonitorPingService).Assembly.GetTypes().Select(t => t.Name);
            types.Should().NotContain(["MonitorPingRepoService", "IMonitorPingRepoService"]);
        }

        [Fact]
        public async Task GetPingLogsByDateRangeAsync_WhenRepoThrows_ReturnsFailure()
        {
            _configRepo.Setup(r => r.GetConfigurationAsync("m1")).ThrowsAsync(new Exception("db down"));
            var sut = CreateSut();

            var result = await sut.GetPingLogsByDateRangeAsync("m1", null, null);

            result.IsSuccess.Should().BeFalse();
            result.Message.Should().Contain("db down");
        }

        [Fact]
        public async Task GetPingLogsByDateRangeAsync_WhenMonitorOfAnotherProject_ReturnsNotFound()
        {
            // Another project's monitor is answered exactly like a missing one, so ids cannot be probed.
            _configRepo.Setup(r => r.GetConfigurationAsync("m1"))
                .ReturnsAsync(new MonitorConfiguration { ItemId = "m1", TenantId = "proj" });
            try
            {
                Caller.Set("other-proj");
                var result = await CreateSut().GetPingLogsByDateRangeAsync("m1", null, null);

                result.IsSuccess.Should().BeFalse();
                result.Message.Should().Be("Monitor configuration not found for MonitorId: m1");
            }
            finally
            {
                Caller.Clear();
            }
        }
    }
}
