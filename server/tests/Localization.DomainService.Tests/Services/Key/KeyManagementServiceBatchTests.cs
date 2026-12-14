using System.Linq.Expressions;
using FluentAssertions;
using FluentValidation;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Shared.Events;
using Localization.DomainService.Tests.Shared;
using Microsoft.Extensions.Logging;
using Blocks.Genesis;
using Moq;
using StorageDriver;
using Xunit;
using KeyModel = Localization.DomainService.Services.Key;

namespace Localization.DomainService.Tests.Services.Key
{
    /// <summary>
    /// #347 in <see cref="KeyManagementService"/>: Translate All and bulk translate ask the assistant for their items
    /// together with glossary enforcement on (H1, H2, C1), the single-key paths never do (C15), bulk translate reads its
    /// keys with one query in request order (H11, C14, P2), and the job log carries counts, key ids and codes only (H14, C16).
    /// </summary>
    public class KeyManagementServiceBatchTests
    {
        private const string Tenant = "batch-347-keys";

        private readonly Mock<IKeyRepository> _keyRepository = new();
        private readonly Mock<IKeyTimelineRepository> _timelines = new();
        private readonly Mock<ILanguageManagementService> _languages = new();
        private readonly Mock<IAssistantService> _assistant = new();
        private readonly Mock<IGlossaryTerminologyService> _terminology = new();
        private readonly Mock<IServiceProvider> _serviceProvider = new();
        private readonly ListLogger _logger = new();
        private readonly List<List<TranslatedKeyWrite>> _writes = new();
        private readonly List<SuggestLanguageRequest> _singleRequests = new();
        private readonly List<IReadOnlyList<SuggestLanguageRequest>> _batchRequests = new();
        private readonly KeyManagementService _service;

        /// <summary>What the fake assistant's batch answer carries besides the per-item answers.</summary>
        private BatchSuggestionStats _stats = new();

        private sealed class ListLogger : ILogger<KeyManagementService>
        {
            public List<(LogLevel Level, string Message)> Entries { get; } = new();
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (Entries) Entries.Add((logLevel, formatter(state, exception)));
            }
        }

        public KeyManagementServiceBatchTests()
        {
            TestBlocksContext.Set(Tenant);
            var storageDriver = new Mock<IStorageDriverService>();
            _keyRepository.SetupTranslatedWrites(calls: _writes);
            _timelines.Setup(t => t.BulkSaveKeyTimelinesAsync(It.IsAny<List<KeyTimeline>>(), It.IsAny<string>())).Returns(Task.CompletedTask);
            _assistant.Setup(a => a.SuggestTranslation(It.IsAny<SuggestLanguageRequest>()))
                .Returns((SuggestLanguageRequest request) =>
                {
                    lock (_singleRequests) _singleRequests.Add(request);
                    return Task.FromResult(new SuggestionResult { Content = "one " + request.SourceText });
                });
            _assistant.Setup(a => a.SuggestTranslations(It.IsAny<IReadOnlyList<SuggestLanguageRequest>>()))
                .Returns((IReadOnlyList<SuggestLanguageRequest> queries) =>
                {
                    _batchRequests.Add(queries);
                    return Task.FromResult(new BatchSuggestionResult
                    {
                        Results = queries.Select(q => q.SourceText == "fails"
                            ? new SuggestionResult()
                            : new SuggestionResult { Content = "batch " + q.SourceText, Validated = true }).ToList(),
                        Stats = _stats
                    });
                });
            _languages.Setup(l => l.GetLanguagesAsync()).ReturnsAsync(new List<Language>
            {
                new() { LanguageCode = "l1", LanguageName = "Default language", IsDefault = true },
                new() { LanguageCode = "l2", LanguageName = "Second language" },
                new() { LanguageCode = "l3", LanguageName = "Third language" }
            });
            _serviceProvider.Setup(x => x.GetService(typeof(IGlossaryTerminologyService))).Returns(_terminology.Object);
            Enforcement(true);

            _service = new KeyManagementService(
                _keyRepository.Object,
                _timelines.Object,
                new Mock<ILanguageFileGenerationHistoryRepository>().Object,
                new Mock<IValidator<KeyModel>>().Object,
                _logger,
                _languages.Object,
                new Mock<IModuleManagementService>().Object,
                new Mock<IMessageClient>().Object,
                _assistant.Object,
                storageDriver.Object,
                new StorageHelper(new Mock<ILogger<StorageHelper>>().Object, storageDriver.Object),
                _serviceProvider.Object,
                new Mock<INotificationService>().Object,
                new Mock<IGlossaryRepository>().Object);
        }

