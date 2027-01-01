using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text;
using Blocks.Genesis;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Shared.Events;
using FluentAssertions;
using FluentValidation;
using Microsoft.Extensions.Logging;
using Moq;
using StorageDriver;
using Xunit;
using KeyModel = Localization.DomainService.Services.Key;

namespace Localization.DomainService.Tests.Services.Key
{
    /// <summary>
    /// SPEC5: Translate All crash safety (C1, H6, C4, C5, C16), keyset paging in ChangeAll (H2, H4, H5), and the
    /// idempotent per-batch progress of a split bulk translate (H7–H10, C6–C10, C13).
    /// </summary>
    public class KeyManagementServiceSpec5Tests
    {
        private readonly Mock<IKeyRepository> _keyRepository = new();
        private readonly Mock<ILanguageManagementService> _languages = new();
        private readonly Mock<IAssistantService> _assistant = new();
        private readonly Mock<IMessageClient> _messageClient = new();
        private readonly CapturingLogger _logger = new();
        private readonly List<List<BlocksLanguageKey>> _writes = new();
        private readonly List<SuggestLanguageRequest> _aiRequests = new();
        private readonly KeyManagementService _service;

        private sealed class CapturingLogger : ILogger<KeyManagementService>
        {
            public List<(LogLevel Level, string Message)> Entries { get; } = new();
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (Entries) Entries.Add((logLevel, formatter(state, exception)));
            }
        }

        public KeyManagementServiceSpec5Tests()
        {
            Localization.DomainService.Tests.Shared.TestBlocksContext.Set("spec5-keys");
            var storageDriver = new Mock<IStorageDriverService>();
            // SPEC4: translations are written back through the guarded write; every write lands here.
            _keyRepository.Setup(r => r.UpdateTranslatedKeysAsync(It.IsAny<IReadOnlyList<TranslatedKeyWrite>>()))
                .Callback<IReadOnlyList<TranslatedKeyWrite>>(writes => _writes.Add(writes.Select(w => w.Key).ToList()))
                .ReturnsAsync((IReadOnlyList<TranslatedKeyWrite> writes) =>
                    new TranslatedKeysWriteResult(writes.Select(w => w.Key.ItemId).ToList(), Array.Empty<string>(), DateTime.UtcNow));
            _assistant.Setup(a => a.SuggestTranslation(It.IsAny<SuggestLanguageRequest>()))
                .Callback<SuggestLanguageRequest>(r => { lock (_aiRequests) _aiRequests.Add(r); })
                .ReturnsAsync(new SuggestionResult { Content = "Speichern" });
            _languages.Setup(l => l.GetLanguagesAsync()).ReturnsAsync(Languages());

            _service = new KeyManagementService(
                _keyRepository.Object,
                new Mock<IKeyTimelineRepository>().Object,
                new Mock<ILanguageFileGenerationHistoryRepository>().Object,
                new Mock<IValidator<KeyModel>>().Object,
                _logger,
                _languages.Object,
                new Mock<IModuleManagementService>().Object,
                _messageClient.Object,
                _assistant.Object,
                storageDriver.Object,
                new StorageHelper(new Mock<ILogger<StorageHelper>>().Object, storageDriver.Object),
                new Mock<IServiceProvider>().Object,
                new Mock<INotificationService>().Object,
                new Mock<IGlossaryRepository>().Object);
        }

        private static List<Language> Languages() => new()
        {
            new() { LanguageCode = "en-US", LanguageName = "English", IsDefault = true },
            new() { LanguageCode = "de-DE", LanguageName = "German" }
        };

        private static BlocksLanguageKey Key(string itemId, string english = "Save", string german = "", string moduleId = "m1") => new()
        {
            ItemId = itemId,
            KeyName = "key_" + itemId,
            ModuleId = moduleId,
            Resources = new[] { new Resource { Culture = "en-US", Value = english }, new Resource { Culture = "de-DE", Value = german } }
        };

