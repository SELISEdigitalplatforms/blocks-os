using System.Linq.Expressions;
using Blocks.Genesis;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Shared;
using Localization.DomainService.Shared.Events;
using Localization.DomainService.Tests.Shared;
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
    /// SPEC4: the guarded translation write-back (H1, H2, H4, C1, C6–C8, C12), the server-side source language
    /// (H5–H7, C3–C5), not-sent and empty answers (H13, C16, C17), the violations of answers applied without
    /// validation (H8, H9, C9, C10) and the skipped/not-translated totals of a split bulk translate (H10, C14).
    /// </summary>
    public class KeyManagementServiceSpec4Tests
    {
        private const string _tenant = "spec4-tenant";
        private static readonly DateTime _readTime = new(2026, 11, 20, 10, 0, 0, 500, DateTimeKind.Utc);

        private readonly Mock<IKeyRepository> _keyRepository = new();
        private readonly Mock<IKeyTimelineRepository> _timelines = new();
        private readonly Mock<ILanguageManagementService> _languages = new();
        private readonly Mock<IAssistantService> _assistant = new();
        private readonly Mock<IGlossaryTerminologyService> _terminology = new();
        private readonly Mock<IServiceProvider> _serviceProvider = new();
        private readonly CapturingLogger _logger = new();
        private readonly List<List<TranslatedKeyWrite>> _writes = new();
        private readonly List<KeyTimeline> _savedTimelines = new();
        private readonly List<SuggestLanguageRequest> _aiRequests = new();
        private readonly Dictionary<string, SuggestionResult?> _answers = new(StringComparer.Ordinal);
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

        public KeyManagementServiceSpec4Tests()
        {
            Localization.DomainService.Tests.Shared.TestBlocksContext.Set(_tenant);
            var storageDriver = new Mock<IStorageDriverService>();
            _keyRepository.SetupTranslatedWrites(calls: _writes);
            _timelines.Setup(t => t.BulkSaveKeyTimelinesAsync(It.IsAny<List<KeyTimeline>>(), It.IsAny<string>()))
                .Callback<List<KeyTimeline>, string>((timelines, _) => _savedTimelines.AddRange(timelines))
                .Returns(Task.CompletedTask);
            _assistant.Setup(a => a.SuggestTranslation(It.IsAny<SuggestLanguageRequest>()))
                .Returns((SuggestLanguageRequest request) =>
                {
                    lock (_aiRequests) _aiRequests.Add(request);
                    // A null answer stands for an assistant that returned nothing (C16).
                    return Task.FromResult(_answers.TryGetValue(request.DestinationLanguageCode ?? "", out var answer)
                        ? answer!
                        : new SuggestionResult { Content = "AI " + request.DestinationLanguageCode });
                });
            // With enforcement on, Translate All and bulk translate ask for their items together (#347); answered item by item here.
            _assistant.Setup(a => a.SuggestTranslations(It.IsAny<IReadOnlyList<SuggestLanguageRequest>>()))
                .Returns(async (IReadOnlyList<SuggestLanguageRequest> queries) => new BatchSuggestionResult
                {
                    Results = await Task.WhenAll(queries.Select(query => _assistant.Object.SuggestTranslation(query)))
                });
            _languages.Setup(l => l.GetLanguagesAsync()).ReturnsAsync(Languages());
            _serviceProvider.Setup(x => x.GetService(typeof(IGlossaryTerminologyService))).Returns(_terminology.Object);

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

        private static List<Language> Languages(string defaultCode = "en-US", params string[] moreDefaults) => new()
        {
            new() { LanguageCode = "en-US", LanguageName = "English", IsDefault = defaultCode == "en-US" || moreDefaults.Contains("en-US") },
            new() { LanguageCode = "de-DE", LanguageName = "German", IsDefault = defaultCode == "de-DE" || moreDefaults.Contains("de-DE") },
            new() { LanguageCode = "fr-FR", LanguageName = "French", IsDefault = defaultCode == "fr-FR" || moreDefaults.Contains("fr-FR") }
        };

        private static BlocksLanguageKey Key(string itemId, string english = "Save", string german = "", string french = "", List<KeyGlossaryViolation>? violations = null) => new()
        {
            ItemId = itemId,
            KeyName = "Secret_Key_" + itemId,
            ModuleId = "m1",
            LastUpdateDate = _readTime,
            Resources = new[]
            {
                new Resource { Culture = "en-US", Value = english },
                new Resource { Culture = "de-DE", Value = german },
                new Resource { Culture = "fr-FR", Value = french }
            },
            GlossaryViolations = violations
        };

        private static string Value(BlocksLanguageKey key, string culture) => key.Resources.Single(r => r.Culture == culture).Value;

        private static KeyGlossaryViolation Violation(string culture, string glossaryId) => new()
        {
            Culture = culture,
            GlossaryId = glossaryId,
            Term = "Workspace",
            Kind = GlossaryViolationKinds.MissingTranslation,
            DetectedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        };

        private static TranslateAllEvent TranslateAll(string language = "en-US") =>
            new() { MessageCoRelationId = "cor-1", ProjectKey = _tenant, DefaultLanguage = language, ModuleId = "m1" };

        private void Pages(params List<BlocksLanguageKey>[] pages)
        {
            var sequence = _keyRepository.SetupSequence(r => r.GetUilmResourceKeysAfterAsync(It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<string?>()));
            foreach (var page in pages) sequence = sequence.ReturnsAsync(page);
            sequence.ReturnsAsync(new List<BlocksLanguageKey>());
        }

        private void StoredKeys(params BlocksLanguageKey[] keys)
        {
            var byId = keys.ToDictionary(k => k.ItemId);
            _keyRepository.Setup(r => r.GetUilmResourceKey(It.IsAny<Expression<Func<BlocksLanguageKey, bool>>>(), It.IsAny<string>()))
                .ReturnsAsync((Expression<Func<BlocksLanguageKey, bool>> filter, string _) => byId.Values.FirstOrDefault(filter.Compile())!);
            // Bulk translate reads its keys with one query (#347 H11).
            _keyRepository.Setup(r => r.GetKeysByIdsAsync(It.IsAny<IReadOnlyCollection<string>>()))
                .ReturnsAsync((IReadOnlyCollection<string> ids) => ids.Where(byId.ContainsKey).Select(id => byId[id]).ToList());
        }

        private void RepositorySkips(params string[] skippedIds)
        {
            _keyRepository.SetupTranslatedWrites(calls: _writes, skippedIds: skippedIds);
        }

        private Task<TranslationRunResult> TranslateKey(string keyId, string language = "en-US") =>
            _service.TranslateBlocksLanguageKey(new TranslateBlocksLanguageKeyEvent { MessageCoRelationId = "cor-1", ProjectKey = _tenant, DefaultLanguage = language, KeyId = keyId });

        private Task<TranslationRunResult> TranslateKeys(string language, params string[] keyIds) =>
            _service.TranslateBlocksLanguageKeys(new TranslateBlocksLanguageKeysEvent
            {
                MessageCoRelationId = "cor-1", ProjectKey = _tenant, DefaultLanguage = language, KeyIds = keyIds.ToList(), OperationId = "op-bulk"
            });

        private void VerifyNoReadNoAiNoWrite()
        {
            _keyRepository.Verify(r => r.GetUilmResourceKeysAfterAsync(It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<string?>()), Times.Never);
            _keyRepository.Verify(r => r.GetUilmResourceKey(It.IsAny<Expression<Func<BlocksLanguageKey, bool>>>(), It.IsAny<string>()), Times.Never);
            _assistant.Verify(a => a.SuggestTranslation(It.IsAny<SuggestLanguageRequest>()), Times.Never);
            _keyRepository.Verify(r => r.UpdateTranslatedKeysAsync(It.IsAny<IReadOnlyList<TranslatedKeyWrite>>()), Times.Never);
            _keyRepository.Verify(r => r.UpdateUilmResourceKeysForChangeAll(It.IsAny<List<BlocksLanguageKey>>()), Times.Never);
        }

        // ---- H5, C3, C4: source-language resolution ----

        public static IEnumerable<object?[]> SourceCases()
        {
            yield return new object?[] { "one default wins over the event", Languages("en-US"), "de-DE", "en-US" };
            yield return new object?[] { "one default, event agrees", Languages("en-US"), "en-US", "en-US" };
            yield return new object?[] { "no default", Languages("none"), "en-US", null };
            yield return new object?[] { "no languages", new List<Language>(), "en-US", null };
            yield return new object?[] { "null languages", null, "en-US", null };
            yield return new object?[] { "several defaults, no match", Languages("en-US", "de-DE"), "fr-FR", null };
            yield return new object?[] { "several defaults, one matches", Languages("en-US", "de-DE"), "de-DE", "de-DE" };
            yield return new object?[] { "a default without a name does not count", new List<Language>
            {
                new() { LanguageCode = "en-US", LanguageName = " ", IsDefault = true },
                new() { LanguageCode = "de-DE", LanguageName = "German", IsDefault = true }
            }, "en-US", "de-DE" };
        }

        [Theory]
        [MemberData(nameof(SourceCases))]
        public void H5_C3_C4_the_source_is_the_tenants_one_default_language(string scenario, List<Language>? languages, string requested, string? expected)
        {
            KeyManagementService.FindSourceLanguage(languages, requested).Should().Be(expected, scenario);
        }

        [Fact]
        public async Task H5_C5_Translate_All_translates_from_the_tenant_default_whatever_the_event_says_and_logs_both_codes()
        {
            Pages(new List<BlocksLanguageKey> { Key("k1", english: "Save") });

            var result = await _service.ChangeAll(TranslateAll("de-DE"));

            result.Should().Be(new TranslationRunResult(true, 0, 0, "en-US"));
            _aiRequests.Should().HaveCount(2).And.OnlyContain(r => r.CurrentLanguageCode == "en-US" && r.CurrentLanguage == "English" && r.SourceText == "Save");
            _aiRequests.Select(r => r.DestinationLanguageCode).Should().BeEquivalentTo("de-DE", "fr-FR");
            var written = _writes.Should().ContainSingle().Subject.Should().ContainSingle().Subject.Key;
            Value(written, "en-US").Should().Be("Save");
            var info = _logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Information && e.Message.Contains("differs from the tenant default")).Subject;
            info.Message.Should().Contain("de-DE").And.Contain("en-US").And.NotContain("Save").And.NotContain("Secret_Key");
        }

        public static IEnumerable<object[]> UnresolvedSources()
        {
            yield return new object[] { Languages("none"), "en-US" };
            yield return new object[] { Languages("en-US", "de-DE"), "fr-FR" };
        }

        [Theory]
        [MemberData(nameof(UnresolvedSources))]
        public async Task C3_C4_Translate_All_without_an_unambiguous_default_fails_before_reading_keys(List<Language> languages, string requested)
        {
            _languages.Setup(l => l.GetLanguagesAsync()).ReturnsAsync(languages);

            var result = await _service.ChangeAll(TranslateAll(requested));

            result.Should().Be(new TranslationRunResult(false, 0, 0, null));
            VerifyNoReadNoAiNoWrite();
            _logger.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Message == $"Translate: no unambiguous default language for tenant {_tenant}");
        }

        [Theory]
        [MemberData(nameof(UnresolvedSources))]
        public async Task C3_C4_Translate_Key_without_an_unambiguous_default_fails_before_reading_the_key(List<Language> languages, string requested)
        {
            _languages.Setup(l => l.GetLanguagesAsync()).ReturnsAsync(languages);
            StoredKeys(Key("k1"));

            var result = await TranslateKey("k1", requested);

            result.Succeeded.Should().BeFalse();
            result.SkippedCount.Should().Be(0);
            VerifyNoReadNoAiNoWrite();
        }

        [Theory]
        [MemberData(nameof(UnresolvedSources))]
        public async Task C3_C4_Translate_Keys_without_an_unambiguous_default_fails_before_reading_keys(List<Language> languages, string requested)
        {
            _languages.Setup(l => l.GetLanguagesAsync()).ReturnsAsync(languages);
            StoredKeys(Key("k1"), Key("k2"));

            var result = await TranslateKeys(requested, "k1", "k2");

            result.Succeeded.Should().BeFalse();
            result.SkippedCount.Should().Be(0);
            VerifyNoReadNoAiNoWrite();
        }

        [Fact]
        public async Task C4_with_several_defaults_the_one_the_event_names_is_the_source()
        {
            _languages.Setup(l => l.GetLanguagesAsync()).ReturnsAsync(Languages("en-US", "fr-FR"));
            Pages(new List<BlocksLanguageKey> { Key("k1", english: "", german: "", french: "Ouvrir") });

            var result = await _service.ChangeAll(TranslateAll("fr-FR"));

            result.SourceLanguage.Should().Be("fr-FR");
            _aiRequests.Should().HaveCount(2).And.OnlyContain(r => r.CurrentLanguageCode == "fr-FR" && r.SourceText == "Ouvrir");
            _aiRequests.Select(r => r.DestinationLanguageCode).Should().BeEquivalentTo("en-US", "de-DE");
        }

        // ---- H6, C5, Example 4: Translate Key retranslates every culture but the tenant default ----

        [Fact]
        public async Task H6_C5_Example4_Translate_Key_with_a_wrong_client_source_keeps_the_tenant_default_value()
        {
            var key = Key("k2", english: "Open", german: "Öffnen", french: "Ouvrir");
            StoredKeys(key);
            _answers["de-DE"] = new SuggestionResult { Content = "Aufmachen" };
            _answers["fr-FR"] = new SuggestionResult { Content = "Ouvre" };

            var result = await TranslateKey("k2", "de-DE");

            result.Should().Be(new TranslationRunResult(true, 0, 0, "en-US"));
            _aiRequests.Should().HaveCount(2).And.OnlyContain(r => r.CurrentLanguageCode == "en-US" && r.SourceText == "Open");
            var written = _writes.Should().ContainSingle().Subject.Should().ContainSingle().Subject.Key;
            Value(written, "en-US").Should().Be("Open");
            Value(written, "de-DE").Should().Be("Aufmachen");
            Value(written, "fr-FR").Should().Be("Ouvre");
        }

        [Fact]
        public async Task H7_Translate_All_fills_only_the_empty_values_of_non_default_cultures()
        {
            Pages(new List<BlocksLanguageKey> { Key("k1", english: "Save", german: "Sichern", french: "") });

            await _service.ChangeAll(TranslateAll());

            _aiRequests.Should().ContainSingle().Which.DestinationLanguageCode.Should().Be("fr-FR");
            var written = _writes.Single().Single().Key;
            Value(written, "de-DE").Should().Be("Sichern");
            Value(written, "fr-FR").Should().Be("AI fr-FR");
        }

        // ---- H1, H2, C1, C6, C7, C8: the guarded write and its timelines ----

        [Fact]
        public async Task H1_H2_the_write_carries_the_read_timestamp_and_each_written_key_gets_one_timeline_entry()
        {
            Pages(new List<BlocksLanguageKey> { Key("k1"), Key("k2") });

            var result = await _service.ChangeAll(TranslateAll());

            result.Should().Be(new TranslationRunResult(true, 0, 0, "en-US"));
            var writes = _writes.Should().ContainSingle().Subject;
            writes.Select(w => w.Key.ItemId).Should().Equal("k1", "k2");
            writes.Should().OnlyContain(w => w.ReadLastUpdateDate == _readTime && w.ViolationCultures.Count == 0);
            _savedTimelines.Select(t => t.EntityId).Should().Equal("k1", "k2");
            _savedTimelines.Should().OnlyContain(t => t.LogFrom == LogFromConstants.TranslateAll
                && t.CurrentData!.LastUpdateDate == TranslatedKeyWriteMock.WriteTime
                && t.PreviousData!.LastUpdateDate == _readTime);
            _savedTimelines.Select(t => t.OperationId).Distinct().Should().ContainSingle().Which.Should().NotBeNullOrEmpty();
            _keyRepository.Verify(r => r.UpdateUilmResourceKeysForChangeAll(It.IsAny<List<BlocksLanguageKey>>()), Times.Never);
        }

        [Fact]
        public async Task H2_C1_C7_keys_the_repository_skipped_get_no_timeline_and_are_counted()
        {
            RepositorySkips("k2");
            Pages(new List<BlocksLanguageKey> { Key("k1"), Key("k2"), Key("k3") });

            var result = await _service.ChangeAll(TranslateAll());

            result.Should().Be(new TranslationRunResult(true, 1, 0, "en-US"));
            _savedTimelines.Select(t => t.EntityId).Should().Equal("k1", "k3");
            _logger.Entries.Should().Contain(e => e.Level == LogLevel.Information && e.Message.Contains("2 keys written") && e.Message.Contains("1 keys skipped"));
        }

        [Fact]
        public async Task C8_when_every_key_is_skipped_no_timeline_is_written_and_the_job_still_succeeds()
        {
            RepositorySkips("k1", "k2");
            Pages(new List<BlocksLanguageKey> { Key("k1"), Key("k2") });

            var result = await _service.ChangeAll(TranslateAll());

            result.Should().Be(new TranslationRunResult(true, 2, 0, "en-US"));
            _timelines.Verify(t => t.BulkSaveKeyTimelinesAsync(It.IsAny<List<KeyTimeline>>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task H4_Translate_All_sums_the_skipped_keys_over_its_pages()
        {
            RepositorySkips("a2", "b1");
            var first = Enumerable.Range(0, KeyManagementService.ChangeAllPageSize).Select(i => Key("a" + i)).ToList();
            Pages(first, new List<BlocksLanguageKey> { Key("b1"), Key("b2") });

            var result = await _service.ChangeAll(TranslateAll());

            result.SkippedCount.Should().Be(2);
            _writes.Should().HaveCount(2);
        }

        [Fact]
        public async Task H2_bulk_translate_timelines_keep_the_bulk_log_source_and_operation_id()
        {
            StoredKeys(Key("k1"), Key("k2"));
            RepositorySkips("k1");

            var result = await TranslateKeys("en-US", "k1", "k2");

            result.Should().Be(new TranslationRunResult(true, 1, 0, "en-US"));
            _savedTimelines.Should().ContainSingle().Which.Should().Match<KeyTimeline>(t =>
                t.EntityId == "k2" && t.LogFrom == LogFromConstants.BulkTranslateKey && t.OperationId == "op-bulk");
        }

        [Fact]
        public async Task C6_a_key_without_a_read_snapshot_is_not_written_and_counts_as_skipped()
        {
            var withOriginal = Key("k1");
            var withoutOriginal = Key("k2");
            var originals = new Dictionary<string, BlocksLanguageKey> { ["k1"] = Key("k1") };

            var skipped = await _service.UpdateResourceKey(new List<BlocksLanguageKey> { withOriginal, withoutOriginal }, TranslateAll(), originals);

            skipped.Should().Be(1);
            _writes.Should().ContainSingle().Which.Select(w => w.Key.ItemId).Should().Equal("k1");
            _savedTimelines.Select(t => t.EntityId).Should().Equal("k1");
            _logger.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("k2") && !e.Message.Contains("Secret_Key"));
        }

        [Fact]
        public async Task C12_a_key_whose_only_change_is_an_emptied_reserved_keyword_is_written_under_the_guard()
        {
            Pages(new List<BlocksLanguageKey> { Key("k1", english: "KEY_MISSING", german: "x", french: "y") });

            var result = await _service.ChangeAll(TranslateAll());

            result.Succeeded.Should().BeTrue();
            _assistant.Verify(a => a.SuggestTranslation(It.IsAny<SuggestLanguageRequest>()), Times.Never);
            var write = _writes.Should().ContainSingle().Subject.Should().ContainSingle().Subject;
            write.ReadLastUpdateDate.Should().Be(_readTime);
            write.Key.Resources.Should().OnlyContain(r => r.Value == "");
            _savedTimelines.Should().ContainSingle().Which.CurrentData!.LastUpdateDate.Should().Be(TranslatedKeyWriteMock.WriteTime);
        }

        [Fact]
        public async Task C11_C12_an_emptied_reserved_keyword_removes_the_violations_of_the_cultures_it_emptied_only()
        {
            var english = Violation("en-US", "g-en");
            var german = Violation("de-DE", "g-de");
            var french = Violation("fr-FR", "g-fr");
            Pages(new List<BlocksLanguageKey> { Key("k1", english: "KEY_MISSING", german: "x", french: "", violations: new List<KeyGlossaryViolation> { english, german, french }) });

            await _service.ChangeAll(TranslateAll());

            var write = _writes.Should().ContainSingle().Subject.Should().ContainSingle().Subject;
            write.Key.Resources.Should().OnlyContain(r => r.Value == "");
            write.ViolationCultures.Should().BeEquivalentTo("en-US", "de-DE");
            // No in-memory violations for the emptied cultures, so the guarded write removes their stored ones.
            write.Key.GlossaryViolations.Should().ContainSingle().Which.Should().BeSameAs(french);
        }

        [Fact]
        public async Task H13_a_culture_without_a_configured_language_name_counts_the_key_as_not_translated()
        {
            var languages = Languages();
            languages.Add(new Language { LanguageCode = "it-IT", LanguageName = "" });
            _languages.Setup(l => l.GetLanguagesAsync()).ReturnsAsync(languages);
            var italian = Violation("it-IT", "g-it");
            Pages(new List<BlocksLanguageKey> { Key("k1", english: "Save", violations: new List<KeyGlossaryViolation> { italian }) });

            var result = await _service.ChangeAll(TranslateAll());

            result.Should().Be(new TranslationRunResult(true, 0, 1, "en-US"));
            _aiRequests.Select(r => r.DestinationLanguageCode).Should().BeEquivalentTo("de-DE", "fr-FR");
            var write = _writes.Single().Single();
            write.Key.Resources.Should().NotContain(r => r.Culture == "it-IT");
            write.Key.GlossaryViolations.Should().ContainSingle().Which.Should().BeSameAs(italian);
            write.ViolationCultures.Should().BeEmpty();
        }

        // ---- H13, C16, C17, Example 8: answers not sent or empty ----

        [Fact]
        public async Task H13_C16_Example8_a_not_sent_answer_leaves_its_culture_as_read_while_the_other_is_written()
        {
            Pages(new List<BlocksLanguageKey> { Key("k4", english: "Close") });
            _answers["de-DE"] = new SuggestionResult { Content = "Schließen" };
            _answers["fr-FR"] = new SuggestionResult { NotSent = true, Content = null };

            var result = await _service.ChangeAll(TranslateAll());

            result.Should().Be(new TranslationRunResult(true, 0, 1, "en-US"));
            var written = _writes.Single().Single().Key;
            Value(written, "de-DE").Should().Be("Schließen");
            Value(written, "fr-FR").Should().Be("");
        }

        public static IEnumerable<object?[]> UnusableAnswers()
        {
            yield return new object?[] { "not sent", new SuggestionResult { NotSent = true } };
            yield return new object?[] { "not sent with text", new SuggestionResult { NotSent = true, Content = "Fermer?" } };
            yield return new object?[] { "null", null };
            yield return new object?[] { "null content", new SuggestionResult { Content = null } };
            yield return new object?[] { "whitespace", new SuggestionResult { Content = "  " } };
        }

        [Theory]
        [MemberData(nameof(UnusableAnswers))]
        public async Task C16_an_unusable_answer_keeps_an_existing_value_and_its_violations(string scenario, SuggestionResult? answer)
        {
            _terminology.SetupGet(t => t.IsEnforcementEnabled).Returns(true);
            var frenchViolation = Violation("fr-FR", "g1");
            var key = Key("k1", english: "Close", german: "Zu", french: "Fermer", violations: new List<KeyGlossaryViolation> { frenchViolation });
            StoredKeys(key);
            _answers["de-DE"] = new SuggestionResult { Content = "Schließen", Validated = true };
            _answers["fr-FR"] = answer;

            var result = await TranslateKey("k1");

            result.NotTranslatedCount.Should().Be(1, scenario);
            var write = _writes.Single().Single();
            Value(write.Key, "fr-FR").Should().Be("Fermer", scenario);
            Value(write.Key, "de-DE").Should().Be("Schließen");
            write.Key.GlossaryViolations.Should().ContainSingle().Which.Should().BeSameAs(frenchViolation);
            write.ViolationCultures.Should().Equal("de-DE");
        }

        [Fact]
        public async Task C17_a_key_with_no_culture_applied_is_neither_written_nor_given_a_timeline()
        {
            Pages(new List<BlocksLanguageKey> { Key("k4", english: "Close"), Key("k5", english: "Open") });
            _answers["de-DE"] = new SuggestionResult { NotSent = true };
            _answers["fr-FR"] = new SuggestionResult { Content = "" };

            var result = await _service.ChangeAll(TranslateAll());

            result.Should().Be(new TranslationRunResult(true, 0, 2, "en-US"));
            _keyRepository.Verify(r => r.UpdateTranslatedKeysAsync(It.IsAny<IReadOnlyList<TranslatedKeyWrite>>()), Times.Never);
            _timelines.Verify(t => t.BulkSaveKeyTimelinesAsync(It.IsAny<List<KeyTimeline>>(), It.IsAny<string>()), Times.Never);
        }

        // ---- H8, H9, C9, C10, C11, Example 6: violations ----

        private BlocksLanguageKey KeyWithOldGermanViolation(KeyGlossaryViolation oldGerman, KeyGlossaryViolation french)
        {
            var key = Key("k3", english: "Workspace", german: "Arbeitsplatz", french: "Espace", violations: new List<KeyGlossaryViolation> { oldGerman, french });
            StoredKeys(key);
            // German comes back unvalidated (legacy fallback) with new text; French unvalidated but unchanged.
            _answers["de-DE"] = new SuggestionResult { Content = "Arbeitsbereich", Validated = false };
            _answers["fr-FR"] = new SuggestionResult { Content = "Espace", Validated = false };
            return key;
        }

        [Fact]
        public async Task H8_Example6_an_unvalidated_answer_under_enforcement_gets_recomputed_violations_for_its_culture_only()
        {
            _terminology.SetupGet(t => t.IsEnforcementEnabled).Returns(true);
            var oldGerman = Violation("de-DE", "g-old");
            var french = Violation("fr-FR", "g-fr");
            KeyWithOldGermanViolation(oldGerman, french);
            var recomputedGerman = Violation("de-DE", "g-new");
            IReadOnlyList<BlocksLanguageKey>? recomputedKeys = null;
            _terminology.Setup(t => t.ComputeKeyViolationsAsync(It.IsAny<IReadOnlyList<BlocksLanguageKey>>()))
                .Callback<IReadOnlyList<BlocksLanguageKey>>(keys => recomputedKeys = keys.ToList())
                .ReturnsAsync(new List<List<KeyGlossaryViolation>?> { new() { recomputedGerman, Violation("fr-FR", "g-recomputed-fr") } });

            var result = await TranslateKey("k3");

            result.Succeeded.Should().BeTrue();
            recomputedKeys.Should().ContainSingle().Which.Resources.Single(r => r.Culture == "de-DE").Value.Should().Be("Arbeitsbereich");
            var write = _writes.Single().Single();
            write.ViolationCultures.Should().Equal("de-DE");
            write.Key.GlossaryViolations.Should().BeEquivalentTo(new[] { french, recomputedGerman });
        }

        [Fact]
        public async Task C9_when_the_recompute_fails_the_cultures_applied_without_validation_lose_their_violations()
        {
            _terminology.SetupGet(t => t.IsEnforcementEnabled).Returns(true);
            var french = Violation("fr-FR", "g-fr");
            KeyWithOldGermanViolation(Violation("de-DE", "g-old"), french);
            _terminology.Setup(t => t.ComputeKeyViolationsAsync(It.IsAny<IReadOnlyList<BlocksLanguageKey>>()))
                .ReturnsAsync(new List<List<KeyGlossaryViolation>?> { null });

            await TranslateKey("k3");

            var write = _writes.Single().Single();
            write.ViolationCultures.Should().Equal("de-DE");
            write.Key.GlossaryViolations.Should().ContainSingle().Which.Should().BeSameAs(french);
            _logger.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("k3") && !e.Message.Contains("Arbeits"));
        }

        [Fact]
        public async Task C9_a_recompute_that_throws_also_removes_those_cultures_violations()
        {
            _terminology.SetupGet(t => t.IsEnforcementEnabled).Returns(true);
            var french = Violation("fr-FR", "g-fr");
            KeyWithOldGermanViolation(Violation("de-DE", "g-old"), french);
            _terminology.Setup(t => t.ComputeKeyViolationsAsync(It.IsAny<IReadOnlyList<BlocksLanguageKey>>()))
                .ThrowsAsync(new InvalidOperationException("matcher down"));

            var result = await TranslateKey("k3");

            result.Succeeded.Should().BeTrue();
            _writes.Single().Single().Key.GlossaryViolations.Should().ContainSingle().Which.Should().BeSameAs(french);
        }

        [Fact]
        public async Task H9_a_validated_answer_replaces_its_cultures_violations_with_the_answers_without_a_recompute()
        {
            _terminology.SetupGet(t => t.IsEnforcementEnabled).Returns(true);
            var french = Violation("fr-FR", "g-fr");
            StoredKeys(Key("k3", english: "Workspace", german: "Arbeitsplatz", french: "Espace",
                violations: new List<KeyGlossaryViolation> { Violation("de-DE", "g-old"), french }));
            _answers["de-DE"] = new SuggestionResult
            {
                Content = "Arbeitsbereich",
                Validated = true,
                GlossaryViolations = new List<GlossaryViolationDto> { new() { GlossaryId = "g-answer", Term = "Workspace", Kind = GlossaryViolationKinds.MissingTranslation } }
            };
            _answers["fr-FR"] = new SuggestionResult { NotSent = true };

            await TranslateKey("k3");

            var write = _writes.Single().Single();
            write.ViolationCultures.Should().Equal("de-DE");
            write.Key.GlossaryViolations.Should().HaveCount(2);
            write.Key.GlossaryViolations.Should().Contain(french);
            write.Key.GlossaryViolations.Should().Contain(v => v.Culture == "de-DE" && v.GlossaryId == "g-answer");
            _terminology.Verify(t => t.ComputeKeyViolationsAsync(It.IsAny<IReadOnlyList<BlocksLanguageKey>>()), Times.Never);
        }

        [Fact]
        public async Task C10_with_enforcement_off_no_violation_is_changed()
        {
            _terminology.SetupGet(t => t.IsEnforcementEnabled).Returns(false);
            var oldGerman = Violation("de-DE", "g-old");
            var french = Violation("fr-FR", "g-fr");
            KeyWithOldGermanViolation(oldGerman, french);

            await TranslateKey("k3");

            var write = _writes.Single().Single();
            write.ViolationCultures.Should().BeEmpty();
            write.Key.GlossaryViolations.Should().Equal(oldGerman, french);
            Value(write.Key, "de-DE").Should().Be("Arbeitsbereich");
            _terminology.Verify(t => t.ComputeKeyViolationsAsync(It.IsAny<IReadOnlyList<BlocksLanguageKey>>()), Times.Never);
        }

        [Fact]
        public async Task H8_the_recompute_runs_once_per_call_for_every_key_answered_without_validation()
        {
            _terminology.SetupGet(t => t.IsEnforcementEnabled).Returns(true);
            StoredKeys(Key("k1"), Key("k2"), Key("k3"));
            _answers["de-DE"] = new SuggestionResult { Content = "Neu", Validated = false };
            _answers["fr-FR"] = new SuggestionResult { Content = "Nouveau", Validated = true };
            _terminology.Setup(t => t.ComputeKeyViolationsAsync(It.IsAny<IReadOnlyList<BlocksLanguageKey>>()))
                .ReturnsAsync((IReadOnlyList<BlocksLanguageKey> keys) => keys.Select(_ => (List<KeyGlossaryViolation>?)new List<KeyGlossaryViolation>()).ToList());

            await TranslateKeys("en-US", "k1", "k2", "k3");

            _terminology.Verify(t => t.ComputeKeyViolationsAsync(It.Is<IReadOnlyList<BlocksLanguageKey>>(keys => keys.Count == 3)), Times.Once);
            _writes.Single().Should().OnlyContain(w => w.ViolationCultures.OrderBy(c => c).SequenceEqual(new[] { "de-DE", "fr-FR" }));
        }

        // ---- H10, C14: skipped and not-translated totals of a split bulk translate ----

        private static TranslateBlocksLanguageKeysEvent Batch(int index) => new()
        {
            MessageCoRelationId = "cor",
            DefaultLanguage = "en-US",
            KeyIds = new List<string> { "first-" + index },
            OperationId = "op-1",
            BatchCount = 3,
            BatchIndex = index
        };

        [Fact]
        public async Task H10_each_batch_records_its_counts_and_the_completing_delivery_reports_the_totals()
        {
            _keyRepository.Setup(r => r.RecordBulkTranslateBatchAsync("op-1", "b2", true, 2, 1)).ReturnsAsync(new BulkTranslateProgress(3, 0, false, 3, 4));
            _keyRepository.Setup(r => r.TryCompleteBulkTranslateAsync("op-1", It.IsAny<string>())).ReturnsAsync(true);

            var result = await _service.CompleteTranslateBlocksLanguageKeysBatchAsync(Batch(2), new TranslationRunResult(true, 2, 1, "en-US"));

            result.Should().Be(new TranslationRunResult(true, 3, 4, "en-US"));
            _keyRepository.Verify(r => r.RecordBulkTranslateBatchAsync("op-1", "b2", true, 2, 1), Times.Once);
        }

        [Fact]
        public async Task H10_a_batch_before_the_last_records_its_counts_and_returns_null()
        {
            _keyRepository.Setup(r => r.RecordBulkTranslateBatchAsync("op-1", "b0", true, 5, 0)).ReturnsAsync(new BulkTranslateProgress(1, 0, false, 5, 0));

            (await _service.CompleteTranslateBlocksLanguageKeysBatchAsync(Batch(0), new TranslationRunResult(true, 5, 0, "en-US"))).Should().BeNull();
        }

        [Fact]
        public async Task C14_when_recording_fails_the_batch_reports_its_own_counts()
        {
            _keyRepository.Setup(r => r.RecordBulkTranslateBatchAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<int>(), It.IsAny<int>()))
                .ThrowsAsync(new TimeoutException("db down"));
            var own = new TranslationRunResult(true, 2, 1, "en-US");

            (await _service.CompleteTranslateBlocksLanguageKeysBatchAsync(Batch(1), own)).Should().Be(own);
        }

        [Fact]
        public async Task A_claim_that_fails_twice_reports_this_batchs_outcome_with_the_recorded_totals()
        {
            _keyRepository.Setup(r => r.RecordBulkTranslateBatchAsync("op-1", "b2", false, 1, 0)).ReturnsAsync(new BulkTranslateProgress(3, 1, false, 4, 2));
            _keyRepository.Setup(r => r.TryCompleteBulkTranslateAsync("op-1", It.IsAny<string>())).ThrowsAsync(new TimeoutException("down"));

            var result = await _service.CompleteTranslateBlocksLanguageKeysBatchAsync(Batch(2), new TranslationRunResult(false, 1, 0, "en-US"));

            result.Should().Be(new TranslationRunResult(false, 4, 2, "en-US"));
        }

        [Theory]
        [InlineData(1, false)]
        [InlineData(0, true)]
        public async Task An_unclaimed_completion_uses_the_claimed_success_rule_over_every_batch(int failedBatches, bool expected)
        {
            _keyRepository.Setup(r => r.RecordBulkTranslateBatchAsync("op-1", "b2", true, 1, 0)).ReturnsAsync(new BulkTranslateProgress(3, failedBatches, false, 4, 2));
            _keyRepository.Setup(r => r.TryCompleteBulkTranslateAsync("op-1", It.IsAny<string>())).ThrowsAsync(new TimeoutException("down"));

            var result = await _service.CompleteTranslateBlocksLanguageKeysBatchAsync(Batch(2), new TranslationRunResult(true, 1, 0, "en-US"));

            result.Should().Be(new TranslationRunResult(expected, 4, 2, "en-US"));
        }

        // ---- Publishing passes the counts on ----

        [Fact]
        public async Task H3_H4_H13_the_completion_notifications_carry_the_counts()
        {
            var notifications = new Mock<INotificationService>();
            var storageDriver = new Mock<IStorageDriverService>();
            var service = new KeyManagementService(_keyRepository.Object, _timelines.Object, new Mock<ILanguageFileGenerationHistoryRepository>().Object,
                new Mock<IValidator<KeyModel>>().Object, _logger, _languages.Object, new Mock<IModuleManagementService>().Object, new Mock<IMessageClient>().Object,
                _assistant.Object, storageDriver.Object, new StorageHelper(new Mock<ILogger<StorageHelper>>().Object, storageDriver.Object), _serviceProvider.Object,
                notifications.Object, new Mock<IGlossaryRepository>().Object);

            await service.PublishTranslateAllNotification(true, "cor-1", 2, 1);
            await service.PublishTranslateBlocksLanguageKeyNotification(true, "cor-2", 3, 4);

            notifications.Verify(n => n.NotifyTranslateAllEvent(true, "cor-1", 2, 1), Times.Once);
            notifications.Verify(n => n.NotifyTranslateBlocksLanguageKeyEvent(true, "cor-2", 3, 4), Times.Once);
        }
    }
}