        private void Enforcement(bool on) => _terminology.SetupGet(t => t.IsEnforcementEnabled).Returns(on);

        private static BlocksLanguageKey Key(string itemId, string text = "Save", string module = "m1", string? context = null) => new()
        {
            ItemId = itemId,
            KeyName = "key_" + itemId,
            ModuleId = module,
            Context = context!,
            LastUpdateDate = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
            Resources = new[]
            {
                new Resource { Culture = "l1", Value = text },
                new Resource { Culture = "l2", Value = "" },
                new Resource { Culture = "l3", Value = "" }
            }
        };

        private List<IReadOnlyCollection<string>> StoredKeys(params BlocksLanguageKey[] keys)
        {
            var reads = new List<IReadOnlyCollection<string>>();
            _keyRepository.Setup(r => r.GetKeysByIdsAsync(It.IsAny<IReadOnlyCollection<string>>()))
                .Callback<IReadOnlyCollection<string>>(ids => reads.Add(ids.ToList()))
                // Shuffled, as the IN query has no order.
                .ReturnsAsync((IReadOnlyCollection<string> ids) => keys.Where(k => ids.Contains(k.ItemId)).Reverse().ToList());
            _keyRepository.Setup(r => r.GetUilmResourceKey(It.IsAny<Expression<Func<BlocksLanguageKey, bool>>>(), It.IsAny<string>()))
                .ReturnsAsync((Expression<Func<BlocksLanguageKey, bool>> filter, string _) => keys.FirstOrDefault(filter.Compile())!);
            return reads;
        }

        private Task<TranslationRunResult> TranslateKeys(params string[] keyIds) =>
            _service.TranslateBlocksLanguageKeys(new TranslateBlocksLanguageKeysEvent
            {
                MessageCoRelationId = "cor-1", ProjectKey = Tenant, DefaultLanguage = "l1", KeyIds = keyIds.ToList(), OperationId = "op-1"
            });

        private static string Value(BlocksLanguageKey key, string culture) => key.Resources.Single(r => r.Culture == culture).Value;

        // ---- H2, H11, C14, P2: bulk translate ----

        [Fact]
        public async Task H2_H11_P2_bulk_translate_reads_its_keys_once_and_asks_for_all_items_in_request_order()
        {
            var keys = new[] { Key("k1", "One"), Key("k2", "Two"), Key("k3", "Three") };
            var reads = StoredKeys(keys);

            var result = await TranslateKeys("k3", "k1", "k2");

            reads.Should().ContainSingle().Which.Should().Equal("k3", "k1", "k2");
            _keyRepository.Verify(r => r.GetUilmResourceKey(It.IsAny<Expression<Func<BlocksLanguageKey, bool>>>(), It.IsAny<string>()), Times.Never);
            _batchRequests.Should().ContainSingle();
            _batchRequests[0].Select(q => (q.SourceText, q.DestinationLanguageCode)).Should().Equal(
                ("Three", "l2"), ("Three", "l3"), ("One", "l2"), ("One", "l3"), ("Two", "l2"), ("Two", "l3"));
            _singleRequests.Should().BeEmpty();
            result.Should().Be(new TranslationRunResult(true, 0, 0, "l1"));
            _writes.Single().Select(w => w.Key.ItemId).Should().Equal("k3", "k1", "k2");
            Value(keys[0], "l2").Should().Be("batch One");
            Value(keys[2], "l3").Should().Be("batch Three");
        }

