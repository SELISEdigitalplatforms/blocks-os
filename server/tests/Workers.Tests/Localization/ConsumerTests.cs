using Localization.DomainService.Repositories;
using Microsoft.Extensions.Logging;
using Localization.DomainService.Services;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Services.Import;
using Localization.DomainService.Shared.Events;
using FluentAssertions;
using Moq;
using Blocks.Genesis;
using System.Text.Json;
using Localization.Worker.Consumers;
using Xunit;

namespace Workers.Tests.LocalizationHost
{
    public class ConsumerTests
    {
        private readonly Mock<IKeyManagementService> _keyManagementService = new();
        private readonly Mock<IWebHookService> _webHookService = new();
        private readonly Mock<IActionPublisher> _actions = new();
        private readonly Mock<INotificationService> _notifications = NotificationsDelivered();

        private static Mock<INotificationService> NotificationsDelivered()
        {
            var notifications = new Mock<INotificationService>();
            notifications.Setup(n => n.NotifyImportEvent(It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<UilmImportResult>())).ReturnsAsync(true);
            return notifications;
        }
        private readonly List<(string Action, string Json)> _published = new();

        private static TranslationRunResult Run(bool succeeded) => new(succeeded, 0, 0, null);

        public ConsumerTests()
        {
            _actions.Setup(a => a.PublishAsync(It.IsAny<string>(), It.IsAny<object?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .Callback<string, object?, string?, CancellationToken>((name, data, _, _) => _published.Add((name, JsonSerializer.Serialize(data))))
                .Returns(Task.CompletedTask);
        }

        [Fact]
        public async Task GenerateUilmFilesConsumer_Consume_GeneratesAndCallsWebhook()
        {
            var evt = new GenerateUilmFilesEvent { ModuleId = "m1", ProjectKey = "p1", Guid = "g1" };
            _keyManagementService.Setup(x => x.GenerateAsync(evt)).ReturnsAsync(true);

            var consumer = NewGenerateConsumer();
            await consumer.Consume(evt);

            _keyManagementService.Verify(x => x.GenerateAsync(evt), Times.Once);
            _webHookService.Verify(x => x.CallWebhook(It.IsAny<object>()), Times.Once);
            _published.Should().ContainSingle().Which.Should().Be(("localization.files.generated",
                "{\"generationId\":\"g1\",\"moduleId\":\"m1\",\"projectKey\":\"p1\",\"isSuccess\":true}"));
        }

        [Fact]
        public async Task GenerateUilmFilesConsumer_Consume_WhenGenerationFails_PublishesIsSuccessFalse_AndStillCallsWebhook()
        {
            var evt = new GenerateUilmFilesEvent { ModuleId = "m1", ProjectKey = "p1", Guid = "g1" };
            _keyManagementService.Setup(x => x.GenerateAsync(evt)).ReturnsAsync(false);

            await NewGenerateConsumer().Consume(evt);

            _webHookService.Verify(x => x.CallWebhook(It.IsAny<object>()), Times.Once);
            _published.Should().ContainSingle().Which.Json.Should().Contain("\"isSuccess\":false");
        }

        private readonly Mock<ILogger<GenerateUilmFilesConsumer>> _generateLogger = new();

        private GenerateUilmFilesConsumer NewGenerateConsumer()
        {
            _generateLogger.Setup(l => l.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
            return new(_keyManagementService.Object, _webHookService.Object, _actions.Object, _generateLogger.Object);
        }

        private void VerifyGenerateErrorLogged(Times times) =>
            _generateLogger.Verify(l => l.Log(LogLevel.Error, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()), times);

        [Fact]
        public async Task GenerateUilmFilesConsumer_WhenGenerationThrows_PublishesIsSuccessFalse_CallsWebhookOnce_AndRethrows_C5()
        {
            var evt = new GenerateUilmFilesEvent { ModuleId = null, ProjectKey = "", Guid = "gen-c5" };
            var error = new InvalidOperationException("A target project key is required to generate language files.");
            _keyManagementService.Setup(x => x.GenerateAsync(evt)).ThrowsAsync(error);

            var act = () => NewGenerateConsumer().Consume(evt);

            (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(error);
            _webHookService.Verify(x => x.CallWebhook(It.IsAny<object>()), Times.Once);
            _published.Should().ContainSingle().Which.Should().Be(("localization.files.generated",
                "{\"generationId\":\"gen-c5\",\"moduleId\":null,\"projectKey\":\"\",\"isSuccess\":false}"));
            _generateLogger.Verify(l => l.Log(LogLevel.Error, It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => state.ToString()!.Contains("gen-c5", StringComparison.Ordinal)), error,
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
        }

        [Fact]
        public async Task GenerateUilmFilesConsumer_WhenWebhookThrows_StillPublishesTheAction_AndLogs_C6()
        {
            var evt = new GenerateUilmFilesEvent { ModuleId = "m1", ProjectKey = "p1", Guid = "g1" };
            _keyManagementService.Setup(x => x.GenerateAsync(evt)).ReturnsAsync(true);
            _webHookService.Setup(x => x.CallWebhook(It.IsAny<object>())).ThrowsAsync(new HttpRequestException("unreachable"));

            await NewGenerateConsumer().Consume(evt);

            _published.Should().ContainSingle().Which.Json.Should().Contain("\"isSuccess\":true");
            VerifyGenerateErrorLogged(Times.Once());
        }

        [Fact]
        public async Task GenerateUilmFilesConsumer_WhenPublishingTheActionThrows_LogsAndCompletes_C7()
        {
            var evt = new GenerateUilmFilesEvent { ModuleId = "m1", ProjectKey = "p1", Guid = "g1" };
            _keyManagementService.Setup(x => x.GenerateAsync(evt)).ReturnsAsync(true);
            _actions.Setup(a => a.PublishAsync(It.IsAny<string>(), It.IsAny<object?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("bus down"));

            await NewGenerateConsumer().Consume(evt);

            _keyManagementService.Verify(x => x.GenerateAsync(evt), Times.Once);
            _webHookService.Verify(x => x.CallWebhook(It.IsAny<object>()), Times.Once);
            VerifyGenerateErrorLogged(Times.Once());
        }

        [Fact]
        public async Task TranslateAllEventConsumer_Consume_ChangesPublishesAndCallsWebhook()
        {
            var evt = new TranslateAllEvent { MessageCoRelationId = "cor-1", ProjectKey = "p1", DefaultLanguage = "en" };
            _keyManagementService.Setup(x => x.ChangeAll(evt)).ReturnsAsync(Run(true));

            var consumer = new TranslateAllEventConsumer(_keyManagementService.Object, _webHookService.Object, _actions.Object, new Mock<ILogger<TranslateAllEventConsumer>>().Object);
            await consumer.Consume(evt);

            _keyManagementService.Verify(x => x.ChangeAll(evt), Times.Once);
            _keyManagementService.Verify(x => x.PublishTranslateAllNotification(true, "cor-1", 0, 0), Times.Once);
            _webHookService.Verify(x => x.CallWebhook(It.IsAny<object>()), Times.Once);
            _published.Should().ContainSingle().Which.Should().Be(("localization.translation.completed",
                "{\"moduleId\":null,\"projectKey\":\"p1\",\"defaultLanguage\":\"en\",\"isSuccess\":true,\"skippedCount\":0}"));
        }

        [Fact]
        public async Task TranslateAllEventConsumer_Consume_WhenChangeAllFails_PublishesIsSuccessFalse()
        {
            var evt = new TranslateAllEvent { MessageCoRelationId = "cor-1", ProjectKey = "p1", DefaultLanguage = "en" };
            _keyManagementService.Setup(x => x.ChangeAll(evt)).ReturnsAsync(Run(false));

            await new TranslateAllEventConsumer(_keyManagementService.Object, _webHookService.Object, _actions.Object, new Mock<ILogger<TranslateAllEventConsumer>>().Object).Consume(evt);

            _published.Should().ContainSingle().Which.Json.Should().Contain("\"isSuccess\":false");
        }

        // ---- SPEC5: Translate All always reports how it ended ----

        private sealed class CapturingLogger<T> : ILogger<T>
        {
            public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = new();
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                Entries.Add((logLevel, formatter(state, exception), exception));
        }

        private static TranslateAllEvent TranslateAll() =>
            new() { MessageCoRelationId = "cor-1", ProjectKey = "p1", ModuleId = "m1", DefaultLanguage = "en-US" };

        [Fact]
        public async Task Spec5_H1_TranslateAll_success_sends_notification_action_and_webhook_once_with_true()
        {
            var evt = TranslateAll();
            _keyManagementService.Setup(x => x.ChangeAll(evt)).ReturnsAsync(Run(true));
            object? webhookBody = null;
            _webHookService.Setup(x => x.CallWebhook(It.IsAny<object>())).Callback<object>(b => webhookBody = b).ReturnsAsync(true);

            await new TranslateAllEventConsumer(_keyManagementService.Object, _webHookService.Object, _actions.Object, new CapturingLogger<TranslateAllEventConsumer>()).Consume(evt);

            _keyManagementService.Verify(x => x.PublishTranslateAllNotification(true, "cor-1", 0, 0), Times.Once);
            _webHookService.Verify(x => x.CallWebhook(It.IsAny<object>()), Times.Once);
            JsonSerializer.Serialize(webhookBody).Should().Contain("\"Response\":true");
            _published.Should().ContainSingle().Which.Should().Be(("localization.translation.completed",
                "{\"moduleId\":\"m1\",\"projectKey\":\"p1\",\"defaultLanguage\":\"en-US\",\"isSuccess\":true,\"skippedCount\":0}"));
        }

        [Fact]
        public async Task Spec5_C2_when_ChangeAll_throws_all_three_signals_report_false_and_the_log_has_no_exception_text()
        {
            var evt = TranslateAll();
            _keyManagementService.Setup(x => x.ChangeAll(evt)).ThrowsAsync(new InvalidOperationException("secret key text Save_Button"));
            object? webhookBody = null;
            _webHookService.Setup(x => x.CallWebhook(It.IsAny<object>())).Callback<object>(b => webhookBody = b).ReturnsAsync(true);
            var logger = new CapturingLogger<TranslateAllEventConsumer>();

            var act = () => new TranslateAllEventConsumer(_keyManagementService.Object, _webHookService.Object, _actions.Object, logger).Consume(evt);

            await act.Should().NotThrowAsync();
            _keyManagementService.Verify(x => x.PublishTranslateAllNotification(false, "cor-1", 0, 0), Times.Once);
            _webHookService.Verify(x => x.CallWebhook(It.IsAny<object>()), Times.Once);
            JsonSerializer.Serialize(webhookBody).Should().Contain("\"Response\":false");
            _published.Should().ContainSingle().Which.Json.Should().Contain("\"isSuccess\":false");
            var error = logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error).Subject;
            error.Message.Should().Contain("cor-1").And.Contain("p1").And.Contain("m1").And.Contain(nameof(InvalidOperationException))
                .And.NotContain("Save_Button");
            error.Exception.Should().BeNull();
        }

        [Fact]
        public async Task Spec5_C3_when_the_notification_throws_the_action_and_webhook_are_still_sent_without_rethrow()
        {
            var evt = TranslateAll();
            _keyManagementService.Setup(x => x.ChangeAll(evt)).ReturnsAsync(Run(true));
            _keyManagementService.Setup(x => x.PublishTranslateAllNotification(It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<int>())).ThrowsAsync(new Exception("broker down"));

            var act = () => new TranslateAllEventConsumer(_keyManagementService.Object, _webHookService.Object, _actions.Object, new CapturingLogger<TranslateAllEventConsumer>()).Consume(evt);

            await act.Should().NotThrowAsync();
            _published.Should().ContainSingle().Which.Json.Should().Contain("\"isSuccess\":true");
            _webHookService.Verify(x => x.CallWebhook(It.IsAny<object>()), Times.Once);
        }

        [Fact]
        public async Task Spec5_C3_when_the_action_and_webhook_throw_the_consumer_does_not_rethrow()
        {
            var evt = TranslateAll();
            _keyManagementService.Setup(x => x.ChangeAll(evt)).ReturnsAsync(Run(true));
            _actions.Setup(a => a.PublishAsync(It.IsAny<string>(), It.IsAny<object?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new Exception("action down"));
            _webHookService.Setup(x => x.CallWebhook(It.IsAny<object>())).ThrowsAsync(new Exception("webhook down"));
            var logger = new CapturingLogger<TranslateAllEventConsumer>();

            var act = () => new TranslateAllEventConsumer(_keyManagementService.Object, _webHookService.Object, _actions.Object, logger).Consume(evt);

            await act.Should().NotThrowAsync();
            _keyManagementService.Verify(x => x.PublishTranslateAllNotification(true, "cor-1", 0, 0), Times.Once);
            _webHookService.Verify(x => x.CallWebhook(It.IsAny<object>()), Times.Once);
            logger.Entries.Where(e => e.Level == LogLevel.Error).Should().HaveCount(2);
        }

        [Fact]
        public async Task Spec5_the_action_is_published_before_the_webhook_is_awaited()
        {
            var evt = TranslateAll();
            _keyManagementService.Setup(x => x.ChangeAll(evt)).ReturnsAsync(Run(true));
            var webhook = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _webHookService.Setup(x => x.CallWebhook(It.IsAny<object>())).Returns(webhook.Task);

            var consume = new TranslateAllEventConsumer(_keyManagementService.Object, _webHookService.Object, _actions.Object, new CapturingLogger<TranslateAllEventConsumer>()).Consume(evt);

            consume.IsCompleted.Should().BeFalse();
            _keyManagementService.Verify(x => x.PublishTranslateAllNotification(true, "cor-1", 0, 0), Times.Once);
            _published.Should().ContainSingle().Which.Action.Should().Be("localization.translation.completed");
            webhook.SetResult(true);
            await consume;
        }

        // ---- SPEC4 H11: the resolved source language and the skipped count reach every signal ----

        [Fact]
        public async Task Spec4_H11_TranslateAll_reports_the_resolved_source_and_the_counts_and_keeps_the_webhook_Response_a_bool()
        {
            var evt = TranslateAll();
            evt.DefaultLanguage = "de-DE";
            _keyManagementService.Setup(x => x.ChangeAll(evt)).ReturnsAsync(new TranslationRunResult(true, 2, 1, "en-US"));
            object? webhookBody = null;
            _webHookService.Setup(x => x.CallWebhook(It.IsAny<object>())).Callback<object>(b => webhookBody = b).ReturnsAsync(true);

            await new TranslateAllEventConsumer(_keyManagementService.Object, _webHookService.Object, _actions.Object, new CapturingLogger<TranslateAllEventConsumer>()).Consume(evt);

            _keyManagementService.Verify(x => x.PublishTranslateAllNotification(true, "cor-1", 2, 1), Times.Once);
            _published.Should().ContainSingle().Which.Should().Be(("localization.translation.completed",
                "{\"moduleId\":\"m1\",\"projectKey\":\"p1\",\"defaultLanguage\":\"en-US\",\"isSuccess\":true,\"skippedCount\":2}"));
            using var webhook = JsonDocument.Parse(JsonSerializer.Serialize(webhookBody));
            webhook.RootElement.GetProperty("Response").ValueKind.Should().Be(JsonValueKind.True);
            webhook.RootElement.GetProperty("TranslateAllEvent").GetProperty("DefaultLanguage").GetString().Should().Be("de-DE", "the event is reported as it came");
        }

        [Fact]
        public async Task Spec4_H11_a_failed_run_without_a_source_reports_the_events_language_and_zero_skipped()
        {
            var evt = TranslateAll();
            _keyManagementService.Setup(x => x.ChangeAll(evt)).ReturnsAsync(TranslationRunResult.Failed());
            object? webhookBody = null;
            _webHookService.Setup(x => x.CallWebhook(It.IsAny<object>())).Callback<object>(b => webhookBody = b).ReturnsAsync(true);

            await new TranslateAllEventConsumer(_keyManagementService.Object, _webHookService.Object, _actions.Object, new CapturingLogger<TranslateAllEventConsumer>()).Consume(evt);

            _keyManagementService.Verify(x => x.PublishTranslateAllNotification(false, "cor-1", 0, 0), Times.Once);
            _published.Should().ContainSingle().Which.Json.Should().Be(
                "{\"moduleId\":\"m1\",\"projectKey\":\"p1\",\"defaultLanguage\":\"en-US\",\"isSuccess\":false,\"skippedCount\":0}");
            JsonSerializer.Serialize(webhookBody).Should().Contain("\"Response\":false");
        }

        [Fact]
        public async Task Spec4_the_Translate_Key_consumer_passes_the_counts_to_the_notification()
        {
            var evt = new TranslateBlocksLanguageKeyEvent { MessageCoRelationId = "cor-2", KeyId = "k1", DefaultLanguage = "de-DE" };
            _keyManagementService.Setup(x => x.TranslateBlocksLanguageKey(evt)).ReturnsAsync(new TranslationRunResult(true, 1, 1, "en-US"));

            await new TranslateBlocksLanguageKeyEventConsumer(_keyManagementService.Object, new CapturingLogger<TranslateBlocksLanguageKeyEventConsumer>()).Consume(evt);

            _keyManagementService.Verify(x => x.PublishTranslateBlocksLanguageKeyNotification(true, "cor-2", 1, 1), Times.Once);
        }

        [Fact]
        public async Task Spec4_H10_a_split_bulk_translate_notifies_the_totals_of_every_batch()
        {
            var evt = new TranslateBlocksLanguageKeysEvent { MessageCoRelationId = "cor-7", KeyIds = new List<string> { "k1" }, DefaultLanguage = "en-US", OperationId = "op-7", BatchCount = 3 };
            var own = new TranslationRunResult(true, 1, 0, "en-US");
            _keyManagementService.Setup(x => x.TranslateBlocksLanguageKeys(evt)).ReturnsAsync(own);
            _keyManagementService.Setup(x => x.CompleteTranslateBlocksLanguageKeysBatchAsync(evt, own)).ReturnsAsync(new TranslationRunResult(true, 3, 2, "en-US"));

            await new TranslateBlocksLanguageKeysEventConsumer(_keyManagementService.Object, new CapturingLogger<TranslateBlocksLanguageKeysEventConsumer>()).Consume(evt);

            _keyManagementService.Verify(x => x.CompleteTranslateBlocksLanguageKeysBatchAsync(evt, own), Times.Once);
            _keyManagementService.Verify(x => x.PublishTranslateBlocksLanguageKeyNotification(true, "cor-7", 3, 2), Times.Once);
        }

        [Fact]
        public async Task Spec4_a_single_bulk_translate_event_notifies_its_own_counts()
        {
            var evt = new TranslateBlocksLanguageKeysEvent { MessageCoRelationId = "cor-8", KeyIds = new List<string> { "k1" }, DefaultLanguage = "en-US", OperationId = "op-8" };
            _keyManagementService.Setup(x => x.TranslateBlocksLanguageKeys(evt)).ReturnsAsync(new TranslationRunResult(true, 2, 0, "en-US"));

            await new TranslateBlocksLanguageKeysEventConsumer(_keyManagementService.Object, new CapturingLogger<TranslateBlocksLanguageKeysEventConsumer>()).Consume(evt);

            _keyManagementService.Verify(x => x.CompleteTranslateBlocksLanguageKeysBatchAsync(It.IsAny<TranslateBlocksLanguageKeysEvent>(), It.IsAny<TranslationRunResult>()), Times.Never);
            _keyManagementService.Verify(x => x.PublishTranslateBlocksLanguageKeyNotification(true, "cor-8", 2, 0), Times.Once);
        }

        // ---- SPEC4: the Translate Key(s) consumers never throw and always notify ----

        [Fact]
        public async Task Spec4_the_Translate_Key_consumer_reports_a_null_result_as_failed()
        {
            var evt = new TranslateBlocksLanguageKeyEvent { MessageCoRelationId = "cor-9", KeyId = "k1", DefaultLanguage = "en-US" };
            _keyManagementService.Setup(x => x.TranslateBlocksLanguageKey(evt)).ReturnsAsync((TranslationRunResult)null!);

            var act = () => new TranslateBlocksLanguageKeyEventConsumer(_keyManagementService.Object, new CapturingLogger<TranslateBlocksLanguageKeyEventConsumer>()).Consume(evt);

            await act.Should().NotThrowAsync();
            _keyManagementService.Verify(x => x.PublishTranslateBlocksLanguageKeyNotification(false, "cor-9", 0, 0), Times.Once);
        }

        [Fact]
        public async Task Spec4_when_Translate_Key_throws_it_notifies_failure_and_logs_only_the_exception_type()
        {
            var evt = new TranslateBlocksLanguageKeyEvent { MessageCoRelationId = "cor-10", ProjectKey = "p1", KeyId = "k1", DefaultLanguage = "en-US" };
            _keyManagementService.Setup(x => x.TranslateBlocksLanguageKey(evt)).ThrowsAsync(new InvalidOperationException("secret key text Save_Button"));
            _keyManagementService.Setup(x => x.PublishTranslateBlocksLanguageKeyNotification(It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<int>()))
                .ThrowsAsync(new Exception("broker down Save_Button"));
            var logger = new CapturingLogger<TranslateBlocksLanguageKeyEventConsumer>();

            var act = () => new TranslateBlocksLanguageKeyEventConsumer(_keyManagementService.Object, logger).Consume(evt);

            await act.Should().NotThrowAsync();
            _keyManagementService.Verify(x => x.PublishTranslateBlocksLanguageKeyNotification(false, "cor-10", 0, 0), Times.Once);
            logger.Entries.Should().HaveCount(2).And.OnlyContain(e => e.Level == LogLevel.Error && e.Exception == null
                && e.Message.Contains("cor-10") && !e.Message.Contains("Save_Button"));
            logger.Entries[0].Message.Should().Contain(nameof(InvalidOperationException));
        }

        [Theory]
        [InlineData(null)]
        [InlineData(3)]
        public async Task Spec4_the_Translate_Keys_consumer_reports_a_null_result_as_failed(int? batchCount)
        {
            var evt = new TranslateBlocksLanguageKeysEvent { MessageCoRelationId = "cor-11", KeyIds = new List<string> { "k1" }, DefaultLanguage = "en-US", OperationId = "op-11", BatchCount = batchCount };
            _keyManagementService.Setup(x => x.TranslateBlocksLanguageKeys(evt)).ReturnsAsync((TranslationRunResult)null!);
            _keyManagementService.Setup(x => x.CompleteTranslateBlocksLanguageKeysBatchAsync(evt, It.IsAny<TranslationRunResult>()))
                .ReturnsAsync((TranslateBlocksLanguageKeysEvent _, TranslationRunResult r) => r);

            var act = () => new TranslateBlocksLanguageKeysEventConsumer(_keyManagementService.Object, new CapturingLogger<TranslateBlocksLanguageKeysEventConsumer>()).Consume(evt);

            await act.Should().NotThrowAsync();
            if (batchCount > 1)
            {
                // The failed batch is still recorded, so the split request can complete.
                _keyManagementService.Verify(x => x.CompleteTranslateBlocksLanguageKeysBatchAsync(evt, TranslationRunResult.Failed(null)), Times.Once);
            }
            _keyManagementService.Verify(x => x.PublishTranslateBlocksLanguageKeyNotification(false, "cor-11", 0, 0), Times.Once);
        }

        [Fact]
        public async Task Spec4_when_Translate_Keys_throws_it_records_and_notifies_failure_and_logs_only_the_exception_type()
        {
            var evt = new TranslateBlocksLanguageKeysEvent { MessageCoRelationId = "cor-12", ProjectKey = "p1", KeyIds = new List<string> { "k1" }, DefaultLanguage = "en-US", OperationId = "op-12", BatchCount = 2 };
            _keyManagementService.Setup(x => x.TranslateBlocksLanguageKeys(evt)).ThrowsAsync(new InvalidOperationException("secret key text Save_Button"));
            _keyManagementService.Setup(x => x.CompleteTranslateBlocksLanguageKeysBatchAsync(evt, It.IsAny<TranslationRunResult>()))
                .ReturnsAsync(new TranslationRunResult(false, 4, 1, "en-US"));
            _keyManagementService.Setup(x => x.PublishTranslateBlocksLanguageKeyNotification(It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<int>()))
                .ThrowsAsync(new Exception("broker down Save_Button"));
            var logger = new CapturingLogger<TranslateBlocksLanguageKeysEventConsumer>();

            var act = () => new TranslateBlocksLanguageKeysEventConsumer(_keyManagementService.Object, logger).Consume(evt);

            await act.Should().NotThrowAsync();
            _keyManagementService.Verify(x => x.CompleteTranslateBlocksLanguageKeysBatchAsync(evt, TranslationRunResult.Failed(null)), Times.Once);
            _keyManagementService.Verify(x => x.PublishTranslateBlocksLanguageKeyNotification(false, "cor-12", 4, 1), Times.Once);
            logger.Entries.Should().HaveCount(2).And.OnlyContain(e => e.Level == LogLevel.Error && e.Exception == null
                && e.Message.Contains("cor-12") && !e.Message.Contains("Save_Button"));
            logger.Entries[0].Message.Should().Contain(nameof(InvalidOperationException));
        }

        [Fact]
        public async Task RecheckGlossaryViolationsEventConsumer_Consume_RunsTheRecheck()
        {
            var evt = new RecheckGlossaryViolationsEvent { ProjectKey = "p1", GlossaryId = "g1" };
            var recheck = new Mock<IGlossaryRecheckService>();
            recheck.Setup(x => x.RecheckAsync(evt)).ReturnsAsync(new GlossaryRecheckResult { Ran = true });

            await new RecheckGlossaryViolationsEventConsumer(recheck.Object).Consume(evt);

            recheck.Verify(x => x.RecheckAsync(evt), Times.Once);
        }

        [Fact]
        public async Task TranslateBlocksLanguageKeyEventConsumer_Consume_TranslatesAndPublishes()
        {
            var evt = new TranslateBlocksLanguageKeyEvent { MessageCoRelationId = "cor-2", KeyId = "k1", DefaultLanguage = "en" };
            _keyManagementService.Setup(x => x.TranslateBlocksLanguageKey(evt)).ReturnsAsync(Run(true));

            var consumer = new TranslateBlocksLanguageKeyEventConsumer(_keyManagementService.Object, new CapturingLogger<TranslateBlocksLanguageKeyEventConsumer>());
            await consumer.Consume(evt);

            _keyManagementService.Verify(x => x.TranslateBlocksLanguageKey(evt), Times.Once);
            _keyManagementService.Verify(x => x.PublishTranslateBlocksLanguageKeyNotification(true, "cor-2", 0, 0), Times.Once);
        }

        [Fact]
        public async Task TranslateBlocksLanguageKeysEventConsumer_Consume_TranslatesAndPublishes()
        {
            var evt = new TranslateBlocksLanguageKeysEvent { MessageCoRelationId = "cor-3", KeyIds = new List<string> { "k1" }, DefaultLanguage = "en", OperationId = "op-1" };
            _keyManagementService.Setup(x => x.TranslateBlocksLanguageKeys(evt)).ReturnsAsync(Run(false));

            var consumer = new TranslateBlocksLanguageKeysEventConsumer(_keyManagementService.Object, new CapturingLogger<TranslateBlocksLanguageKeysEventConsumer>());
            await consumer.Consume(evt);

            _keyManagementService.Verify(x => x.TranslateBlocksLanguageKeys(evt), Times.Once);
            _keyManagementService.Verify(x => x.PublishTranslateBlocksLanguageKeyNotification(false, "cor-3", 0, 0), Times.Once);
        }

        [Fact]
        public async Task TranslateBlocksLanguageKeysEventConsumer_SplitRequest_WaitsForTheLastBatch()
        {
            var evt = new TranslateBlocksLanguageKeysEvent { MessageCoRelationId = "cor-5", KeyIds = new List<string> { "k1" }, DefaultLanguage = "en", OperationId = "op-2", BatchCount = 3 };
            _keyManagementService.Setup(x => x.TranslateBlocksLanguageKeys(evt)).ReturnsAsync(Run(true));
            _keyManagementService.Setup(x => x.CompleteTranslateBlocksLanguageKeysBatchAsync(evt, It.Is<TranslationRunResult>(r => r.Succeeded))).ReturnsAsync((TranslationRunResult?)null);

            await new TranslateBlocksLanguageKeysEventConsumer(_keyManagementService.Object, new CapturingLogger<TranslateBlocksLanguageKeysEventConsumer>()).Consume(evt);

            _keyManagementService.Verify(x => x.PublishTranslateBlocksLanguageKeyNotification(It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<int>()), Times.Never);
        }

        [Fact]
        public async Task TranslateBlocksLanguageKeysEventConsumer_SplitRequest_LastBatchNotifiesTheOverallResult()
        {
            var evt = new TranslateBlocksLanguageKeysEvent { MessageCoRelationId = "cor-6", KeyIds = new List<string> { "k1" }, DefaultLanguage = "en", OperationId = "op-3", BatchCount = 3 };
            _keyManagementService.Setup(x => x.TranslateBlocksLanguageKeys(evt)).ReturnsAsync(Run(true));
            _keyManagementService.Setup(x => x.CompleteTranslateBlocksLanguageKeysBatchAsync(evt, It.Is<TranslationRunResult>(r => r.Succeeded))).ReturnsAsync(Run(false));

            await new TranslateBlocksLanguageKeysEventConsumer(_keyManagementService.Object, new CapturingLogger<TranslateBlocksLanguageKeysEventConsumer>()).Consume(evt);

            _keyManagementService.Verify(x => x.PublishTranslateBlocksLanguageKeyNotification(false, "cor-6", 0, 0), Times.Once);
        }

        [Fact]
        public async Task UilmImportEventConsumer_Consume_WhenSuccess_CallsWebhook()
        {
            var evt = new UilmImportEvent { FileId = "f1", MessageCoRelationId = "cor-4", ProjectKey = "p1" };
            _keyManagementService.Setup(x => x.ImportUilmFileWithResultAsync(evt)).ReturnsAsync(new UilmImportResult());

            var consumer = new UilmImportEventConsumer(_keyManagementService.Object, _webHookService.Object, new Mock<ILocalizationUniquenessRepository>().Object, new Mock<ILogger<UilmImportEventConsumer>>().Object, _actions.Object, _notifications.Object);
            await consumer.Consume(evt);

            _keyManagementService.Verify(x => x.ImportUilmFileWithResultAsync(evt), Times.Once);
            _webHookService.Verify(x => x.CallWebhook(It.IsAny<object>()), Times.Once);
            _published.Should().ContainSingle().Which.Should().Be(("localization.import.completed",
                "{\"fileId\":\"f1\",\"projectKey\":\"p1\",\"isSuccess\":true,\"messageCoRelationId\":\"cor-4\",\"result\":{\"created\":0,\"updated\":0,\"unchanged\":0,\"skipped\":0,\"newModules\":0,\"skippedLanguages\":[],\"errorCode\":null}}"));
        }

        [Fact]
        public async Task UilmImportEventConsumer_Consume_WhenFailure_SkipsOldWebhook_ButPublishesTheAction()
        {
            var evt = new UilmImportEvent { FileId = "f1", MessageCoRelationId = "cor-4", ProjectKey = "p1" };
            _keyManagementService.Setup(x => x.ImportUilmFileWithResultAsync(evt)).ReturnsAsync(UilmImportResult.Failed(UilmImportErrorCodes.InvalidFile));

            var consumer = new UilmImportEventConsumer(_keyManagementService.Object, _webHookService.Object, new Mock<ILocalizationUniquenessRepository>().Object, new Mock<ILogger<UilmImportEventConsumer>>().Object, _actions.Object, _notifications.Object);
            await consumer.Consume(evt);

            _keyManagementService.Verify(x => x.ImportUilmFileWithResultAsync(evt), Times.Once);
            _webHookService.Verify(x => x.CallWebhook(It.IsAny<object>()), Times.Never);
            // The new action is sent on failure too; only the old webhook stays success-only.
            _published.Should().ContainSingle().Which.Should().Be(("localization.import.completed",
                "{\"fileId\":\"f1\",\"projectKey\":\"p1\",\"isSuccess\":false,\"messageCoRelationId\":\"cor-4\",\"result\":{\"created\":0,\"updated\":0,\"unchanged\":0,\"skipped\":0,\"newModules\":0,\"skippedLanguages\":[],\"errorCode\":\"INVALID_FILE\"}}"));
        }

        [Fact]
        public async Task UilmExportEventConsumer_Consume_ExportsAndPublishesNotification()
        {
            var evt = ExportEvent();
            var ready = Outcome(UilmExportStatus.Ready);
            _keyManagementService.Setup(x => x.RunUilmExportAsync(evt)).ReturnsAsync(ready);

            var consumer = new UilmExportEventConsumer(_keyManagementService.Object, new CapturingLogger<UilmExportEventConsumer>());
            await consumer.Consume(evt);

            _keyManagementService.Verify(x => x.RunUilmExportAsync(evt), Times.Once);
            _keyManagementService.Verify(x => x.PublishUilmExportNotification(ready), Times.Once);
            _keyManagementService.Verify(x => x.PublishUilmExportNotification(It.IsAny<UilmExportOutcome>()), Times.Once);
        }

        // ---- SPEC7: import and export always report their outcome ----

        private static UilmExportEvent ExportEvent() => new()
        {
            FileId = "file-9",
            MessageCoRelationId = "cor-5",
            CallerTenantId = "tenant-x",
            ProjectKey = "p1",
            FileName = "uilm_csv_20261202093015.csv"
        };

        private static UilmExportOutcome Outcome(string status, string? code = null, bool shouldNotify = true, Exception? unexpected = null) => new()
        {
            FileId = "file-9",
            FileName = "uilm_csv_20261202093015.csv",
            MessageCoRelationId = "cor-5",
            Status = status,
            ErrorCode = code,
            ErrorMessage = code is null ? null : UilmExportErrorCodes.MessageFor(code),
            ShouldNotify = shouldNotify,
            Unexpected = unexpected,
        };

        private static UilmImportEvent ImportEvent() => new() { FileId = "f1", MessageCoRelationId = "cor-4", ProjectKey = "p1" };

        private UilmImportEventConsumer ImportConsumer(ILogger<UilmImportEventConsumer>? logger = null) =>
            new(_keyManagementService.Object, _webHookService.Object, new Mock<ILocalizationUniquenessRepository>().Object,
                logger ?? new CapturingLogger<UilmImportEventConsumer>(), _actions.Object, _notifications.Object);

        [Fact]
        public async Task Spec7_C1_when_the_export_throws_one_failure_notification_is_sent_then_it_rethrows()
        {
            var evt = ExportEvent();
            var thrown = new InvalidOperationException("no default language");
            _keyManagementService.Setup(x => x.RunUilmExportAsync(evt)).ThrowsAsync(thrown);
            UilmExportOutcome? sent = null;
            _keyManagementService.Setup(x => x.PublishUilmExportNotification(It.IsAny<UilmExportOutcome>()))
                .Callback<UilmExportOutcome>(o => sent = o).Returns(Task.CompletedTask);
            var logger = new CapturingLogger<UilmExportEventConsumer>();

            var act = () => new UilmExportEventConsumer(_keyManagementService.Object, logger).Consume(evt);

            (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(thrown);
            _keyManagementService.Verify(x => x.PublishUilmExportNotification(It.IsAny<UilmExportOutcome>()), Times.Once);
            sent!.IsSuccess.Should().BeFalse();
            sent.FileId.Should().Be("file-9");
            sent.FileName.Should().Be("uilm_csv_20261202093015.csv");
            sent.MessageCoRelationId.Should().Be("cor-5");
            sent.ErrorCode.Should().Be(UilmExportErrorCodes.InternalError);
            sent.ErrorMessage.Should().NotContain("no default language", "the message never carries exception text");
            var error = logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error).Subject;
            error.Message.Should().Contain("file-9").And.Contain("cor-5");
            error.Exception.Should().BeSameAs(thrown);
        }

        [Fact]
        public async Task Spec7_C1_an_expected_failure_sends_one_failure_notification_without_throwing()
        {
            var evt = ExportEvent();
            var failed = Outcome(UilmExportStatus.Failed, UilmExportErrorCodes.UploadFailed);
            _keyManagementService.Setup(x => x.RunUilmExportAsync(evt)).ReturnsAsync(failed);

            var act = () => new UilmExportEventConsumer(_keyManagementService.Object, new CapturingLogger<UilmExportEventConsumer>()).Consume(evt);

            await act.Should().NotThrowAsync();
            _keyManagementService.Verify(x => x.PublishUilmExportNotification(failed), Times.Once);
        }

        [Fact]
        public async Task Spec23_C9_an_unexpected_failure_reported_by_the_run_is_notified_once_then_rethrown()
        {
            var evt = ExportEvent();
            var thrown = new InvalidOperationException("boom");
            var failed = Outcome(UilmExportStatus.Failed, UilmExportErrorCodes.InternalError, unexpected: thrown);
            _keyManagementService.Setup(x => x.RunUilmExportAsync(evt)).ReturnsAsync(failed);

            var act = () => new UilmExportEventConsumer(_keyManagementService.Object, new CapturingLogger<UilmExportEventConsumer>()).Consume(evt);

            (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(thrown);
            _keyManagementService.Verify(x => x.PublishUilmExportNotification(failed), Times.Once);
        }

        [Fact]
        public async Task Spec23_C10_a_redelivered_finished_export_sends_no_notification()
        {
            var evt = ExportEvent();
            _keyManagementService.Setup(x => x.RunUilmExportAsync(evt)).ReturnsAsync(Outcome(UilmExportStatus.Ready, shouldNotify: false));

            await new UilmExportEventConsumer(_keyManagementService.Object, new CapturingLogger<UilmExportEventConsumer>()).Consume(evt);

            _keyManagementService.Verify(x => x.PublishUilmExportNotification(It.IsAny<UilmExportOutcome>()), Times.Never);
        }

        [Fact]
        public async Task Spec7_C2_when_the_export_notification_throws_it_is_logged_and_not_sent_again()
        {
            var evt = ExportEvent();
            _keyManagementService.Setup(x => x.RunUilmExportAsync(evt)).ReturnsAsync(Outcome(UilmExportStatus.Ready));
            _keyManagementService.Setup(x => x.PublishUilmExportNotification(It.IsAny<UilmExportOutcome>()))
                .ThrowsAsync(new Exception("notification service down"));
            var logger = new CapturingLogger<UilmExportEventConsumer>();

            var act = () => new UilmExportEventConsumer(_keyManagementService.Object, logger).Consume(evt);

            await act.Should().NotThrowAsync();
            _keyManagementService.Verify(x => x.PublishUilmExportNotification(It.IsAny<UilmExportOutcome>()), Times.Once);
            logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error).Which.Message.Should().Contain("file-9");
        }

        [Fact]
        public async Task Spec7_C2_when_the_export_and_its_notification_both_throw_the_export_error_is_rethrown()
        {
            var evt = ExportEvent();
            _keyManagementService.Setup(x => x.RunUilmExportAsync(evt)).ThrowsAsync(new InvalidOperationException("export"));
            _keyManagementService.Setup(x => x.PublishUilmExportNotification(It.IsAny<UilmExportOutcome>()))
                .ThrowsAsync(new Exception("notification"));
            var logger = new CapturingLogger<UilmExportEventConsumer>();

            var act = () => new UilmExportEventConsumer(_keyManagementService.Object, logger).Consume(evt);

            (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("export");
            _keyManagementService.Verify(x => x.PublishUilmExportNotification(It.Is<UilmExportOutcome>(o => !o.IsSuccess && o.FileId == "file-9")), Times.Once);
            logger.Entries.Where(e => e.Level == LogLevel.Error).Should().HaveCount(2);
        }

        [Fact]
        public async Task Spec7_C3_when_the_import_throws_the_action_reports_false_no_webhook_and_it_rethrows()
        {
            var evt = ImportEvent();
            _keyManagementService.Setup(x => x.ImportUilmFileWithResultAsync(evt)).ThrowsAsync(new HttpRequestException("storage down"));
            var logger = new CapturingLogger<UilmImportEventConsumer>();

            var act = () => ImportConsumer(logger).Consume(evt);

            await act.Should().ThrowAsync<HttpRequestException>();
            _published.Should().ContainSingle().Which.Should().Be(("localization.import.completed",
                "{\"fileId\":\"f1\",\"projectKey\":\"p1\",\"isSuccess\":false,\"messageCoRelationId\":\"cor-4\",\"result\":{\"created\":0,\"updated\":0,\"unchanged\":0,\"skipped\":0,\"newModules\":0,\"skippedLanguages\":[],\"errorCode\":\"IMPORT_FAILED\"}}"));
            _webHookService.Verify(x => x.CallWebhook(It.IsAny<object>()), Times.Never);
            logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error).Which.Message.Should().Contain("f1");
        }

        [Fact]
        public async Task Spec7_H2_the_import_action_is_published_before_the_webhook_is_awaited()
        {
            var evt = ImportEvent();
            _keyManagementService.Setup(x => x.ImportUilmFileWithResultAsync(evt)).ReturnsAsync(new UilmImportResult());
            var webhook = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _webHookService.Setup(x => x.CallWebhook(It.IsAny<object>())).Returns(webhook.Task);

            var consume = ImportConsumer().Consume(evt);

            consume.IsCompleted.Should().BeFalse("the consumer awaits the webhook delivery");
            _published.Should().ContainSingle().Which.Should().Be(("localization.import.completed",
                "{\"fileId\":\"f1\",\"projectKey\":\"p1\",\"isSuccess\":true,\"messageCoRelationId\":\"cor-4\",\"result\":{\"created\":0,\"updated\":0,\"unchanged\":0,\"skipped\":0,\"newModules\":0,\"skippedLanguages\":[],\"errorCode\":null}}"));
            webhook.SetResult(true);
            await consume;
            _webHookService.Verify(x => x.CallWebhook(It.IsAny<object>()), Times.Once);
        }

        [Fact]
        public async Task Spec7_H12_the_import_webhook_body_is_unchanged()
        {
            var evt = ImportEvent();
            _keyManagementService.Setup(x => x.ImportUilmFileWithResultAsync(evt)).ReturnsAsync(new UilmImportResult());
            object? body = null;
            _webHookService.Setup(x => x.CallWebhook(It.IsAny<object>())).Callback<object>(b => body = b).ReturnsAsync(true);

            await ImportConsumer().Consume(evt);

            using var json = JsonDocument.Parse(JsonSerializer.Serialize(body));
            json.RootElement.EnumerateObject().Select(p => p.Name).Should().Equal("UilmImportEvent", "IsSuccess");
            json.RootElement.GetProperty("IsSuccess").GetBoolean().Should().BeTrue();
            json.RootElement.GetProperty("UilmImportEvent").GetProperty("FileId").GetString().Should().Be("f1");
        }

        [Fact]
        public async Task Spec7_C5_when_the_webhook_throws_the_action_is_still_published_and_the_consumer_does_not_throw()
        {
            var evt = ImportEvent();
            _keyManagementService.Setup(x => x.ImportUilmFileWithResultAsync(evt)).ReturnsAsync(new UilmImportResult());
            _webHookService.Setup(x => x.CallWebhook(It.IsAny<object>())).ThrowsAsync(new Exception("webhook repository down"));
            var logger = new CapturingLogger<UilmImportEventConsumer>();

            var act = () => ImportConsumer(logger).Consume(evt);

            await act.Should().NotThrowAsync();
            _published.Should().ContainSingle().Which.Json.Should().Contain("\"isSuccess\":true");
            logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error);
        }

        [Fact]
        public async Task Spec7_C5_when_the_webhook_is_not_delivered_the_consumer_warns_and_continues()
        {
            var evt = ImportEvent();
            _keyManagementService.Setup(x => x.ImportUilmFileWithResultAsync(evt)).ReturnsAsync(new UilmImportResult());
            _webHookService.Setup(x => x.CallWebhook(It.IsAny<object>())).ReturnsAsync(false);
            var logger = new CapturingLogger<UilmImportEventConsumer>();

            await ImportConsumer(logger).Consume(evt);

            _published.Should().ContainSingle().Which.Json.Should().Contain("\"isSuccess\":true");
            logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning).Which.Message.Should().Contain("f1");
        }

        [Fact]
        public async Task Spec7_when_publishing_the_import_action_throws_the_webhook_is_still_called()
        {
            var evt = ImportEvent();
            _keyManagementService.Setup(x => x.ImportUilmFileWithResultAsync(evt)).ReturnsAsync(new UilmImportResult());
            _actions.Setup(a => a.PublishAsync(It.IsAny<string>(), It.IsAny<object?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new Exception("action down"));
            _webHookService.Setup(x => x.CallWebhook(It.IsAny<object>())).ReturnsAsync(true);

            var act = () => ImportConsumer().Consume(evt);

            await act.Should().NotThrowAsync();
            _webHookService.Verify(x => x.CallWebhook(It.IsAny<object>()), Times.Once);
        }

        // ---- SPEC20: the import notification ----

        [Fact]
        public async Task Spec20_H9_H10_the_notification_then_the_action_then_the_webhook_each_run_once_with_the_result()
        {
            var evt = ImportEvent();
            var result = new UilmImportResult { Created = 1, Updated = 1, Skipped = 1, NewModules = 1, SkippedLanguages = new[] { "it-IT" } };
            var order = new List<string>();
            _keyManagementService.Setup(x => x.ImportUilmFileWithResultAsync(evt)).ReturnsAsync(result);
            _notifications.Setup(n => n.NotifyImportEvent(It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<UilmImportResult>()))
                .Callback(() => order.Add("notification")).ReturnsAsync(true);
            _actions.Setup(a => a.PublishAsync(It.IsAny<string>(), It.IsAny<object?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .Callback<string, object?, string?, CancellationToken>((name, data, _, _) => { order.Add("action"); _published.Add((name, JsonSerializer.Serialize(data))); })
                .Returns(Task.CompletedTask);
            _webHookService.Setup(x => x.CallWebhook(It.IsAny<object>())).Callback(() => order.Add("webhook")).ReturnsAsync(true);

            await ImportConsumer().Consume(evt);

            order.Should().Equal("notification", "action", "webhook");
            _notifications.Verify(n => n.NotifyImportEvent(true, "cor-4", "f1", result), Times.Once);
            _published.Should().ContainSingle().Which.Json.Should().Be(
                "{\"fileId\":\"f1\",\"projectKey\":\"p1\",\"isSuccess\":true,\"messageCoRelationId\":\"cor-4\"," +
                "\"result\":{\"created\":1,\"updated\":1,\"unchanged\":0,\"skipped\":1,\"newModules\":1,\"skippedLanguages\":[\"it-IT\"],\"errorCode\":null}}");
        }

        [Fact]
        public async Task Spec20_C15_a_partially_applied_import_is_notified_and_published_as_failed_without_the_webhook()
        {
            var evt = ImportEvent();
            _keyManagementService.Setup(x => x.ImportUilmFileWithResultAsync(evt)).ReturnsAsync(UilmImportResult.Failed(UilmImportErrorCodes.PartiallyApplied));

            await ImportConsumer().Consume(evt);

            _notifications.Verify(n => n.NotifyImportEvent(false, "cor-4", "f1", It.Is<UilmImportResult>(r => r.ErrorCode == "PARTIALLY_APPLIED")), Times.Once);
            _published.Should().ContainSingle().Which.Json.Should().Contain("\"isSuccess\":false").And.Contain("\"errorCode\":\"PARTIALLY_APPLIED\"");
            _webHookService.Verify(x => x.CallWebhook(It.IsAny<object>()), Times.Never);
        }

        [Fact]
        public async Task Spec20_C16_a_failing_notification_is_logged_and_the_action_and_webhook_still_run()
        {
            var evt = ImportEvent();
            _keyManagementService.Setup(x => x.ImportUilmFileWithResultAsync(evt)).ReturnsAsync(new UilmImportResult());
            _notifications.Setup(n => n.NotifyImportEvent(It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<UilmImportResult>()))
                .ThrowsAsync(new HttpRequestException("notification service down"));
            _webHookService.Setup(x => x.CallWebhook(It.IsAny<object>())).ReturnsAsync(true);
            var logger = new CapturingLogger<UilmImportEventConsumer>();

            var act = () => ImportConsumer(logger).Consume(evt);

            await act.Should().NotThrowAsync();
            _notifications.Verify(n => n.NotifyImportEvent(It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<UilmImportResult>()), Times.Once);
            _published.Should().ContainSingle().Which.Json.Should().Contain("\"isSuccess\":true");
            _webHookService.Verify(x => x.CallWebhook(It.IsAny<object>()), Times.Once);
            logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error).Which.Message.Should().Contain("f1").And.NotContain("Sichern");
        }

        [Fact]
        public async Task Spec20_C3_when_the_import_throws_the_notification_reports_the_failure_once_and_it_rethrows()
        {
            var evt = ImportEvent();
            _keyManagementService.Setup(x => x.ImportUilmFileWithResultAsync(evt)).ThrowsAsync(new HttpRequestException("storage down"));

            var act = () => ImportConsumer().Consume(evt);

            await act.Should().ThrowAsync<HttpRequestException>();
            _notifications.Verify(n => n.NotifyImportEvent(false, "cor-4", "f1", It.Is<UilmImportResult>(r => r.ErrorCode == "IMPORT_FAILED")), Times.Once);
        }
    }
}
