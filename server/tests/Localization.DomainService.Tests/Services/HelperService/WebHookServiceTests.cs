using Localization.DomainService.Repositories;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Shared;
using Localization.DomainService.Shared.Entities;
using Localization.DomainService.Tests.Shared;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Localization.DomainService.Tests
{
    public class WebHookServiceTests
    {
        private readonly Mock<IBlocksWebhookRepository> _blocksWebhookRepository;
        private readonly Mock<IHttpHelperServices> _httpHelperServices;
        private readonly Mock<ILogger<WebHookService>> _logger;
        private readonly ManualTimeProvider _clock = new();
        private readonly WebHookService _service;

        public WebHookServiceTests()
        {
            _blocksWebhookRepository = new Mock<IBlocksWebhookRepository>();
            _httpHelperServices = new Mock<IHttpHelperServices>();
            _logger = new Mock<ILogger<WebHookService>>();
            _service = new WebHookService(_blocksWebhookRepository.Object, _httpHelperServices.Object, _logger.Object, _clock);
        }

        [Fact]
        public async Task CallWebhook_WhenNoWebhookConfigured_ReturnsTrueAndSkipsHttp()
        {
            // Arrange
            _blocksWebhookRepository.Setup(r => r.GetAsync()).ReturnsAsync((BlocksWebhook)null!);

            // Act
            var result = await _service.CallWebhook(new { ok = true });

            // Assert
            result.Should().BeTrue();
            _httpHelperServices.Verify(h => h.MakeHttpRequestForWebhook(It.IsAny<object>(), It.IsAny<BlocksWebhook>()), Times.Never);
        }

        [Fact]
        public async Task CallWebhook_WhenWebhookDisabled_ReturnsTrueAndSkipsHttp()
        {
            // Arrange
            var webhook = new BlocksWebhook
            {
                Url = "https://callback.test/webhook",
                ContentType = "application/json",
                BlocksWebhookSecret = new BlocksWebhookSecret { HeaderKey = "X-Signature", Secret = "secret" },
                IsDisabled = true
            };
            _blocksWebhookRepository.Setup(r => r.GetAsync()).ReturnsAsync(webhook);

            // Act
            var result = await _service.CallWebhook(new { ok = true });

            // Assert
            result.Should().BeTrue();
            _httpHelperServices.Verify(h => h.MakeHttpRequestForWebhook(It.IsAny<object>(), It.IsAny<BlocksWebhook>()), Times.Never);
        }

        [Fact]
        public async Task CallWebhook_WhenWebhookEnabled_ForwardsToHttpHelper()
        {
            // Arrange
            var webhook = new BlocksWebhook
            {
                Url = "https://callback.test/webhook",
                ContentType = "application/json",
                BlocksWebhookSecret = new BlocksWebhookSecret { HeaderKey = "X-Signature", Secret = "secret" },
                IsDisabled = false
            };
            _blocksWebhookRepository.Setup(r => r.GetAsync()).ReturnsAsync(webhook);
            _httpHelperServices
                .Setup(h => h.MakeHttpRequestForWebhook(It.IsAny<object>(), webhook))
                .ReturnsAsync(true);

            var payload = new { ok = true };

            // Act
            var result = await _service.CallWebhook(payload);

            // Assert
            result.Should().BeTrue();
            _httpHelperServices.Verify(h => h.MakeHttpRequestForWebhook(payload, webhook), Times.Once);
        }

        [Fact]
        public async Task SaveWebhookAsync_WhenSaveSucceeds_ReturnsSuccess()
        {
            // Arrange
            var webhook = new BlocksWebhook
            {
                Url = "https://callback.test/webhook",
                ContentType = "application/json",
                BlocksWebhookSecret = new BlocksWebhookSecret { HeaderKey = "X-Signature", Secret = "secret" }
            };

            _blocksWebhookRepository.Setup(r => r.SaveAsync(webhook)).Returns(Task.CompletedTask);

            // Act
            ApiResponse response = await _service.SaveWebhookAsync(webhook);

            // Assert
            response.Success.Should().BeTrue();
            response.ErrorMessage.Should().BeNull();
            _blocksWebhookRepository.Verify(r => r.SaveAsync(webhook), Times.Once);
        }

        [Fact]
        public async Task SaveWebhookAsync_WhenRepositoryThrows_ReturnsErrorResponse()
        {
            // Arrange
            var webhook = new BlocksWebhook
            {
                Url = "https://callback.test/webhook",
                ContentType = "application/json",
                BlocksWebhookSecret = new BlocksWebhookSecret { HeaderKey = "X-Signature", Secret = "secret" }
            };
            var exception = new Exception("database unavailable");

            _blocksWebhookRepository
                .Setup(r => r.SaveAsync(webhook))
                .ThrowsAsync(exception);

            // Act
            ApiResponse response = await _service.SaveWebhookAsync(webhook);

            // Assert
            response.Success.Should().BeFalse();
            response.ErrorMessage.Should().Be(exception.Message);
            _blocksWebhookRepository.Verify(r => r.SaveAsync(webhook), Times.Once);
            _httpHelperServices.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task CallWebhook_WhenHttpRequestFails_ReturnsFalse()
        {
            var webhook = new BlocksWebhook
            {
                Url = "https://callback.test/webhook",
                ContentType = "application/json",
                BlocksWebhookSecret = new BlocksWebhookSecret { HeaderKey = "X-Signature", Secret = "secret" },
                IsDisabled = false,
            };
            _blocksWebhookRepository.Setup(r => r.GetAsync()).ReturnsAsync(webhook);
            _httpHelperServices
                .Setup(h => h.MakeHttpRequestForWebhook(It.IsAny<object>(), webhook))
                .ReturnsAsync(false);

            var call = _service.CallWebhook(new { ok = true });
            _clock.Advance(TimeSpan.FromSeconds(2));
            await Eventually(() => _httpHelperServices.Invocations.Count == 2 && _clock.PendingTimers > 0);
            _clock.Advance(TimeSpan.FromSeconds(4));
            var result = await call;

            result.Should().BeFalse();
            _httpHelperServices.Verify(h => h.MakeHttpRequestForWebhook(It.IsAny<object>(), webhook), Times.Exactly(3));
        }

        // ---- SPEC7: bounded retry (3 attempts, 10 s each, waits 2 s then 4 s) ----

        private sealed class CapturingLogger : ILogger<WebHookService>
        {
            public List<(LogLevel Level, string Message)> Entries { get; } = new();
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (Entries) Entries.Add((logLevel, formatter(state, exception)));
            }
        }

        private static BlocksWebhook EnabledWebhook() => new()
        {
            Url = "https://callback.test/hooks/tok-123?sig=abc",
            ContentType = "application/json",
            BlocksWebhookSecret = new BlocksWebhookSecret { HeaderKey = "X-Signature", Secret = "super-secret-value" },
            IsDisabled = false
        };

        private (WebHookService Service, ManualTimeProvider Clock, CapturingLogger Logger, Func<int> Calls) RetryingService(params Func<Task<bool>>[] attempts)
        {
            var clock = new ManualTimeProvider();
            var logger = new CapturingLogger();
            var calls = 0;
            _blocksWebhookRepository.Setup(r => r.GetAsync()).ReturnsAsync(EnabledWebhook());
            _httpHelperServices
                .Setup(h => h.MakeHttpRequestForWebhook(It.IsAny<object>(), It.IsAny<BlocksWebhook>()))
                .Returns(() =>
                {
                    var attempt = Interlocked.Increment(ref calls);
                    return attempts[Math.Min(attempt, attempts.Length) - 1]();
                });
            var service = new WebHookService(_blocksWebhookRepository.Object, _httpHelperServices.Object, logger, clock);
            return (service, clock, logger, () => Volatile.Read(ref calls));
        }

        private static async Task Eventually(Func<bool> condition)
        {
            for (var i = 0; i < 200 && !condition(); i++)
            {
                await Task.Delay(10).ConfigureAwait(false);
            }
            condition().Should().BeTrue();
        }

        // Lets continuations that are not due yet run, to show they did not happen early.
        private static Task Settle() => Task.Delay(50);

        [Fact]
        public async Task Spec7_H3_a_first_attempt_success_sends_one_request_and_waits_for_nothing()
        {
            var (service, _, logger, calls) = RetryingService(() => Task.FromResult(true));

            var result = service.CallWebhook(new { ok = true });

            result.IsCompleted.Should().BeTrue("no wait is requested from the clock");
            (await result).Should().BeTrue();
            calls().Should().Be(1);
            logger.Entries.Should().BeEmpty();
        }

        [Fact]
        public async Task Spec7_H4_a_failed_attempt_is_retried_after_2_seconds_and_stops_at_the_first_success()
        {
            var (service, clock, _, calls) = RetryingService(() => Task.FromResult(false), () => Task.FromResult(true));

            var result = service.CallWebhook(new { ok = true });

            calls().Should().Be(1);
            clock.Advance(TimeSpan.FromSeconds(1.9));
            await Settle();
            calls().Should().Be(1, "the second attempt waits 2 s");
            clock.Advance(TimeSpan.FromSeconds(0.1));
            await Eventually(() => result.IsCompleted);

            (await result).Should().BeTrue();
            calls().Should().Be(2);
        }

        [Fact]
        public async Task Spec7_C5_three_failures_stop_retrying_return_false_and_log_one_warning_without_secrets()
        {
            var (service, clock, logger, calls) = RetryingService(() => Task.FromResult(false));

            var result = service.CallWebhook(new { UilmImportEvent = "e", IsSuccess = true });

            calls().Should().Be(1);
            clock.Advance(TimeSpan.FromSeconds(2));
            await Eventually(() => calls() == 2 && clock.PendingTimers > 0);
            clock.Advance(TimeSpan.FromSeconds(3.9));
            await Settle();
            calls().Should().Be(2, "the third attempt waits 4 s");
            clock.Advance(TimeSpan.FromSeconds(0.1));
            await Eventually(() => result.IsCompleted);

            (await result).Should().BeFalse();
            calls().Should().Be(3);
            var warning = logger.Entries.Should().ContainSingle().Subject;
            warning.Level.Should().Be(LogLevel.Warning);
            warning.Message.Should().Contain("callback.test").And.Contain("3").And.Contain("UilmImportEvent")
                .And.NotContain("super-secret-value").And.NotContain("X-Signature").And.NotContain("tok-123").And.NotContain("sig=abc");
        }

        [Fact]
        public async Task Spec7_C6_an_attempt_that_throws_counts_as_a_failed_attempt()
        {
            var (service, clock, _, calls) = RetryingService(
                () => Task.FromException<bool>(new HttpRequestException("connection refused")),
                () => throw new InvalidOperationException("synchronous throw"),
                () => Task.FromResult(true));

            var result = service.CallWebhook(new { ok = true });

            clock.Advance(TimeSpan.FromSeconds(2));
            await Eventually(() => calls() == 2 && clock.PendingTimers > 0);
            clock.Advance(TimeSpan.FromSeconds(4));
            await Eventually(() => result.IsCompleted);

            (await result).Should().BeTrue();
            calls().Should().Be(3);
        }

        [Fact]
        public async Task Spec7_C6_a_hanging_attempt_times_out_after_10_seconds_and_counts_as_a_failure()
        {
            var hanging = new TaskCompletionSource<bool>();
            var (service, clock, _, calls) = RetryingService(() => hanging.Task, () => Task.FromResult(true));

            var result = service.CallWebhook(new { ok = true });

            clock.Advance(TimeSpan.FromSeconds(9.9));
            await Settle();
            result.IsCompleted.Should().BeFalse();
            calls().Should().Be(1);
            clock.Advance(TimeSpan.FromSeconds(0.1));
            await Eventually(() => clock.PendingTimers > 0);
            calls().Should().Be(1, "the retry still waits 2 s after the timeout");
            clock.Advance(TimeSpan.FromSeconds(2));
            await Eventually(() => result.IsCompleted);

            (await result).Should().BeTrue();
            calls().Should().Be(2);
        }

        [Fact]
        public async Task Spec7_H5_a_disabled_or_missing_webhook_makes_no_request_and_requests_no_wait()
        {
            var clock = new ManualTimeProvider();
            var service = new WebHookService(_blocksWebhookRepository.Object, _httpHelperServices.Object, _logger.Object, clock);
            _blocksWebhookRepository.Setup(r => r.GetAsync()).ReturnsAsync((BlocksWebhook)null!);

            var result = service.CallWebhook(new { ok = true });

            result.IsCompleted.Should().BeTrue();
            (await result).Should().BeTrue();
            _httpHelperServices.Verify(h => h.MakeHttpRequestForWebhook(It.IsAny<object>(), It.IsAny<BlocksWebhook>()), Times.Never);
        }

        [Fact]
        public async Task Spec7_a_failing_webhook_repository_read_propagates()
        {
            _blocksWebhookRepository.Setup(r => r.GetAsync()).ThrowsAsync(new InvalidOperationException("db down"));

            var act = () => _service.CallWebhook(new { ok = true });

            await act.Should().ThrowAsync<InvalidOperationException>();
        }
    }
}
