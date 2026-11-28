using System.Text.Json;
using Blocks.TestSupport;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Shared;
using Localization.DomainService.Shared.DTOs;
using Localization.DomainService.Shared.Entities;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Localization.DomainService.Tests
{
    /// <summary>SPEC9: the secret is write-only, saves keep it unless a new one is sent, one effective row per tenant.</summary>
    public class WebHookServiceTests
    {
        private const string _storedSecret = "fake-secret-123";
        private const string _mask = "********";

        private readonly Mock<IBlocksWebhookRepository> _blocksWebhookRepository;
        private readonly Mock<IHttpHelperServices> _httpHelperServices;
        private readonly RecordingLogger<WebHookService> _logger;
        private readonly Shared.ManualTimeProvider _clock = new();
        private readonly WebHookService _service;

        private BlocksWebhook? _inserted;
        private BlocksWebhook? _replaced;

        public WebHookServiceTests()
        {
            _blocksWebhookRepository = new Mock<IBlocksWebhookRepository>(MockBehavior.Strict);
            _httpHelperServices = new Mock<IHttpHelperServices>();
            _logger = new RecordingLogger<WebHookService>();
            _service = new WebHookService(_blocksWebhookRepository.Object, _httpHelperServices.Object, _logger, _clock);

            _blocksWebhookRepository.Setup(r => r.InsertAsync(It.IsAny<BlocksWebhook>()))
                .Callback<BlocksWebhook>(w => _inserted = w).Returns(Task.CompletedTask);
            _blocksWebhookRepository.Setup(r => r.ReplaceAsync(It.IsAny<BlocksWebhook>()))
                .Callback<BlocksWebhook>(w => _replaced = w).Returns(Task.CompletedTask);
        }

        private static readonly DateTime _created = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private static BlocksWebhook Stored(string? secret = _storedSecret, bool disabled = false) => new()
        {
            ItemId = "w1",
            CreateDate = _created,
            LastUpdateDate = _created,
            Url = "https://hooks.example.com/l10n",
            ContentType = "application/json",
            BlocksWebhookSecret = new BlocksWebhookSecret { HeaderKey = "X-Hook-Secret", Secret = secret! },
            IsDisabled = disabled,
        };

        private void Effective(BlocksWebhook? webhook, bool hasDuplicates = false) =>
            _blocksWebhookRepository.Setup(r => r.GetEffectiveAsync()).ReturnsAsync((webhook, hasDuplicates));

        private static SaveWebhookRequest Request(string? secret, string? headerKey = "X-Hook-Secret", string? address = "https://hooks.example.com/v2", string? itemId = null) => new()
        {
            ItemId = itemId,
            Url = address,
            ContentType = "application/json",
            BlocksWebhookSecret = new SaveWebhookSecret { HeaderKey = headerKey, Secret = secret },
        };

        private string AllLogs => string.Join("\n", _logger.Entries.Select(e => e.Message + " " + e.Exception));

        // ---- GET: masking (H1, H2, H3, C1) ----

        [Fact]
        public async Task GetWebhookAsync_MasksTheStoredSecret_AndKeepsTheOtherFields()
        {
            Effective(Stored());

            var response = await _service.GetWebhookAsync();

            response.Should().NotBeNull();
            response!.BlocksWebhookSecret.Secret.Should().Be(_mask);
            response.HasSecret.Should().BeTrue();
            response.ItemId.Should().Be("w1");
            response.Url.Should().Be("https://hooks.example.com/l10n");
            response.ContentType.Should().Be("application/json");
            response.BlocksWebhookSecret.HeaderKey.Should().Be("X-Hook-Secret");
            response.IsDisabled.Should().BeFalse();
            response.CreateDate.Should().Be(_created);
            JsonSerializer.Serialize(response).Should().NotContain(_storedSecret);
        }

        [Fact]
        public async Task GetWebhookAsync_EmptyStoredSecret_ReturnsEmptySecretAndHasSecretFalse()
        {
            Effective(Stored(secret: ""));

            var response = await _service.GetWebhookAsync();

            response!.BlocksWebhookSecret.Secret.Should().BeEmpty();
            response.HasSecret.Should().BeFalse();
        }

        [Fact]
        public async Task GetWebhookAsync_NullSecretObject_ReturnsEmptyHeaderKeyAndSecret()
        {
            var stored = Stored();
            stored.BlocksWebhookSecret = null!;
            Effective(stored);

            var response = await _service.GetWebhookAsync();

            response!.BlocksWebhookSecret.HeaderKey.Should().BeEmpty();
            response.BlocksWebhookSecret.Secret.Should().BeEmpty();
            response.HasSecret.Should().BeFalse();
        }

        [Fact]
        public async Task GetWebhookAsync_NoRow_ReturnsNull_WithOneRead()
        {
            Effective(null);

            (await _service.GetWebhookAsync()).Should().BeNull();

            _blocksWebhookRepository.Verify(r => r.GetEffectiveAsync(), Times.Once);
        }

        // ---- Save: keep, replace (H5, H6, H7, H8, H10) ----

        [Theory]
        [InlineData(_mask)]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public async Task SaveWebhookAsync_KeepRequested_KeepsTheStoredSecret_AndStoresTheOtherFields(string? secret)
        {
            Effective(Stored());

            var response = await _service.SaveWebhookAsync(Request(secret, headerKey: "X-New-Header"));

            response.Success.Should().BeTrue();
            _replaced.Should().NotBeNull();
            _replaced!.BlocksWebhookSecret.Secret.Should().Be(_storedSecret);
            _replaced.BlocksWebhookSecret.HeaderKey.Should().Be("X-New-Header");
            _replaced.Url.Should().Be("https://hooks.example.com/v2");
            _blocksWebhookRepository.Verify(r => r.InsertAsync(It.IsAny<BlocksWebhook>()), Times.Never);
        }

        [Fact]
        public async Task SaveWebhookAsync_NullSecretObject_KeepsTheStoredSecretAndHeaderKey()
        {
            Effective(Stored());
            var request = Request(null);
            request.BlocksWebhookSecret = null;

            var response = await _service.SaveWebhookAsync(request);

            response.Success.Should().BeTrue();
            _replaced!.BlocksWebhookSecret.Secret.Should().Be(_storedSecret);
            _replaced.BlocksWebhookSecret.HeaderKey.Should().Be("X-Hook-Secret");
        }

        [Theory]
        [InlineData("new-secret-2")]
        [InlineData(" padded secret ")]
        [InlineData("********xyz")]
        public async Task SaveWebhookAsync_NewSecret_IsStoredExactlyAsSent(string secret)
        {
            Effective(Stored());

            var response = await _service.SaveWebhookAsync(Request(secret));

            response.Success.Should().BeTrue();
            _replaced!.BlocksWebhookSecret.Secret.Should().Be(secret);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("w2")]
        [InlineData("unknown")]
        public async Task SaveWebhookAsync_AnyItemId_UpdatesTheEffectiveRow_WithTwoDatabaseCalls(string? itemId)
        {
            Effective(Stored());

            await _service.SaveWebhookAsync(Request("new-secret-2", itemId: itemId));

            _replaced!.ItemId.Should().Be("w1");
            _blocksWebhookRepository.Verify(r => r.GetEffectiveAsync(), Times.Once);
            _blocksWebhookRepository.Verify(r => r.ReplaceAsync(It.IsAny<BlocksWebhook>()), Times.Once);
            _blocksWebhookRepository.Verify(r => r.InsertAsync(It.IsAny<BlocksWebhook>()), Times.Never);
        }

        [Fact]
        public async Task SaveWebhookAsync_Update_KeepsCreateDate_AndSetsLastUpdateDateToUtcNow()
        {
            Effective(Stored());
            var before = DateTime.UtcNow;

            await _service.SaveWebhookAsync(Request(_mask));

            _replaced!.CreateDate.Should().Be(_created);
            _replaced.LastUpdateDate.Kind.Should().Be(DateTimeKind.Utc);
            _replaced.LastUpdateDate.Should().BeOnOrAfter(before).And.BeOnOrBefore(DateTime.UtcNow);
        }

        [Fact]
        public async Task SaveWebhookAsync_FirstSave_InsertsOneRow_WithUtcDates()
        {
            Effective(null);
            var before = DateTime.UtcNow;

            var response = await _service.SaveWebhookAsync(Request("new-secret-2", itemId: "client-chosen"));

            response.Success.Should().BeTrue();
            _inserted.Should().NotBeNull();
            _inserted!.ItemId.Should().NotBe("client-chosen");
            Guid.TryParse(_inserted.ItemId, out _).Should().BeTrue();
            _inserted.CreateDate.Kind.Should().Be(DateTimeKind.Utc);
            _inserted.CreateDate.Should().BeOnOrAfter(before);
            _inserted.LastUpdateDate.Should().Be(_inserted.CreateDate);
            _inserted.BlocksWebhookSecret.Secret.Should().Be("new-secret-2");
            _blocksWebhookRepository.Verify(r => r.ReplaceAsync(It.IsAny<BlocksWebhook>()), Times.Never);
        }

        // ---- Save: validation (C2, C3) ----

        [Theory]
        [InlineData(_mask)]
        [InlineData("")]
        [InlineData(null)]
        public async Task SaveWebhookAsync_FirstSaveWithoutASecret_FailsAndWritesNothing(string? secret)
        {
            Effective(null);

            var response = await _service.SaveWebhookAsync(Request(secret));

            response.Success.Should().BeFalse();
            response.ErrorMessage.Should().Be("Webhook secret is required.");
            _blocksWebhookRepository.Verify(r => r.InsertAsync(It.IsAny<BlocksWebhook>()), Times.Never);
            _blocksWebhookRepository.Verify(r => r.ReplaceAsync(It.IsAny<BlocksWebhook>()), Times.Never);
        }

        [Fact]
        public async Task SaveWebhookAsync_FirstSaveWithNullSecretObject_FailsOnTheHeaderKey()
        {
            Effective(null);
            var request = Request(null);
            request.BlocksWebhookSecret = null;

            var response = await _service.SaveWebhookAsync(request);

            response.Success.Should().BeFalse();
            response.ErrorMessage.Should().Be("Webhook secret header key is required.");
        }

        [Fact]
        public async Task SaveWebhookAsync_StoredRowWithEmptySecret_AndMask_FailsOnTheSecret()
        {
            Effective(Stored(secret: ""));

            var response = await _service.SaveWebhookAsync(Request(_mask));

            response.ErrorMessage.Should().Be("Webhook secret is required.");
            _blocksWebhookRepository.Verify(r => r.ReplaceAsync(It.IsAny<BlocksWebhook>()), Times.Never);
        }

        [Theory]
        [InlineData(null, "application/json", "X-Hook-Secret", "Webhook URL is required.")]
        [InlineData("  ", "application/json", "X-Hook-Secret", "Webhook URL is required.")]
        [InlineData("https://hooks.example.com", "", "X-Hook-Secret", "Webhook content type is required.")]
        [InlineData("https://hooks.example.com", "application/json", " ", "Webhook secret header key is required.")]
        [InlineData("", "", "", "Webhook URL is required.")]
        public async Task SaveWebhookAsync_MissingField_FailsWithTheMatchingMessage_AndWritesNothing(
            string? address, string? contentType, string? headerKey, string message)
        {
            Effective(Stored());
            var request = Request("new-secret-2", headerKey: headerKey, address: address);
            request.ContentType = contentType;

            var response = await _service.SaveWebhookAsync(request);

            response.Success.Should().BeFalse();
            response.ErrorMessage.Should().Be(message);
            _blocksWebhookRepository.Verify(r => r.ReplaceAsync(It.IsAny<BlocksWebhook>()), Times.Never);
            _blocksWebhookRepository.Verify(r => r.InsertAsync(It.IsAny<BlocksWebhook>()), Times.Never);
        }

        // ---- Save: repository failure (C14) ----

        [Fact]
        public async Task SaveWebhookAsync_WhenRepositoryThrows_ReturnsErrorResponse_WithoutTheSecret()
        {
            Effective(Stored());
            _blocksWebhookRepository.Setup(r => r.ReplaceAsync(It.IsAny<BlocksWebhook>()))
                .ThrowsAsync(new Exception("database unavailable"));

            var response = await _service.SaveWebhookAsync(Request("new-secret-2"));

            response.Success.Should().BeFalse();
            response.ErrorMessage.Should().Be("database unavailable");
            _logger.Entries.Should().Contain(e => e.Level == LogLevel.Error);
            AllLogs.Should().NotContain(_storedSecret).And.NotContain("new-secret-2");
            _httpHelperServices.VerifyNoOtherCalls();
        }

        // ---- Duplicate rows (C4) ----

        [Fact]
        public async Task DuplicateRows_LogAWarning_OnGetSaveAndDelivery()
        {
            Effective(Stored(), hasDuplicates: true);
            _httpHelperServices.Setup(h => h.MakeHttpRequestForWebhook(It.IsAny<object>(), It.IsAny<BlocksWebhook>())).ReturnsAsync(true);

            await _service.GetWebhookAsync();
            await _service.SaveWebhookAsync(Request(_mask));
            await _service.CallWebhook(new { ok = true });

            _logger.Entries.Where(e => e.Level == LogLevel.Warning)
                .Select(e => e.Message)
                .Should().HaveCount(3)
                .And.AllBe("Tenant has more than one webhook row; using the oldest (w1)");
        }

        [Fact]
        public async Task SingleRow_LogsNoWarning()
        {
            Effective(Stored());

            await _service.GetWebhookAsync();

            _logger.Entries.Should().NotContain(e => e.Level == LogLevel.Warning);
        }

        // ---- Delivery (C1, C13, H11) ----

        [Fact]
        public async Task CallWebhook_WhenNoWebhookConfigured_ReturnsTrueAndSkipsHttp()
        {
            Effective(null);

            var result = await _service.CallWebhook(new { ok = true });

            result.Should().BeTrue();
            _httpHelperServices.Verify(h => h.MakeHttpRequestForWebhook(It.IsAny<object>(), It.IsAny<BlocksWebhook>()), Times.Never);
        }

        [Fact]
        public async Task CallWebhook_WhenWebhookDisabled_ReturnsTrueAndSkipsHttp()
        {
            Effective(Stored(disabled: true));

            var result = await _service.CallWebhook(new { ok = true });

            result.Should().BeTrue();
            _httpHelperServices.Verify(h => h.MakeHttpRequestForWebhook(It.IsAny<object>(), It.IsAny<BlocksWebhook>()), Times.Never);
        }

        [Fact]
        public async Task CallWebhook_WhenWebhookEnabled_ForwardsTheEffectiveRowToHttpHelper_WithOneRead()
        {
            var webhook = Stored();
            Effective(webhook);
            _httpHelperServices
                .Setup(h => h.MakeHttpRequestForWebhook(It.IsAny<object>(), webhook))
                .ReturnsAsync(true);
            var payload = new { ok = true };

            var result = await _service.CallWebhook(payload);

            result.Should().BeTrue();
            _httpHelperServices.Verify(h => h.MakeHttpRequestForWebhook(payload, webhook), Times.Once);
            _blocksWebhookRepository.Verify(r => r.GetEffectiveAsync(), Times.Once);
        }

        [Fact]
        public async Task CallWebhook_WhenHttpRequestFails_ReturnsFalse()
        {
            Effective(Stored());
            _httpHelperServices
                .Setup(h => h.MakeHttpRequestForWebhook(It.IsAny<object>(), It.IsAny<BlocksWebhook>()))
                .ReturnsAsync(false);

            var call = _service.CallWebhook(new { ok = true });
            _clock.Advance(TimeSpan.FromSeconds(2));
            await Eventually(() => _httpHelperServices.Invocations.Count == 2 && _clock.PendingTimers > 0);
            _clock.Advance(TimeSpan.FromSeconds(4));
            var result = await call;

            result.Should().BeFalse();
            _httpHelperServices.Verify(h => h.MakeHttpRequestForWebhook(It.IsAny<object>(), It.IsAny<BlocksWebhook>()), Times.Exactly(3));
        }

        [Fact]
        public async Task CallWebhook_AfterASaveThatKeptTheSecret_DeliversWithTheStoredSecret()
        {
            Effective(Stored());
            await _service.SaveWebhookAsync(Request(_mask));
            Effective(_replaced);
            BlocksWebhook? delivered = null;
            _httpHelperServices
                .Setup(h => h.MakeHttpRequestForWebhook(It.IsAny<object>(), It.IsAny<BlocksWebhook>()))
                .Callback<object, BlocksWebhook>((_, w) => delivered = w)
                .ReturnsAsync(true);

            await _service.CallWebhook(new { ok = true });

            delivered!.BlocksWebhookSecret.HeaderKey.Should().Be("X-Hook-Secret");
            delivered.BlocksWebhookSecret.Secret.Should().Be(_storedSecret);
        }
        // ---- SPEC7: bounded retry (3 attempts, 10 s each, waits 2 s then 4 s) ----

        private static BlocksWebhook EnabledWebhook() => new()
        {
            Url = "https://callback.test/hooks/tok-123?sig=abc",
            ContentType = "application/json",
            BlocksWebhookSecret = new BlocksWebhookSecret { HeaderKey = "X-Signature", Secret = "super-secret-value" },
            IsDisabled = false
        };

        /// <summary>Makes the delivery answer with the given attempt results and counts the attempts.</summary>
        private Func<int> SetupAttempts(params Func<Task<bool>>[] attempts)
        {
            Effective(EnabledWebhook());
            var calls = 0;
            _httpHelperServices
                .Setup(h => h.MakeHttpRequestForWebhook(It.IsAny<object>(), It.IsAny<BlocksWebhook>()))
                .Returns(() =>
                {
                    var attempt = Interlocked.Increment(ref calls);
                    return attempts[Math.Min(attempt, attempts.Length) - 1]();
                });
            return () => Volatile.Read(ref calls);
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
            var calls = SetupAttempts(() => Task.FromResult(true));

            var result = _service.CallWebhook(new { ok = true });

            result.IsCompleted.Should().BeTrue("no wait is requested from the clock");
            (await result).Should().BeTrue();
            calls().Should().Be(1);
            _logger.Entries.Should().BeEmpty();
        }

        [Fact]
        public async Task Spec7_H4_a_failed_attempt_is_retried_after_2_seconds_and_stops_at_the_first_success()
        {
            var calls = SetupAttempts(() => Task.FromResult(false), () => Task.FromResult(true));

            var result = _service.CallWebhook(new { ok = true });

            calls().Should().Be(1);
            _clock.Advance(TimeSpan.FromSeconds(1.9));
            await Settle();
            calls().Should().Be(1, "the second attempt waits 2 s");
            _clock.Advance(TimeSpan.FromSeconds(0.1));
            await Eventually(() => result.IsCompleted);

            (await result).Should().BeTrue();
            calls().Should().Be(2);
        }

        [Fact]
        public async Task Spec7_C5_three_failures_stop_retrying_return_false_and_log_one_warning_without_secrets()
        {
            var calls = SetupAttempts(() => Task.FromResult(false));

            var result = _service.CallWebhook(new { UilmImportEvent = "e", IsSuccess = true });

            calls().Should().Be(1);
            _clock.Advance(TimeSpan.FromSeconds(2));
            await Eventually(() => calls() == 2 && _clock.PendingTimers > 0);
            _clock.Advance(TimeSpan.FromSeconds(3.9));
            await Settle();
            calls().Should().Be(2, "the third attempt waits 4 s");
            _clock.Advance(TimeSpan.FromSeconds(0.1));
            await Eventually(() => result.IsCompleted);

            (await result).Should().BeFalse();
            calls().Should().Be(3);
            var warning = _logger.Entries.Should().ContainSingle().Subject;
            warning.Level.Should().Be(LogLevel.Warning);
            warning.Message.Should().Contain("callback.test").And.Contain("3").And.Contain("UilmImportEvent")
                .And.NotContain("super-secret-value").And.NotContain("X-Signature").And.NotContain("tok-123").And.NotContain("sig=abc");
        }

        [Fact]
        public async Task Spec7_C6_an_attempt_that_throws_counts_as_a_failed_attempt()
        {
            var calls = SetupAttempts(
                () => Task.FromException<bool>(new HttpRequestException("connection refused")),
                () => throw new InvalidOperationException("synchronous throw"),
                () => Task.FromResult(true));

            var result = _service.CallWebhook(new { ok = true });

            _clock.Advance(TimeSpan.FromSeconds(2));
            await Eventually(() => calls() == 2 && _clock.PendingTimers > 0);
            _clock.Advance(TimeSpan.FromSeconds(4));
            await Eventually(() => result.IsCompleted);

            (await result).Should().BeTrue();
            calls().Should().Be(3);
        }

        [Fact]
        public async Task Spec7_C6_a_hanging_attempt_times_out_after_10_seconds_and_counts_as_a_failure()
        {
            var hanging = new TaskCompletionSource<bool>();
            var calls = SetupAttempts(() => hanging.Task, () => Task.FromResult(true));

            var result = _service.CallWebhook(new { ok = true });

            _clock.Advance(TimeSpan.FromSeconds(9.9));
            await Settle();
            result.IsCompleted.Should().BeFalse();
            calls().Should().Be(1);
            _clock.Advance(TimeSpan.FromSeconds(0.1));
            await Eventually(() => _clock.PendingTimers > 0);
            calls().Should().Be(1, "the retry still waits 2 s after the timeout");
            _clock.Advance(TimeSpan.FromSeconds(2));
            await Eventually(() => result.IsCompleted);

            (await result).Should().BeTrue();
            calls().Should().Be(2);
        }

        [Fact]
        public async Task Spec7_H5_a_disabled_or_missing_webhook_makes_no_request_and_requests_no_wait()
        {
            Effective(null);

            var result = _service.CallWebhook(new { ok = true });

            result.IsCompleted.Should().BeTrue();
            (await result).Should().BeTrue();
            _httpHelperServices.Verify(h => h.MakeHttpRequestForWebhook(It.IsAny<object>(), It.IsAny<BlocksWebhook>()), Times.Never);
        }

        [Fact]
        public async Task Spec7_a_failing_webhook_repository_read_propagates()
        {
            _blocksWebhookRepository.Setup(r => r.GetEffectiveAsync()).ThrowsAsync(new InvalidOperationException("db down"));

            var act = () => _service.CallWebhook(new { ok = true });

            await act.Should().ThrowAsync<InvalidOperationException>();
        }
    }
}