        private static TranslateAllEvent TranslateAll(string language = "en-US", string? moduleId = "m1") =>
            new() { MessageCoRelationId = "cor-1", ProjectKey = "spec5-keys", DefaultLanguage = language, ModuleId = moduleId };

        private void Pages(params List<BlocksLanguageKey>[] pages)
        {
            var sequence = _keyRepository.SetupSequence(r => r.GetUilmResourceKeysAfterAsync(It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<string?>()));
            foreach (var page in pages) sequence = sequence.ReturnsAsync(page);
        }

        private static List<BlocksLanguageKey> PageOf(int from, int count) =>
            Enumerable.Range(from, count).Select(i => Key("k" + i.ToString("D5"), english: "")).ToList();

        // ---- C1 (replaced by SPEC4 C3/C4): no unambiguous tenant default language ----

        public static IEnumerable<object?[]> UnconfiguredSources()
        {
            yield return new object?[] { "en-US", new List<Language>() };
            yield return new object?[] { "en-US", null };
            yield return new object?[] { "en-US", new List<Language> { new() { LanguageCode = "en-US", LanguageName = "", IsDefault = true }, new() { LanguageCode = "de-DE", LanguageName = "German" } } };
        }

        [Theory]
        [MemberData(nameof(UnconfiguredSources))]
        public async Task C1_without_an_unambiguous_tenant_default_the_run_ends_with_false_before_any_read(string source, List<Language>? languages)
        {
            _languages.Setup(l => l.GetLanguagesAsync()).ReturnsAsync(languages!);

            var done = await _service.ChangeAll(TranslateAll(source));

            done.Succeeded.Should().BeFalse();
            _keyRepository.Verify(r => r.GetUilmResourceKeysAfterAsync(It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<string?>()), Times.Never);
            _assistant.Verify(a => a.SuggestTranslation(It.IsAny<SuggestLanguageRequest>()), Times.Never);
            _keyRepository.Verify(r => r.UpdateTranslatedKeysAsync(It.IsAny<IReadOnlyList<TranslatedKeyWrite>>()), Times.Never);
            _logger.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Message == "Translate: no unambiguous default language for tenant spec5-keys");
        }

        [Fact]
        public async Task C1_an_unconfigured_event_source_is_ignored_in_favour_of_the_tenant_default()
        {
            Pages(new List<BlocksLanguageKey> { Key("k1") });

            var result = await _service.ChangeAll(TranslateAll("xx-XX"));

            result.Succeeded.Should().BeTrue();
            result.SourceLanguage.Should().Be("en-US");
            _aiRequests.Should().ContainSingle().Which.CurrentLanguageCode.Should().Be("en-US");
        }

        // ---- H2, H4, H5: keyset paging ----

        [Fact]
        public async Task H2_H4_H5_pages_after_the_last_id_of_each_page_and_stops_on_a_short_page()
        {
            Pages(PageOf(0, 1000), PageOf(1000, 1000), PageOf(2000, 500));

            (await _service.ChangeAll(TranslateAll(moduleId: "m1"))).Succeeded.Should().BeTrue();

            _keyRepository.Verify(r => r.GetUilmResourceKeysAfterAsync(null, KeyManagementService.ChangeAllPageSize, "m1"), Times.Once);
            _keyRepository.Verify(r => r.GetUilmResourceKeysAfterAsync("k00999", KeyManagementService.ChangeAllPageSize, "m1"), Times.Once);
            _keyRepository.Verify(r => r.GetUilmResourceKeysAfterAsync("k01999", KeyManagementService.ChangeAllPageSize, "m1"), Times.Once);
            _keyRepository.Verify(r => r.GetUilmResourceKeysAfterAsync(It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<string?>()), Times.Exactly(3));
        }

        [Fact]
        public async Task H5_a_full_last_page_needs_one_more_read_which_returns_nothing()
        {
            Pages(PageOf(0, 1000), new List<BlocksLanguageKey>());

            (await _service.ChangeAll(TranslateAll())).Succeeded.Should().BeTrue();

            _keyRepository.Verify(r => r.GetUilmResourceKeysAfterAsync(It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<string?>()), Times.Exactly(2));
        }

        // ---- H6, C4: one bad key never aborts the page ----

        [Fact]
        public async Task H6_a_key_with_null_resources_is_skipped_while_its_page_mate_is_translated()
        {
            var empty = new BlocksLanguageKey { ItemId = "k1", KeyName = "k1", ModuleId = "m1", Resources = null! };
            Pages(new List<BlocksLanguageKey> { empty, Key("k2") });

            (await _service.ChangeAll(TranslateAll())).Succeeded.Should().BeTrue();

            _aiRequests.Should().ContainSingle().Which.DestinationLanguageCode.Should().Be("de-DE");
            _writes.Should().ContainSingle().Which.Select(k => k.ItemId).Should().Equal("k2");
            _writes[0][0].Resources.Single(r => r.Culture == "de-DE").Value.Should().Be("Speichern");
        }

        [Fact]
        public async Task C4_a_null_resource_entry_no_longer_breaks_planning_and_both_keys_are_translated()
        {
            // SPEC42 6.1: a null entry (stored before Resources was validated) is skipped instead of throwing, so the
            // key is translated with its page mate and written without the null entry.
            var broken = new BlocksLanguageKey { ItemId = "k1", KeyName = "Secret_Name", ModuleId = "m1", Resources = new Resource[] { null!, new() { Culture = "en-US", Value = "Open" } } };
            Pages(new List<BlocksLanguageKey> { broken, Key("k2") });

            (await _service.ChangeAll(TranslateAll())).Succeeded.Should().BeTrue();

            _aiRequests.Should().HaveCount(2);
            var written = _writes.SelectMany(batch => batch).ToList();
            written.Select(k => k.ItemId).Should().BeEquivalentTo("k1", "k2");
            written.Single(k => k.ItemId == "k1").Resources.Should().NotContainNulls()
                .And.Contain(r => r.Culture == "en-US" && r.Value == "Open");
            _logger.Entries.Should().NotContain(e => e.Message.Contains("Secret_Name"));
        }

        // ---- SPEC42 finding 11 (H17, C20): only cultures of configured languages are translated ----

        [Theory]
        [InlineData(false, "")]
        [InlineData(true, "Bonjour")]
        public async Task H17_C20_a_culture_of_a_deleted_language_is_not_sent_to_the_AI_and_keeps_its_stored_value(bool retranslateExisting, string french)
        {
            var key = new BlocksLanguageKey
            {
                ItemId = "k1", KeyName = "key_k1", ModuleId = "m1",
                Resources = new[] { new Resource { Culture = "en-US", Value = "Save" }, new Resource { Culture = "de-DE", Value = "" }, new Resource { Culture = "fr-FR", Value = french } }
            };
            Pages(new List<BlocksLanguageKey> { key });
            var request = TranslateAll();
            request.RetranslateExisting = retranslateExisting;

            (await _service.ChangeAll(request)).Succeeded.Should().BeTrue();

            _aiRequests.Select(r => r.DestinationLanguageCode).Should().Equal("de-DE");
            var written = _writes.Single().Single();
            written.Resources.Single(r => r.Culture == "fr-FR").Value.Should().Be(french);
            written.Resources.Single(r => r.Culture == "de-DE").Value.Should().Be("Speichern");
        }

        [Fact]
        public void H6_HasKeywordValue_is_false_for_null_resources()
        {
            KeyManagementService.HasKeywordValue(null, "en-US").Should().BeFalse();
        }

        // ---- H11, C5: ConstructQuery ----

        [Fact]
        public void H11_ConstructQuery_uses_the_source_languages_configured_name()
        {
            var query = KeyManagementService.ConstructQuery(TranslateAll(), Key("k1"), new Resource { Culture = "en-US", Value = "Save" },
                new Resource { Culture = "de-DE" }, "German", Languages());

            query.CurrentLanguage.Should().Be("English");
            query.CurrentLanguageCode.Should().Be("en-US");
            query.DestinationLanguage.Should().Be("German");
        }

        [Fact]
        public void C5_ConstructQuery_with_an_unknown_source_code_returns_a_null_current_language()
        {
            var query = KeyManagementService.ConstructQuery(TranslateAll("xx-XX"), Key("k1"), new Resource { Culture = "xx-XX", Value = "Save" },
                new Resource { Culture = "de-DE" }, "German", Languages());

            query.CurrentLanguage.Should().BeNull();
            query.CurrentLanguageCode.Should().Be("xx-XX");
        }

        // ---- C16 (SPEC4 C5): Translate Key / Translate Keys with an unconfigured event source use the tenant default ----

        [Fact]
        public async Task C16_translate_key_with_an_unconfigured_event_source_translates_from_the_tenant_default()
        {
            var key = Key("k1", english: "Save", german: "Alt");
            _keyRepository.Setup(r => r.GetUilmResourceKey(It.IsAny<Expression<Func<BlocksLanguageKey, bool>>>(), It.IsAny<string>())).ReturnsAsync(key);

            var result = await _service.TranslateBlocksLanguageKey(new TranslateBlocksLanguageKeyEvent { MessageCoRelationId = "cor-1", DefaultLanguage = "xx-XX", KeyId = "k1" });

            result.Succeeded.Should().BeTrue();
            result.SourceLanguage.Should().Be("en-US");
            _aiRequests.Should().ContainSingle().Which.CurrentLanguageCode.Should().Be("en-US");
            key.Resources.Select(r => r.Value).Should().Equal("Save", "Speichern");
        }

        [Fact]
        public async Task C16_translate_keys_with_an_unconfigured_event_source_translates_from_the_tenant_default()
        {
            var keys = new Dictionary<string, BlocksLanguageKey> { ["k1"] = Key("k1", english: "Save", german: ""), ["k2"] = Key("k2", english: "Open", german: "") };
            // Bulk translate reads its keys with one query (#347 H11).
            _keyRepository.Setup(r => r.GetKeysByIdsAsync(It.IsAny<IReadOnlyCollection<string>>()))
                .ReturnsAsync((IReadOnlyCollection<string> ids) => ids.Select(id => keys[id]).ToList());

            var result = await _service.TranslateBlocksLanguageKeys(new TranslateBlocksLanguageKeysEvent
            {
                MessageCoRelationId = "cor-1", DefaultLanguage = "xx-XX", KeyIds = new List<string> { "k1", "k2" }, OperationId = "op-1"
            });

            result.Succeeded.Should().BeTrue();
            _aiRequests.Should().HaveCount(2).And.OnlyContain(r => r.CurrentLanguageCode == "en-US");
            keys["k1"].Resources.Select(r => r.Value).Should().Equal("Save", "Speichern");
        }

        [Fact]
        public async Task C16_the_AI_call_itself_is_guarded_by_the_source_language_name()
        {
            var key = Key("k1");
            var resources = key.Resources.ToList();

            await _service.ProcessMissingResource(TranslateAll("xx-XX"), key, resources[0], new Resource { Culture = "de-DE" }, resources, Languages());

            _assistant.Verify(a => a.SuggestTranslation(It.IsAny<SuggestLanguageRequest>()), Times.Never);
            resources.Single(r => r.Culture == "de-DE").Value.Should().Be("");
            _logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error && e.Message.Contains("xx-XX"));
        }

        // ---- H9: batch index on split events ----

        [Fact]
        public async Task H9_a_split_bulk_translate_numbers_its_events_0_to_B_minus_1_under_one_operation()
        {
            var sent = new List<TranslateBlocksLanguageKeysEvent>();
            _messageClient.Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<TranslateBlocksLanguageKeysEvent>>()))
                .Callback<ConsumerMessage<TranslateBlocksLanguageKeysEvent>>(msg => sent.Add(msg.Payload))
                .Returns(Task.CompletedTask);

            await _service.SendTranslateBlocksLanguageKeysEvent(new TranslateBlocksLanguageKeysRequest
            {
                KeyIds = Enumerable.Range(0, 2500).Select(i => "id" + i).ToList(),
                MessageCoRelationId = "cor-1", ProjectKey = "spec5-keys", DefaultLanguage = "en-US"
            });

            sent.Select(e => e.BatchIndex).Should().Equal(0, 1, 2);
            sent.Should().OnlyContain(e => e.BatchCount == 3 && e.OperationId == sent[0].OperationId);
            sent.Select(e => e.KeyIds.Count).Should().Equal(1000, 1000, 500);
        }

        [Fact]
        public async Task H9_a_single_event_has_no_batch_index()
        {
            TranslateBlocksLanguageKeysEvent? sent = null;
            _messageClient.Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<TranslateBlocksLanguageKeysEvent>>()))
                .Callback<ConsumerMessage<TranslateBlocksLanguageKeysEvent>>(msg => sent = msg.Payload)
                .Returns(Task.CompletedTask);

            await _service.SendTranslateBlocksLanguageKeysEvent(new TranslateBlocksLanguageKeysRequest
            {
                KeyIds = new List<string> { "a", "b" }, MessageCoRelationId = "cor-1", ProjectKey = "spec5-keys", DefaultLanguage = "en-US"
            });

            sent!.BatchIndex.Should().BeNull();
            sent.BatchCount.Should().BeNull();
        }

        // ---- C13: batch identity ----

        private static TranslateBlocksLanguageKeysEvent Batch(int? index, int? count = 3, params string[] keyIds) => new()
        {
            MessageCoRelationId = "cor-1",
            DefaultLanguage = "en-US",
            KeyIds = keyIds.Length == 0 ? new List<string> { "9f00", "9f01" } : keyIds.ToList(),
            OperationId = "op-1",
            BatchCount = count,
            BatchIndex = index
        };

        [Fact]
        public void C13_the_batch_id_is_b_plus_the_index_or_k_plus_the_sha256_of_the_first_key_for_legacy_events()
        {
            KeyManagementService.GetBulkTranslateBatchId(Batch(2)).Should().Be("b2");

            var expected = "k" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("9f00"))).ToLowerInvariant();
            KeyManagementService.GetBulkTranslateBatchId(Batch(null)).Should().Be(expected);
            KeyManagementService.GetBulkTranslateBatchId(Batch(null)).Should().Be(KeyManagementService.GetBulkTranslateBatchId(Batch(null)));
            KeyManagementService.GetBulkTranslateBatchId(Batch(null, 3, "other")).Should().NotBe(expected);
            expected.Should().MatchRegex("^k[0-9a-f]{64}$");
        }

        [Fact]
        public async Task C13_a_legacy_event_is_recorded_under_its_first_key_identity()
        {
            var expected = KeyManagementService.GetBulkTranslateBatchId(Batch(null));
            _keyRepository.Setup(r => r.RecordBulkTranslateBatchAsync("op-1", expected, true, It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(new BulkTranslateProgress(1, 0, false));

            (await _service.CompleteTranslateBlocksLanguageKeysBatchAsync(Batch(null), new TranslationRunResult(true, 0, 0, "en-US"))).Should().BeNull();

            _keyRepository.Verify(r => r.RecordBulkTranslateBatchAsync("op-1", expected, true, It.IsAny<int>(), It.IsAny<int>()), Times.Once);
        }

        // ---- H7, H8, H10, C8, C9, C10: completion ----

        [Theory]
        [InlineData(null)]
        [InlineData(1)]
        public async Task H10_a_single_event_returns_its_own_result_without_progress(int? count)
        {
            (await _service.CompleteTranslateBlocksLanguageKeysBatchAsync(Batch(null, count), new TranslationRunResult(false, 0, 0, "en-US")))!.Succeeded.Should().BeFalse();

            _keyRepository.Verify(r => r.RecordBulkTranslateBatchAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<int>(), It.IsAny<int>()), Times.Never);
            _keyRepository.Verify(r => r.TryCompleteBulkTranslateAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task H7_batches_before_the_last_return_null()
        {
            _keyRepository.Setup(r => r.RecordBulkTranslateBatchAsync("op-1", "b1", true, It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(new BulkTranslateProgress(2, 0, false));

            (await _service.CompleteTranslateBlocksLanguageKeysBatchAsync(Batch(1), new TranslationRunResult(true, 0, 0, "en-US"))).Should().BeNull();

            _keyRepository.Verify(r => r.TryCompleteBulkTranslateAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Theory]
        [InlineData(0, true)]
        [InlineData(1, false)]
        public async Task H7_H8_the_last_batch_claims_completion_and_reports_whether_every_batch_succeeded(int failed, bool expected)
        {
            _keyRepository.Setup(r => r.RecordBulkTranslateBatchAsync("op-1", "b2", true, It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(new BulkTranslateProgress(3, failed, false));
            _keyRepository.Setup(r => r.TryCompleteBulkTranslateAsync("op-1", It.IsAny<string>())).ReturnsAsync(true);

            (await _service.CompleteTranslateBlocksLanguageKeysBatchAsync(Batch(2), new TranslationRunResult(true, 0, 0, "en-US")))!.Succeeded.Should().Be(expected);

            _keyRepository.Verify(r => r.TryCompleteBulkTranslateAsync("op-1", It.IsAny<string>()), Times.Once);
        }

        [Fact]
        public async Task C8_a_delivery_that_loses_the_completion_claim_returns_null()
        {
            _keyRepository.Setup(r => r.RecordBulkTranslateBatchAsync("op-1", "b2", true, It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(new BulkTranslateProgress(3, 0, false));
            _keyRepository.Setup(r => r.TryCompleteBulkTranslateAsync("op-1", It.IsAny<string>())).ReturnsAsync(false);

            (await _service.CompleteTranslateBlocksLanguageKeysBatchAsync(Batch(2), new TranslationRunResult(true, 0, 0, "en-US"))).Should().BeNull();
        }

        [Fact]
        public async Task C9_a_delivery_after_the_completion_was_claimed_returns_null_without_claiming()
        {
            _keyRepository.Setup(r => r.RecordBulkTranslateBatchAsync("op-1", "b0", true, It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(new BulkTranslateProgress(3, 0, true));

            (await _service.CompleteTranslateBlocksLanguageKeysBatchAsync(Batch(0), new TranslationRunResult(true, 0, 0, "en-US"))).Should().BeNull();

            _keyRepository.Verify(r => r.TryCompleteBulkTranslateAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task C10_when_recording_fails_the_batch_notifies_with_its_own_result(bool succeeded)
        {
            _keyRepository.Setup(r => r.RecordBulkTranslateBatchAsync("op-1", "b1", succeeded, It.IsAny<int>(), It.IsAny<int>())).ThrowsAsync(new Exception("db down"));

            (await _service.CompleteTranslateBlocksLanguageKeysBatchAsync(Batch(1), new TranslationRunResult(succeeded, 0, 0, "en-US")))!.Succeeded.Should().Be(succeeded);

            _logger.Entries.Should().Contain(e => e.Level == LogLevel.Error);
        }

        [Fact]
        public async Task A_completion_claim_that_throws_once_is_retried()
        {
            _keyRepository.Setup(r => r.RecordBulkTranslateBatchAsync("op-1", "b2", true, It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(new BulkTranslateProgress(3, 1, false));
            _keyRepository.SetupSequence(r => r.TryCompleteBulkTranslateAsync("op-1", It.IsAny<string>()))
                .ThrowsAsync(new TimeoutException("blip"))
                .ReturnsAsync(true);

            (await _service.CompleteTranslateBlocksLanguageKeysBatchAsync(Batch(2), new TranslationRunResult(true, 0, 0, "en-US")))!.Succeeded.Should().BeFalse();

            _keyRepository.Verify(r => r.TryCompleteBulkTranslateAsync("op-1", It.IsAny<string>()), Times.Exactly(2));
        }

        [Fact]
        public async Task A_completion_claim_that_throws_twice_still_notifies_and_reports_a_failed_batch()
        {
            _keyRepository.Setup(r => r.RecordBulkTranslateBatchAsync("op-1", "b2", true, It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(new BulkTranslateProgress(3, 1, false));
            _keyRepository.Setup(r => r.TryCompleteBulkTranslateAsync("op-1", It.IsAny<string>())).ThrowsAsync(new TimeoutException("down"));

            // Unclaimed, the same success rule as a claimed completion applies: one failed batch fails the request.
            (await _service.CompleteTranslateBlocksLanguageKeysBatchAsync(Batch(2), new TranslationRunResult(true, 0, 0, "en-US")))!.Succeeded.Should().BeFalse();

            _keyRepository.Verify(r => r.TryCompleteBulkTranslateAsync("op-1", It.IsAny<string>()), Times.Exactly(2));
        }

        [Fact]
        public async Task A_claim_applied_on_the_server_but_lost_to_a_timeout_is_recognized_by_its_retry()
        {
            _keyRepository.Setup(r => r.RecordBulkTranslateBatchAsync("op-1", "b2", true, It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(new BulkTranslateProgress(3, 1, false));
            // Behaves like the progress document: the first call stores its claim id, then the reply is lost.
            string? completedBy = null;
            var claimIds = new List<string>();
            _keyRepository.Setup(r => r.TryCompleteBulkTranslateAsync("op-1", It.IsAny<string>()))
                .Returns<string, string>((_, claimId) =>
                {
                    claimIds.Add(claimId);
                    if (completedBy == null)
                    {
                        completedBy = claimId;
                        throw new TimeoutException("reply lost");
                    }
                    return Task.FromResult(completedBy == claimId);
                });

            (await _service.CompleteTranslateBlocksLanguageKeysBatchAsync(Batch(2), new TranslationRunResult(true, 0, 0, "en-US")))!.Succeeded.Should().BeFalse("this delivery won the claim and reports the failed batch");

            claimIds.Should().HaveCount(2);
            claimIds[1].Should().Be(claimIds[0], "the retry reuses the claim id of the first attempt");
            claimIds[0].Should().NotBeNullOrEmpty();
        }

        [Fact]
        public async Task Each_delivery_claims_with_its_own_claim_id()
        {
            _keyRepository.Setup(r => r.RecordBulkTranslateBatchAsync("op-1", "b2", true, It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(new BulkTranslateProgress(3, 0, false));
            var claimIds = new List<string>();
            _keyRepository.Setup(r => r.TryCompleteBulkTranslateAsync("op-1", It.IsAny<string>()))
                .Callback<string, string>((_, claimId) => claimIds.Add(claimId))
                .ReturnsAsync(false);

            await _service.CompleteTranslateBlocksLanguageKeysBatchAsync(Batch(2), new TranslationRunResult(true, 0, 0, "en-US"));
            await _service.CompleteTranslateBlocksLanguageKeysBatchAsync(Batch(2), new TranslationRunResult(true, 0, 0, "en-US"));

            claimIds.Should().HaveCount(2).And.OnlyHaveUniqueItems();
        }
    }
}