        [Fact]
        public async Task C14_missing_ids_are_skipped_with_todays_warning_and_the_rest_translated()
        {
            StoredKeys(Key("k1"), Key("k3"));

            var result = await TranslateKeys("k1", "gone", "k3");

            result.Succeeded.Should().BeTrue();
            _logger.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message == "TranslateBlocksLanguageKeys: Key with ID gone not found");
            _writes.Single().Select(w => w.Key.ItemId).Should().Equal("k1", "k3");
        }

        [Fact]
        public async Task C14_a_null_id_is_warned_as_not_found_and_not_queried()
        {
            var reads = StoredKeys(Key("k1"));

            var result = await _service.TranslateBlocksLanguageKeys(new TranslateBlocksLanguageKeysEvent
            {
                MessageCoRelationId = "cor-1", ProjectKey = Tenant, DefaultLanguage = "l1", KeyIds = new List<string> { null!, "k1" }, OperationId = "op-1"
            });

            result.Succeeded.Should().BeTrue();
            reads.Single().Should().Equal("k1");
            _logger.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message == "TranslateBlocksLanguageKeys: Key with ID  not found");
        }

        [Fact]
        public async Task C14_P2_an_empty_id_list_makes_no_query_and_no_call()
        {
            var reads = StoredKeys(Key("k1"));

            var result = await TranslateKeys();

            result.Succeeded.Should().BeTrue();
            reads.Should().BeEmpty();
            _keyRepository.Verify(r => r.GetKeysByIdsAsync(It.IsAny<IReadOnlyCollection<string>>()), Times.Never);
            _batchRequests.Should().BeEmpty();
        }

        [Fact]
        public async Task An_id_named_twice_is_read_and_translated_once()
        {
            var reads = StoredKeys(Key("k1"));

            await TranslateKeys("k1", "k1");

            reads.Single().Should().Equal("k1");
            _batchRequests.Single().Should().HaveCount(2, "one key, two missing languages");
        }

        [Fact]
        public async Task A_repository_failure_fails_the_event_as_a_per_key_read_failure_did()
        {
            _keyRepository.Setup(r => r.GetKeysByIdsAsync(It.IsAny<IReadOnlyCollection<string>>())).ThrowsAsync(new TimeoutException("db"));

            var result = await TranslateKeys("k1");

            result.Succeeded.Should().BeFalse();
            result.SourceLanguage.Should().Be("l1");
        }

        // ---- H1: Translate All ----

        [Fact]
        public async Task H1_Translate_All_asks_for_each_pages_items_together()
        {
            var page = Enumerable.Range(1, 3).Select(i => Key($"k{i}", $"Text {i}")).ToList();
            _keyRepository.SetupSequence(r => r.GetUilmResourceKeysAfterAsync(It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<string?>()))
                .ReturnsAsync(page)
                .ReturnsAsync(new List<BlocksLanguageKey>());

            var result = await _service.ChangeAll(new TranslateAllEvent { MessageCoRelationId = "cor", ProjectKey = Tenant, DefaultLanguage = "l1", ModuleId = "m1" });

            result.Succeeded.Should().BeTrue();
            _batchRequests.Should().ContainSingle().Which.Should().HaveCount(6);
            _singleRequests.Should().BeEmpty();
            page.Should().OnlyContain(k => Value(k, "l2").StartsWith("batch ", StringComparison.Ordinal));
        }

        // ---- C1, C15: one-at-a-time paths ----

        [Fact]
        public async Task C1_with_enforcement_off_bulk_translate_makes_one_suggestion_per_pair_and_no_batch()
        {
            Enforcement(false);
            StoredKeys(Key("k1", "One"), Key("k2", "Two"));

            await TranslateKeys("k1", "k2");

            _batchRequests.Should().BeEmpty();
            _singleRequests.Should().HaveCount(4);
        }

        [Fact]
        public async Task C1_with_enforcement_off_Translate_All_makes_one_suggestion_per_pair_and_no_batch()
        {
            Enforcement(false);
            _keyRepository.SetupSequence(r => r.GetUilmResourceKeysAfterAsync(It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<string?>()))
                .ReturnsAsync(new List<BlocksLanguageKey> { Key("k1") })
                .ReturnsAsync(new List<BlocksLanguageKey>());

            await _service.ChangeAll(new TranslateAllEvent { MessageCoRelationId = "cor", ProjectKey = Tenant, DefaultLanguage = "l1" });

            _batchRequests.Should().BeEmpty();
            _singleRequests.Should().HaveCount(2);
        }

        [Fact]
        public async Task A9_the_test_seam_sends_batched_paths_one_at_a_time()
        {
            _service.BatchTranslationDisabled = true;
            StoredKeys(Key("k1"));

            await TranslateKeys("k1");

            _batchRequests.Should().BeEmpty();
            _singleRequests.Should().HaveCount(2);
        }

        [Fact]
        public async Task C15_translating_one_key_never_batches()
        {
            StoredKeys(Key("k1"));

            await _service.TranslateBlocksLanguageKey(new TranslateBlocksLanguageKeyEvent { MessageCoRelationId = "cor", ProjectKey = Tenant, DefaultLanguage = "l1", KeyId = "k1" });

            _batchRequests.Should().BeEmpty();
            _singleRequests.Should().HaveCount(2);
        }

        [Fact]
        public async Task C15_the_process_helpers_never_batch()
        {
            var languages = await _languages.Object.GetLanguagesAsync();
            var request = new TranslateAllEvent { MessageCoRelationId = "cor", ProjectKey = Tenant, DefaultLanguage = "l1" };

            await _service.ProcessChangeAll(request, new[] { Key("a") }.AsQueryable(), languages);
            await _service.ProcessResourceKey(request, Key("b"), languages, new List<BlocksLanguageKey>());
            var key = Key("c");
            var resources = key.Resources.ToList();
            await _service.ProcessMissingResource(request, key, resources[0], resources[1], resources, languages);

            _batchRequests.Should().BeEmpty();
            _singleRequests.Should().HaveCount(5);
        }

        [Fact]
        public async Task A_pair_whose_language_has_no_name_is_not_sent_and_counts_not_translated()
        {
            _languages.Setup(l => l.GetLanguagesAsync()).ReturnsAsync(new List<Language>
            {
                new() { LanguageCode = "l1", LanguageName = "Default language", IsDefault = true },
                new() { LanguageCode = "l2", LanguageName = "Second language" },
                new() { LanguageCode = "l3", LanguageName = "" }
            });
            var key = Key("k1");
            StoredKeys(key);

            var result = await TranslateKeys("k1");

            _batchRequests.Single().Select(q => q.DestinationLanguageCode).Should().Equal("l2");
            result.NotTranslatedCount.Should().Be(1);
            Value(key, "l2").Should().Be("batch Save");
        }

        // ---- H12: counts ----

        [Fact]
        public async Task H12_an_item_the_batch_left_untranslated_counts_its_key_as_not_translated()
        {
            var keys = new[] { Key("k1", "fails"), Key("k2", "Fine") };
            StoredKeys(keys);

            var result = await TranslateKeys("k1", "k2");

            result.NotTranslatedCount.Should().Be(1);
            _writes.Single().Select(w => w.Key.ItemId).Should().Equal("k2");
            Value(keys[0], "l2").Should().BeEmpty();
        }

        // ---- H14, C16: job log ----

        [Fact]
        public async Task H14_C16_the_job_log_has_counts_key_ids_and_codes_only()
        {
            var keys = new[] { Key("k1", "Secret source one", context: "Hidden context"), Key("k2", "Secret source two") };
            StoredKeys(keys);
            _stats = new BatchSuggestionStats { Batches = 2, BatchCalls = 3, CorrectionBatches = 1 };
            _stats.SinglePathItems[TranslationBatchReasons.LongSource] = 1;
            _stats.SinglePathItems[TranslationBatchReasons.BadJson] = 2;
            _stats.Events.Add(new TranslationBatchEvent(TranslationBatchReasons.BadJson, false, 2, new[] { 0, 2 }));
            _stats.Events.Add(new TranslationBatchEvent(TranslationBatchReasons.NonRetryable, true, 2, new[] { 1, 3 }, "invalid_request_error"));

            await TranslateKeys("k1", "k2");

            var messages = _logger.Entries.Select(e => e.Message).ToList();
            messages.Should().Contain("Translate: a batch answer could not be used (bad_json, error none); 2 items of a batch of 2 are translated one at a time; keys k1,k2");
            messages.Should().Contain("Translate: a batch call failed (non_retryable, error invalid_request_error); 2 items of a batch of 2 are not translated; keys k1,k2");
            messages.Should().Contain("Translate: 4 items, 2 batches in 3 batch calls, 1 correction batches, single path [bad_json=2, long_source=1], 0 not translated");
            string.Join("\n", messages).Should().NotContainAny("Secret source", "Hidden context", "batch Secret");
        }

        [Fact]
        public async Task H14_a_job_without_single_path_items_says_none()
        {
            StoredKeys(Key("k1"));

            await TranslateKeys("k1");

            _logger.Entries.Should().Contain(e => e.Level == LogLevel.Information
                && e.Message == "Translate: 2 items, 0 batches in 0 batch calls, 0 correction batches, single path [none], 0 not translated");
        }
    }
}
