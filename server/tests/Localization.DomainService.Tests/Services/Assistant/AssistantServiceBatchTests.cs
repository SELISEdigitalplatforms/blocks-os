using System.Net;
using FluentAssertions;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Tests.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using Newtonsoft.Json.Linq;
using Xunit;
using static Localization.DomainService.Tests.Services.Assistant.BatchTranslationFakes;
using GlossaryModel = Localization.DomainService.Services.Glossary;

namespace Localization.DomainService.Tests.Services.Assistant
{
    /// <summary>
    /// #347: batched translation in <see cref="AssistantService.SuggestTranslations"/>: grouping and splitting, the batch
    /// prompt, index mapping, per-item checks, the correction batch, the shared budget, fallbacks to the single path and
    /// failures without fallback, concurrency and logging. Every model call goes to <see cref="FakeModelClient"/>.
    /// </summary>
    public class AssistantServiceBatchTests
    {
        private readonly ListLogger<AssistantService> _logger = new();
        private readonly Mock<IGlossaryRepository> _repository = new();
        private readonly ManualTimeProvider _clock = new();
        private readonly FakeModelClient _model = new();

        public AssistantServiceBatchTests()
        {
            TestBlocksContext.Set(Tenant);
            _repository.Setup(r => r.GetGlobalAsync(It.IsAny<string>())).ReturnsAsync(new List<GlossaryModel>());
            _repository.Setup(r => r.GetByModuleIdAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync(new List<GlossaryModel>());
            _repository.Setup(r => r.GetByIdsAsync(It.IsAny<List<string>>())).ReturnsAsync(new List<GlossaryModel>());
        }

        private BatchTestService Service(IGlossaryMatcherCache? cache = null, IConfiguration? configuration = null, IAssistantConcurrencyGate? gate = null) =>
            new(_logger, configuration ?? Config(), _repository.Object, cache ?? Cache(), _clock, gate, _model);

        private static List<SuggestLanguageRequest> Queries(int count, string language = Second, string? module = "m1", Func<int, string>? text = null) =>
            Enumerable.Range(1, count).Select(i => Query(text?.Invoke(i) ?? $"Key {i}", language, module)).ToList();

        private static ModelCompletion Failed(ModelFailure failure, HttpStatusCode? status = null, string? code = null, bool throttled = false, TimeSpan? retryAfter = null) =>
            new() { Failure = failure, StatusCode = status, ErrorCode = code, Throttled = throttled, RetryAfter = retryAfter };

        private static ModelCompletion Json(string text, string finish = "stop") => FakeModelClient.Text(text, finish);

        private static string AnswerFor(ModelCall call, Func<int, string, object?> text) =>
            Answer(call.Sources.Select((source, index) => (index + 1, text(index + 1, source))));

        // ---------------------------------------------------------------- H1, H3, H4, C3, P1: batches

        [Fact]
        public async Task H1_Ex1_45_items_of_one_language_and_module_take_three_batch_calls_and_no_single_call()
        {
            var queries = Queries(45);

            var result = await Service().SuggestTranslations(queries);

            _model.BatchCalls.Select(c => c.Sources.Count).Should().Equal(20, 20, 5);
            _model.SingleCalls.Should().BeEmpty();
            result.Results.Should().HaveCount(45);
            result.Results.Select(r => r.Content).Should().Equal(queries.Select(q => "T " + q.SourceText));
            result.Results.Should().OnlyContain(r => r.Validated && !r.NotSent);
            result.Stats.Batches.Should().Be(3);
            result.Stats.BatchCalls.Should().Be(3);
            result.Stats.SinglePathItems.Should().BeEmpty();
        }

        [Fact]
        public async Task P1_1000_keys_with_3_missing_languages_in_2_modules_take_150_calls_instead_of_3000()
        {
            var queries = new List<SuggestLanguageRequest>();
            foreach (var language in new[] { Second, Third, "l4" })
                foreach (var module in new[] { "m1", "m2" })
                    queries.AddRange(Queries(500, language, module, i => $"{module} text {i}"));

            var result = await Service().SuggestTranslations(queries);

            _model.Calls.Should().HaveCount(150, "2 modules x 3 languages x ceil(500 / 20)");
            _model.SingleCalls.Should().BeEmpty();
            result.Results.Should().OnlyContain(r => r.Content != null && r.Content.StartsWith("T ", StringComparison.Ordinal));
        }

        [Fact]
        public void H3_the_batch_size_and_character_guard_come_from_one_read_point()
        {
            var items = Enumerable.Range(0, 10).Select(i => Item(i, Query(new string('a', 100)))).ToList();

            AssistantService.PlanBatches(items, keysPerAiCall: 4).Select(b => b.Count).Should().Equal(4, 4, 2);
            AssistantService.PlanBatches(items, maxSourceCharacters: 350).Select(b => b.Count).Should().Equal(3, 3, 3, 1);
            AssistantService.PlanBatches(items).Select(b => b.Count).Should().Equal(10);
            TranslationBatching.KeysPerAiCall.Should().Be(20);
            TranslationBatching.MaxSourceCharactersPerCall.Should().Be(6000);
        }

        private static AssistantService.BatchItem Item(int index, SuggestLanguageRequest query, BatchItemTerms? terms = null) =>
            new(index, query, terms ?? TranslationBatchPromptBuilder.Prepare(query, Array.Empty<GlossaryMatch>()));

        [Fact]
        public async Task H4_items_are_grouped_by_language_and_module_and_never_mixed()
        {
            var queries = new List<SuggestLanguageRequest>
            {
                Query("a1", Second, "m1", moduleDescription: "Billing screens"),
                Query("b1", Third, "m1", moduleDescription: "Billing screens"),
                Query("c1", Second, "m2", moduleDescription: "Report screens"),
                Query("d1", Second, null),
                Query("a2", Second, "m1", moduleDescription: "Billing screens"),
                Query("d2", Second, " "),
                Query("b2", Third, "m1", moduleDescription: "Billing screens")
            };

            var result = await Service().SuggestTranslations(queries);

            var batches = _model.BatchCalls.Select(c => c.Sources).ToList();
            batches.Should().BeEquivalentTo(new[]
            {
                new List<string> { "a1", "a2" }, new List<string> { "b1", "b2" }, new List<string> { "c1" }, new List<string> { "d1", "d2" }
            }, o => o.WithStrictOrdering());
            _model.BatchCalls[0].User.Should().Contain(TerminologyPromptBuilder.ModuleContextLabel + "Billing screens").And.Contain("to Second language");
            _model.BatchCalls[1].User.Should().Contain("to Third language");
            _model.BatchCalls[3].User.Should().NotContain(TerminologyPromptBuilder.ModuleContextLabel, "module-less keys have no module line");
            result.Results.Select(r => r.Content).Should().Equal(queries.Select(q => "T " + q.SourceText));
        }

        [Fact]
        public async Task C3_Ex8_the_character_guard_splits_batches_and_a_long_key_goes_single()
        {
            var queries = new List<SuggestLanguageRequest>
            {
                Query(new string('a', 3000)), Query(new string('b', 2500)), Query(new string('c', 1000)), Query(new string('d', 7000))
            };

            var result = await Service().SuggestTranslations(queries);

            _model.BatchCalls.Select(c => c.Sources.Select(s => s.Length).ToList()).Should()
                .BeEquivalentTo(new[] { new List<int> { 3000, 2500 }, new List<int> { 1000 } }, o => o.WithStrictOrdering());
            _model.SingleCalls.Should().ContainSingle().Which.SingleSource.Should().HaveLength(7000);
            result.Stats.SinglePathItems.Should().Equal(new Dictionary<string, int> { [TranslationBatchReasons.LongSource] = 1 });
            result.Results[3].Content.Should().Be("S " + new string('d', 7000));
        }

        [Fact]
        public async Task A_blank_source_gets_an_empty_result_without_a_call()
        {
            var result = await Service().SuggestTranslations(new[] { Query("  "), Query("Save") });

            result.Results[0].Content.Should().BeNull();
            result.Results[0].NotSent.Should().BeFalse();
            _model.BatchCalls.Should().ContainSingle().Which.Sources.Should().Equal("Save");
        }

        // ---------------------------------------------------------------- C4, C5: shared-part limits

        [Fact]
        public async Task C4_more_than_50_shared_glossaries_split_the_batch_and_no_line_is_dropped()
        {
            var glossaries = Enumerable.Range(1, 60).Select(i => NewGlossary($"g{i:D3}", $"Term{i:D3}", GlossaryRule.Translate, $"V{i:D3}")).ToArray();
            var queries = Queries(20, text: i => $"Term{3 * i - 2:D3} Term{3 * i - 1:D3} Term{3 * i:D3}");
            _model.BatchTranslate = source => System.Text.RegularExpressions.Regex.Replace(source, "Term([0-9]{3})", "V$1");

            var result = await Service(Cache(glossaries)).SuggestTranslations(queries);

            var counts = _model.BatchCalls.Select(c => c.Sources.Count).ToList();
            counts.Should().Equal(16, 4);
            foreach (var call in _model.BatchCalls)
            {
                var ruleLines = call.User.Split('\n').Count(l => l.StartsWith("- Translate \"Term", StringComparison.Ordinal));
                ruleLines.Should().Be(call.Sources.Count * 3, "every matched glossary of the batch is in its shared part").And.BeLessThanOrEqualTo(50);
            }
            result.Results.Should().OnlyContain(r => r.Validated && r.GlossaryViolations.Count == 0);
            result.Stats.SinglePathItems.Should().BeEmpty();
            result.Stats.CorrectionBatches.Should().Be(0);
        }

        [Fact]
        public async Task C4_a_shared_part_over_8000_characters_splits_the_batch_and_keeps_every_line()
        {
            var definition = new string('d', 290);
            var glossaries = Enumerable.Range(1, 40).Select(i => NewGlossary($"g{i:D3}", $"Word{i:D3}", GlossaryRule.Keep, definition: definition + i)).ToArray();
            var queries = Queries(20, text: i => $"Word{2 * i - 1:D3} and Word{2 * i:D3}");

            await Service(Cache(glossaries)).SuggestTranslations(queries);

            _model.BatchCalls.Should().HaveCountGreaterThan(1);
            _model.BatchCalls.Sum(c => c.Sources.Count).Should().Be(20);
            foreach (var call in _model.BatchCalls)
            {
                var shared = call.User[..call.User.IndexOf("\nItem 1\n", StringComparison.Ordinal)];
                shared.Length.Should().BeLessThanOrEqualTo(TerminologyPromptBuilder.MaxPromptCharacters);
                call.User.Split('\n').Count(l => l.StartsWith("- Word", StringComparison.Ordinal)).Should().Be(call.Sources.Count * 2, "no meaning line is dropped");
            }
            _model.SingleCalls.Should().BeEmpty();
        }

        [Fact]
        public async Task C5_Ex10_an_item_whose_own_glossaries_exceed_50_takes_the_single_path_with_todays_prompt()
        {
            var glossaries = Enumerable.Range(1, 60).Select(i => NewGlossary($"g{i:D3}", $"Name{i:D3}", GlossaryRule.Keep)).ToArray();
            var big = Query(string.Join(" ", Enumerable.Range(1, 60).Select(i => $"Name{i:D3}")));
            var queries = new List<SuggestLanguageRequest> { Query("Plain one"), big, Query("Plain two") };

            var result = await Service(Cache(glossaries)).SuggestTranslations(queries);

            _model.BatchCalls.Should().ContainSingle().Which.Sources.Should().Equal("Plain one", "Plain two");
            var single = _model.SingleCalls.Should().ContainSingle().Subject;
            single.Schema.Should().BeNull();
            single.System.Should().Be(AiCompletionModel.SystemPrompt);
            var expected = TerminologyPromptBuilder.Build(big, Cache(glossaries).GetAsync(Tenant).Result.Match(big.SourceText, new MatchOptions
            {
                SourceCulture = big.CurrentLanguageCode, ModuleId = big.ModuleId, Mode = GlossaryScopeMode.Applicable, ApprovedOnly = true
            }));
            single.User.Should().Be(expected.Prompt, "the key gets exactly today's prompt, which keeps 50 glossaries");
            result.Stats.SinglePathItems.Should().Equal(new Dictionary<string, int> { [TranslationBatchReasons.SharedPart] = 1 });
        }

        // ---------------------------------------------------------------- H5, H6: prompt

        [Fact]
        public async Task H5_Ex9_key_scoped_terms_are_on_their_own_item_and_shared_terms_once()
        {
            var keepPortal = NewGlossary("key-g", "Portal", GlossaryRule.Keep, global: false);
            var website = NewGlossary("global-g", "Portal", GlossaryRule.Translate, "Website");
            var queries = new List<SuggestLanguageRequest>
            {
                Query("Portal home", glossaryIds: new List<string> { "key-g" }),
                Query("Open Portal"),
                Query("Close Portal")
            };
            _model.CorrectionTranslate = source => "C " + source.Replace("Portal", "Website", StringComparison.Ordinal);

            var result = await Service(Cache(keepPortal, website)).SuggestTranslations(queries);

            var first = _model.BatchCalls[0].User;
            first.Split('\n').Count(l => l == "- Translate \"Portal\" as \"Website\".").Should().Be(1, "a shared line appears once");
            var item1 = Block(first, 1);
            item1.Should().Contain(TranslationBatchPromptBuilder.ItemOnlyPrefix + "Keep \"Portal\" exactly as written");
            Block(first, 2).Should().NotContain("For this item only");
            Block(first, 3).Should().NotContain("For this item only");
            first.IndexOf("For this item only", StringComparison.Ordinal).Should().BeGreaterThan(first.IndexOf("Item 1", StringComparison.Ordinal));
            first.Should().Contain(TranslationBatchPromptBuilder.PrecedenceLine);

            result.Results[0].Content.Should().Be("T Portal home", "validated against its own Keep term");
            result.Results[0].GlossaryViolations.Should().BeEmpty();
            result.Results[0].AppliedTerms.Should().ContainSingle().Which.GlossaryId.Should().Be("key-g");
            result.Results[1].Content.Should().Be("C Open Website", "validated against the global term and corrected");
            result.Results[2].Content.Should().Be("C Close Website");
            _model.BatchCalls[1].Sources.Should().Equal("Open Portal", "Close Portal");
        }

        private static string Block(string user, int item)
        {
            var start = user.IndexOf($"\nItem {item}\n", StringComparison.Ordinal);
            var end = user.IndexOf($"\nItem {item + 1}\n", start + 1, StringComparison.Ordinal);
            return end < 0 ? user[start..] : user[start..end];
        }

        [Fact]
        public async Task H6_the_prompt_numbers_and_fences_each_item_and_sends_the_strict_schema_and_temperature()
        {
            var queries = new List<SuggestLanguageRequest>
            {
                Query("Hello ``` world", context: "Shown on the \"welcome\"\nbanner"),
                Query("{{count}} files"),
                Query("Plain")
            };

            await Service().SuggestTranslations(queries);

            var call = _model.BatchCalls.Single();
            call.Temperature.Should().Be(0.1);
            call.Schema!.Name.Should().Be("translations");
            JToken.DeepEquals(call.Schema.Schema, JObject.Parse(
                "{\"type\":\"object\",\"properties\":{\"items\":{\"type\":\"array\",\"items\":{\"type\":\"object\",\"properties\":{\"i\":{\"type\":\"integer\"},\"text\":{\"type\":\"string\"}},\"required\":[\"i\",\"text\"],\"additionalProperties\":false}}},\"required\":[\"items\"],\"additionalProperties\":false}"))
                .Should().BeTrue();
            call.System.Should().Be(TranslationBatchPromptBuilder.SystemPrompt).And.Contain(AiCompletionModel.PlaceholderSentence);
            call.User.Should().Contain("\nItem 1\n").And.Contain("\nItem 2\n").And.Contain("\nItem 3\n").And.NotContain("Item 4");
            Block(call.User, 1).Should().Contain(TerminologyPromptBuilder.KeyContextLabel + "Shown on the welcome banner")
                .And.Contain("````\nHello ``` world\n````", "a fence longer than any run in the text");
            Block(call.User, 2).Should().Contain("```\n{{count}} files\n```");
            call.Sources.Should().Equal("Hello ``` world", "{{count}} files", "Plain");
        }

        [Fact]
        public async Task C17_the_prompt_carries_item_numbers_never_ids_and_uses_the_current_tenants_matcher()
        {
            var tenants = new List<string>();
            var cache = new Mock<IGlossaryMatcherCache>();
            cache.Setup(c => c.GetAsync(It.IsAny<string>()))
                .Callback<string>(tenant => tenants.Add(tenant))
                .Returns((string _) => Cache().GetAsync(Tenant));
            var queries = Queries(3);
            queries[0].GlossaryIds = new List<string> { "glossary-db-id-123" };
            queries[0].ModuleId = "module-db-id-456";

            await Service(cache.Object).SuggestTranslations(queries);

            tenants.Should().NotBeEmpty().And.OnlyContain(t => t == Tenant);
            _model.Calls.Should().OnlyContain(c => !c.User.Contains("db-id", StringComparison.Ordinal));
        }

        // ---------------------------------------------------------------- C1, C2: routing

        [Fact]
        public async Task C1_with_enforcement_off_every_item_takes_todays_legacy_path()
        {
            var queries = Queries(45);

            var result = await Service(configuration: Config(enforcement: false)).SuggestTranslations(queries);

            _model.BatchCalls.Should().BeEmpty();
            _model.SingleCalls.Should().HaveCount(45).And.OnlyContain(c => c.Schema == null && c.User.StartsWith(AssistantService.LegacyInstruction, StringComparison.Ordinal));
            result.Results.Select(r => r.Content).Should().Equal(queries.Select(q => "S " + q.SourceText));
        }

        [Fact]
        public async Task Without_a_matcher_cache_every_item_takes_todays_path()
        {
            var service = new BatchTestService(_logger, Config(), _repository.Object, null, _clock, null, _model);

            await service.SuggestTranslations(Queries(3));

            _model.BatchCalls.Should().BeEmpty();
            _model.SingleCalls.Should().HaveCount(3);
        }

        [Fact]
        public async Task C2_an_item_whose_glossary_matching_fails_takes_the_single_path_and_the_rest_are_batched()
        {
            var calls = 0;
            var cache = new Mock<IGlossaryMatcherCache>();
            cache.Setup(c => c.GetAsync(It.IsAny<string>())).Returns((string tenant) =>
                Interlocked.Increment(ref calls) == 2 ? throw new InvalidOperationException("matcher down") : Cache().GetAsync(tenant));
            var queries = Queries(4);

            var result = await Service(cache.Object).SuggestTranslations(queries);

            _model.BatchCalls.Should().ContainSingle().Which.Sources.Should().Equal("Key 1", "Key 3", "Key 4");
            _model.SingleCalls.Should().ContainSingle().Which.SingleSource.Should().Be("Key 2");
            result.Results[1].Content.Should().Be("S Key 2");
            result.Stats.SinglePathItems.Should().Equal(new Dictionary<string, int> { [TranslationBatchReasons.MatchingFailed] = 1 });
            _logger.Entries.Should().NotContain(e => e.Message.Contains("matcher down", StringComparison.Ordinal) && e.Message.Contains("Key", StringComparison.Ordinal));
        }

        // ---------------------------------------------------------------- H7, C8: mapping

        [Fact]
        public async Task H7_C8_answers_in_any_order_land_on_the_item_their_index_names()
        {
            _model.BatchHandler = call => Task.FromResult(Json(Answer(call.Sources.Select((s, i) => (i + 1, (object?)("T " + s))).Reverse())));
            var queries = Queries(20);

            var result = await Service().SuggestTranslations(queries);

            result.Results.Select(r => r.Content).Should().Equal(queries.Select(q => "T " + q.SourceText));
            _model.SingleCalls.Should().BeEmpty();
        }

        [Fact]
        public async Task Extra_properties_in_the_answer_are_ignored()
        {
            _model.BatchHandler = call => Task.FromResult(Json("{\"note\":1,\"items\":[{\"i\":1,\"text\":\"T a\",\"lang\":\"x\"},{\"i\":2,\"text\":\"T b\"}]}"));

            var result = await Service().SuggestTranslations(new[] { Query("a"), Query("b") });

            result.Results.Select(r => r.Content).Should().Equal("T a", "T b");
        }

        [Fact]
        public async Task Strings_in_the_answer_are_kept_as_written()
        {
            _model.BatchHandler = call => Task.FromResult(Json(AnswerFor(call, (_, _) => "2026-01-02T03:04:05Z")));

            var result = await Service().SuggestTranslations(new[] { Query("Date") });

            result.Results[0].Content.Should().Be("2026-01-02T03:04:05Z");
        }

        // ---------------------------------------------------------------- H10, Ex3: partial fallback

        [Fact]
        public async Task H10_Ex3_a_missing_and_a_duplicated_index_and_a_dropped_placeholder_send_only_those_items_single()
        {
            var queries = Queries(20, text: i => i == 7 ? "Key 7 {{count}}" : $"Key {i}");
            _model.BatchHandler = call => Task.FromResult(Json(Answer(call.Sources.Select((s, i) => (i + 1, (object?)("T " + s)))
                .Where(e => e.Item1 != 13)
                .Append((12, (object?)"T other"))
                .Select(e => e.Item1 == 7 ? (7, (object?)"T Key 7") : e))));

            var result = await Service().SuggestTranslations(queries);

            _model.SingleCalls.Select(c => c.SingleSource).Should().BeEquivalentTo("Key 7 {{count}}", "Key 12", "Key 13");
            var batched = Enumerable.Range(0, 20).Except(new[] { 6, 11, 12 }).ToList();
            batched.Select(i => result.Results[i].Content).Should().Equal(batched.Select(i => "T " + queries[i].SourceText));
            result.Results[6].Content.Should().Be("S Key 7 {{count}}");
            result.Results[11].Content.Should().Be("S Key 12", "both answers for a duplicated index are discarded");
            result.Results[12].Content.Should().Be("S Key 13");
            result.Stats.SinglePathItems.Should().Equal(new Dictionary<string, int> { [TranslationBatchReasons.Index] = 2, [TranslationBatchReasons.Placeholders] = 1 });
            result.Stats.Events.Should().HaveCount(2).And.OnlyContain(e => !e.IsFailure && e.BatchSize == 20);
        }

        [Theory]
        [InlineData("\"\"")]
        [InlineData("\"   \"")]
        [InlineData("null")]
        [InlineData("42")]
        [InlineData("{\"x\":1}")]
        public async Task H10_an_empty_or_non_string_item_text_sends_that_item_single(string badText)
        {
            _model.BatchHandler = _ => Task.FromResult(Json($"{{\"items\":[{{\"i\":1,\"text\":\"T a\"}},{{\"i\":2,\"text\":{badText}}}]}}"));

            var result = await Service().SuggestTranslations(new[] { Query("a"), Query("b") });

            result.Results.Select(r => r.Content).Should().Equal("T a", "S b");
            result.Stats.SinglePathItems.Should().Equal(new Dictionary<string, int> { [TranslationBatchReasons.Empty] = 1 });
        }

        [Fact]
        public async Task Mixed_placeholders_are_checked_per_item()
        {
            var queries = new[] { Query("{{a}} and {{b}}"), Query("{{a}}"), Query("none") };
            _model.BatchHandler = call => Task.FromResult(Json(Answer(new (int, object?)[] { (1, "{{b}} und {{a}}"), (2, "{{b}}"), (3, "no {{x}}") })));

            var result = await Service().SuggestTranslations(queries);

            result.Results[0].Content.Should().Be("{{b}} und {{a}}", "the order may change");
            result.Results[1].Content.Should().Be("S {{a}}");
            result.Results[2].Content.Should().Be("S none");
            result.Stats.SinglePathItems[TranslationBatchReasons.Placeholders].Should().Be(2);
        }

        // ---------------------------------------------------------------- C6, C7, C18, Ex4, Ex5: whole-batch fallback

        public static IEnumerable<object[]> WholeBatchAnswers()
        {
            yield return new object[] { "shifted numbering", Answer(Enumerable.Range(2, 20).Select(i => (i, (object?)"T x"))), TranslationBatchReasons.IndexOutOfRange };
            yield return new object[] { "index zero", "{\"items\":[{\"i\":0,\"text\":\"T x\"}]}", TranslationBatchReasons.IndexOutOfRange };
            yield return new object[] { "huge index", "{\"items\":[{\"i\":99999999999999999999,\"text\":\"T x\"}]}", TranslationBatchReasons.IndexOutOfRange };
            yield return new object[] { "not json", "Here you go: T x", TranslationBatchReasons.BadJson };
            yield return new object[] { "truncated json", "{\"items\":[{\"i\":1,\"text\":\"T", TranslationBatchReasons.BadJson };
            yield return new object[] { "two json values", "{\"items\":[]} {\"items\":[]}", TranslationBatchReasons.BadJson };
            yield return new object[] { "items not an array", "{\"items\":{\"i\":1,\"text\":\"T x\"}}", TranslationBatchReasons.BadJson };
            yield return new object[] { "no items", "{\"translations\":[]}", TranslationBatchReasons.BadJson };
            yield return new object[] { "array root", "[{\"i\":1,\"text\":\"T x\"}]", TranslationBatchReasons.BadJson };
            yield return new object[] { "string index", "{\"items\":[{\"i\":\"1\",\"text\":\"T x\"}]}", TranslationBatchReasons.BadJson };
            yield return new object[] { "fractional index", "{\"items\":[{\"i\":1.5,\"text\":\"T x\"}]}", TranslationBatchReasons.BadJson };
            yield return new object[] { "missing index", "{\"items\":[{\"text\":\"T x\"}]}", TranslationBatchReasons.BadJson };
            yield return new object[] { "entry not an object", "{\"items\":[\"T x\"]}", TranslationBatchReasons.BadJson };
            yield return new object[] { "empty answer", "", TranslationBatchReasons.NoContent };
            yield return new object[] { "blank answer", "  ", TranslationBatchReasons.NoContent };
        }

        [Theory]
        [MemberData(nameof(WholeBatchAnswers))]
        public async Task C6_C18_Ex4_an_untrustworthy_answer_sends_every_item_single_and_saves_nothing_from_it(string _, string answer, string reason)
        {
            _model.BatchHandler = _ => Task.FromResult(Json(answer));
            var queries = Queries(20);

            var result = await Service().SuggestTranslations(queries);

            _model.SingleCalls.Should().HaveCount(20);
            result.Results.Select(r => r.Content).Should().Equal(queries.Select(q => "S " + q.SourceText));
            result.Stats.SinglePathItems.Should().Equal(new Dictionary<string, int> { [reason] = 20 });
            result.Stats.Events.Should().ContainSingle().Which.Should().Match<TranslationBatchEvent>(e =>
                e.Reason == reason && !e.IsFailure && e.QueryIndexes.Count == 20 && e.BatchSize == 20);
        }

        public static IEnumerable<object[]> WholeBatchCompletions()
        {
            yield return new object[] { "no content", new ModelCompletion { Text = null, FinishReason = "stop", StatusCode = HttpStatusCode.OK }, TranslationBatchReasons.NoContent };
            yield return new object[] { "200 content filter", new ModelCompletion { Failure = ModelFailure.ContentFiltered, FinishReason = "content_filter", StatusCode = HttpStatusCode.OK }, TranslationBatchReasons.ContentFilter };
            yield return new object[] { "400 content filter", Failed(ModelFailure.ContentFiltered, HttpStatusCode.BadRequest, "content_filter"), TranslationBatchReasons.ContentFilter };
            yield return new object[] { "cut off", Json(Answer(new (int, object?)[] { (1, "T x") }), "length"), TranslationBatchReasons.Length };
        }

        [Theory]
        [MemberData(nameof(WholeBatchCompletions))]
        public async Task C6_C7_a_filtered_cut_off_or_empty_answer_sends_every_item_single(string _, ModelCompletion completion, string reason)
        {
            _model.ThenBatch(completion);
            var queries = Queries(20);

            var result = await Service().SuggestTranslations(queries);

            _model.BatchCalls.Should().ContainSingle("not retried");
            _model.SingleCalls.Should().HaveCount(20);
            result.Results.Should().OnlyContain(r => r.Content != null && r.Content.StartsWith("S ", StringComparison.Ordinal));
            result.Stats.Events.Should().ContainSingle().Which.Reason.Should().Be(reason);
        }

        [Fact]
        public async Task C7_Ex5_a_400_content_filter_batch_runs_singles_where_a_filtered_key_is_not_retried()
        {
            _model.ThenBatch(Failed(ModelFailure.ContentFiltered, HttpStatusCode.BadRequest, "content_filter"));
            _model.SingleHandler = call => Task.FromResult(call.SingleSource == "Key 4"
                ? Failed(ModelFailure.ContentFiltered, HttpStatusCode.BadRequest, "content_filter")
                : FakeModelClient.Text("S " + call.SingleSource));
            var queries = Queries(20);

            var result = await Service().SuggestTranslations(queries);

            _model.SingleCalls.Should().HaveCount(20, "the filtered key is not retried");
            result.Results[3].Content.Should().BeNull();
            result.Results.Where((_, i) => i != 3).Should().OnlyContain(r => r.Content != null);
            result.Stats.Events.Should().ContainSingle().Which.ErrorCode.Should().Be("content_filter");
        }

        // ---------------------------------------------------------------- C9, C10, Ex6: failures without fallback

        public static IEnumerable<object[]> NonRetryableFailures()
        {
            yield return new object[] { "400 other code", Failed(ModelFailure.NonRetryable, HttpStatusCode.BadRequest, "invalid_request_error"), "invalid_request_error" };
            yield return new object[] { "400 without code", Failed(ModelFailure.NonRetryable, HttpStatusCode.BadRequest, "none"), "none" };
            yield return new object[] { "404", Failed(ModelFailure.NonRetryable, HttpStatusCode.NotFound, "DeploymentNotFound"), "DeploymentNotFound" };
            yield return new object[] { "configuration error", new ModelCompletion { Failure = ModelFailure.NonRetryable, Error = new ArgumentException("AzureAIEndpoint is not configured.") }, "none" };
        }

        [Theory]
        [MemberData(nameof(NonRetryableFailures))]
        public async Task C10_Ex6_a_non_retryable_failure_leaves_every_item_not_translated_with_no_single_call(string _, ModelCompletion completion, string code)
        {
            _model.ThenBatch(completion);

            var result = await Service().SuggestTranslations(Queries(20));

            _model.Calls.Should().ContainSingle();
            result.Results.Should().OnlyContain(r => r.Content == null && !r.NotSent);
            result.Stats.Events.Should().ContainSingle().Which.Should().Match<TranslationBatchEvent>(e =>
                e.IsFailure && e.Reason == TranslationBatchReasons.NonRetryable && e.ErrorCode == code && e.QueryIndexes.Count == 20);
        }

        [Fact]
        public async Task C10_Ex6_retries_used_up_leave_every_item_not_translated_with_no_single_call()
        {
            _model.BatchHandler = _ => Task.FromResult(Failed(ModelFailure.Retryable, HttpStatusCode.ServiceUnavailable));
            var service = Service();

            var result = await service.SuggestTranslations(Queries(20));

            _model.Calls.Should().HaveCount(4, "the first call and 3 retries, the cap of the batch budget");
            service.Delays.Should().Equal(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
            result.Results.Should().OnlyContain(r => r.Content == null);
            result.Stats.Events.Should().ContainSingle().Which.Should().Match<TranslationBatchEvent>(e => e.IsFailure && e.Reason == TranslationBatchReasons.Retries);
        }

        [Fact]
        public async Task A_429_notes_the_throttle_waits_its_retry_after_and_retries()
        {
            _model.ThenBatch(Failed(ModelFailure.Retryable, HttpStatusCode.TooManyRequests, throttled: true, retryAfter: TimeSpan.FromSeconds(12)));
            var service = Service();

            var result = await service.SuggestTranslations(Queries(2));

            service.Delays.Should().Equal(TimeSpan.FromSeconds(12));
            result.Results.Select(r => r.Content).Should().Equal("T Key 1", "T Key 2");
            _logger.Entries.Should().Contain(e => e.Message.Contains("throttled a batch call (429); Retry-After 12000 ms", StringComparison.Ordinal));
        }

        [Fact]
        public async Task A_429_pauses_batches_started_after_it()
        {
            _model.ThenBatch(Failed(ModelFailure.Retryable, HttpStatusCode.TooManyRequests, throttled: true, retryAfter: TimeSpan.FromSeconds(8)));
            var service = Service(configuration: Config(true, ("TranslationMaxConcurrency", "1")));

            await service.SuggestTranslations(Queries(25));

            service.Delays.Should().Equal(new[] { TimeSpan.FromSeconds(8) }, "the retry waits the Retry-After; the second batch starts after it, so the pause has passed");
            _model.BatchCalls.Should().HaveCount(3);
        }

        [Fact]
        public async Task C9_a_gate_failure_marks_every_item_not_sent_with_no_single_call()
        {
            var gate = new Mock<IAssistantConcurrencyGate>();
            gate.Setup(g => g.EnterAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("store down"));

            var result = await Service(gate: gate.Object).SuggestTranslations(Queries(20));

            _model.Calls.Should().BeEmpty();
            result.Results.Should().OnlyContain(r => r.NotSent && r.Content == null);
            result.Stats.Events.Should().ContainSingle().Which.Reason.Should().Be(TranslationBatchReasons.NoSlot);
        }

        [Fact]
        public async Task C9_no_gate_slot_within_the_wait_marks_every_item_not_sent_with_no_single_call()
        {
            var gate = new HoldingGate();
            var task = Service(gate: gate).SuggestTranslations(Queries(20));
            await WaitUntil(() => gate.Waiting > 0);

            _clock.Advance(AssistantService.DefaultGateWaitLimit);
            var result = await task.WaitAsync(TimeSpan.FromSeconds(30));

            _model.Calls.Should().BeEmpty();
            result.Results.Should().OnlyContain(r => r.NotSent && r.Content == null);
            result.Stats.Events.Should().ContainSingle().Which.Should().Match<TranslationBatchEvent>(e => e.IsFailure && e.Reason == TranslationBatchReasons.NoSlot);
        }

        /// <summary>A gate that never grants a slot; entries wait until cancelled.</summary>
        private sealed class HoldingGate : IAssistantConcurrencyGate
        {
            private int _waiting;
            public int Waiting => Volatile.Read(ref _waiting);

            public async ValueTask<IDisposable> EnterAsync(CancellationToken cancellationToken = default)
            {
                Interlocked.Increment(ref _waiting);
                await Task.Delay(Timeout.Infinite, cancellationToken);
                throw new InvalidOperationException("unreachable");
            }
        }

        private static async Task WaitUntil(Func<bool> condition)
        {
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("condition not met");
                await Task.Delay(10);
            }
        }

        // ---------------------------------------------------------------- C11, C12, P4, P5, Ex7: budget

        [Fact]
        public async Task C12_P4_a_batch_call_is_cancelled_at_the_attempt_limit_from_the_total_length_and_retried()
        {
            var tokens = new List<CancellationToken>();
            var started = new SemaphoreSlim(0);
            _model.ThenBatch(async call =>
            {
                tokens.Add(call.Token);
                started.Release();
                await Task.Delay(Timeout.Infinite, call.Token);
                throw new InvalidOperationException("unreachable");
            });
            var queries = Queries(5, text: i => new string('x', 500));
            var task = Service().SuggestTranslations(queries);
            (await started.WaitAsync(TimeSpan.FromSeconds(20))).Should().BeTrue();

            _clock.Advance(TimeSpan.FromSeconds(34));
            tokens[0].IsCancellationRequested.Should().BeFalse("10 s plus 25 s for 2,500 characters");
            _clock.Advance(TimeSpan.FromSeconds(1));
            var result = await task.WaitAsync(TimeSpan.FromSeconds(30));

            tokens[0].IsCancellationRequested.Should().BeTrue();
            _model.BatchCalls.Should().HaveCount(2, "the timed-out call is retried");
            result.Results.Should().OnlyContain(r => r.Content != null);
            _logger.Entries.Should().Contain(e => e.Message.Contains("got no answer within 35000 ms", StringComparison.Ordinal));
        }

        [Fact]
        public async Task C11_Ex7_with_one_call_left_the_correction_batch_still_runs()
        {
            var website = NewGlossary("g1", "Portal", GlossaryRule.Translate, "Website");
            _model.ThenBatch(Failed(ModelFailure.Retryable, HttpStatusCode.InternalServerError))
                .ThenBatch(Failed(ModelFailure.Retryable, HttpStatusCode.BadGateway));
            _model.CorrectionTranslate = source => "C " + source.Replace("Portal", "Website", StringComparison.Ordinal);
            var queries = Queries(20, text: i => i <= 3 ? $"Portal {i}" : $"Key {i}");

            var result = await Service(Cache(website)).SuggestTranslations(queries);

            _model.BatchCalls.Should().HaveCount(4);
            _model.BatchCalls[3].IsCorrection.Should().BeTrue();
            _model.BatchCalls[3].Sources.Should().Equal("Portal 1", "Portal 2", "Portal 3");
            result.Results.Take(3).Select(r => r.Content).Should().Equal("C Website 1", "C Website 2", "C Website 3");
            result.Results.Take(3).Should().OnlyContain(r => r.GlossaryViolations.Count == 0);
            result.Stats.CorrectionBatches.Should().Be(1);
            result.Stats.BatchCalls.Should().Be(4);
        }

        [Fact]
        public async Task C11_Ex7_with_no_call_left_the_items_keep_their_first_answer_with_violations()
        {
            var website = NewGlossary("g1", "Portal", GlossaryRule.Translate, "Website");
            for (var i = 0; i < 3; i++) _model.ThenBatch(Failed(ModelFailure.Retryable, HttpStatusCode.InternalServerError));
            var queries = Queries(20, text: i => i <= 3 ? $"Portal {i}" : $"Key {i}");

            var result = await Service(Cache(website)).SuggestTranslations(queries);

            _model.BatchCalls.Should().HaveCount(4).And.OnlyContain(c => !c.IsCorrection);
            result.Results.Take(3).Should().OnlyContain(r => r.Validated && r.Content!.StartsWith("T Portal", StringComparison.Ordinal)
                && r.GlossaryViolations.Count == 1 && r.GlossaryViolations[0].Kind == GlossaryViolationKinds.MissingTranslation);
            result.Results.Skip(3).Should().OnlyContain(r => r.GlossaryViolations.Count == 0);
            _model.SingleCalls.Should().BeEmpty("a correction problem never falls back");
            result.Stats.CorrectionBatches.Should().Be(0, "a correction with no call left is not sent and not counted");
        }

        [Fact]
        public async Task C11_P5_the_active_time_limit_of_the_batch_ends_its_retries_and_leaves_the_items_not_translated()
        {
            _model.BatchHandler = _ =>
            {
                _clock.Advance(TimeSpan.FromSeconds(14));
                return Task.FromResult(Failed(ModelFailure.Retryable, HttpStatusCode.InternalServerError));
            };

            var result = await Service().SuggestTranslations(Queries(3));

            _model.BatchCalls.Should().HaveCount(2, "14 s + 5 s + 14 s passes the 30 s limit");
            result.Results.Should().OnlyContain(r => r.Content == null && !r.NotSent);
            result.Stats.Events.Should().ContainSingle().Which.Reason.Should().Be(TranslationBatchReasons.Budget);
            _model.SingleCalls.Should().BeEmpty();
        }

        // ---------------------------------------------------------------- H8, H9: correction batch

        [Fact]
        public async Task H8_H9_one_correction_batch_for_the_violating_items_with_keep_terms_masked_per_item()
        {
            var keep = NewGlossary("keep", "Portal", GlossaryRule.Keep);
            var website = NewGlossary("web", "Dashboard", GlossaryRule.Translate, "Board");
            var queries = new List<SuggestLanguageRequest>
            {
                Query("Open the Portal"), Query("Plain"), Query("Open Dashboard"), Query("Fine Portal")
            };
            _model.BatchTranslate = source => source switch
            {
                "Open the Portal" => "Open the Gate",
                "Open Dashboard" => "Open Dashboard",
                _ => "T " + source
            };
            _model.CorrectionTranslate = source => source.Replace("Dashboard", "Board", StringComparison.Ordinal);

            var result = await Service(Cache(keep, website)).SuggestTranslations(queries);

            _model.BatchCalls.Should().HaveCount(2);
            var correction = _model.BatchCalls[1];
            correction.IsCorrection.Should().BeTrue();
            correction.Sources.Should().HaveCount(2, "never larger than the original, only the violating items");
            correction.Sources[0].Should().Be("Open the {{" + KeepTermEnforcer.TokenName + "1}}", "the missing Keep term is masked");
            correction.Sources[1].Should().Be("Open Dashboard");
            correction.User.Should().Contain(KeepTermEnforcer.PlaceholderLine);
            Block(correction.User, 2).Should().Contain("- Use \"Board\" for \"Dashboard\".");
            result.Results[0].Content.Should().Be("Open the Portal", "the placeholder is restored to the stored spelling");
            result.Results[0].GlossaryViolations.Should().BeEmpty();
            result.Results[2].Content.Should().Be("Open Board");
            result.Results[1].Content.Should().Be("T Plain");
            result.Results[3].Content.Should().Be("T Fine Portal");
            result.Stats.CorrectionBatches.Should().Be(1);
        }

        [Fact]
        public async Task H9_a_correction_that_does_not_fix_an_item_records_the_remaining_violations()
        {
            var website = NewGlossary("web", "Dashboard", GlossaryRule.Translate, "Board");
            _model.CorrectionTranslate = source => "still " + source;

            var result = await Service(Cache(website)).SuggestTranslations(new[] { Query("Dashboard") });

            result.Results[0].Content.Should().Be("still Dashboard");
            result.Results[0].Validated.Should().BeTrue();
            result.Results[0].GlossaryViolations.Should().ContainSingle().Which.Kind.Should().Be(GlossaryViolationKinds.MissingTranslation);
            _model.BatchCalls.Should().HaveCount(2, "at most one correction per item");
        }

        public static IEnumerable<object[]> BadCorrections()
        {
            yield return new object[] { "bad json", Json("nope") };
            yield return new object[] { "filtered", Failed(ModelFailure.ContentFiltered, HttpStatusCode.BadRequest, "content_filter") };
            yield return new object[] { "failed", Failed(ModelFailure.NonRetryable, HttpStatusCode.BadRequest, "x") };
            yield return new object[] { "out of range", Json("{\"items\":[{\"i\":5,\"text\":\"Board\"}]}") };
            yield return new object[] { "placeholder dropped", Json("{\"items\":[{\"i\":1,\"text\":\"Board\"}]}") };
            yield return new object[] { "no content", new ModelCompletion { StatusCode = HttpStatusCode.OK } };
        }

        [Theory]
        [MemberData(nameof(BadCorrections))]
        public async Task H9_C11_a_bad_correction_answer_keeps_the_first_answer_with_its_violations_and_never_falls_back(string _, ModelCompletion correction)
        {
            var website = NewGlossary("web", "Dashboard", GlossaryRule.Translate, "Board");
            _model.ThenBatch(call => Task.FromResult(_model.EchoBatch(call))).ThenBatch(correction);

            var result = await Service(Cache(website)).SuggestTranslations(new[] { Query("{{n}} Dashboard") });

            result.Results[0].Content.Should().Be("T {{n}} Dashboard");
            result.Results[0].GlossaryViolations.Should().ContainSingle();
            _model.SingleCalls.Should().BeEmpty();
        }

        // ---------------------------------------------------------------- C13: concurrency

        [Fact]
        public async Task C13_concurrent_batches_with_fallbacks_finish_without_deadlock_within_the_limits()
        {
            var configuration = Config(true, ("TranslationMaxConcurrency", "2"));
            var gate = new SemaphoreAssistantConcurrencyGate(2);
            _model.Pause = TimeSpan.FromMilliseconds(2);
            _model.BatchHandler = _ => Task.FromResult(Json("not json"));
            var queries = Queries(160);

            var result = await Service(configuration: configuration, gate: gate).SuggestTranslations(queries).WaitAsync(TimeSpan.FromSeconds(60));

            _model.BatchCalls.Should().HaveCount(8);
            _model.SingleCalls.Should().HaveCount(160);
            _model.MaxInFlight.Should().BeLessThanOrEqualTo(2);
            result.Results.Should().OnlyContain(r => r.Content != null && r.Content.StartsWith("S ", StringComparison.Ordinal));
        }

        // ---------------------------------------------------------------- H13, C15: single path unchanged

        [Fact]
        public async Task H13_C15_the_single_suggestion_sends_todays_messages_without_a_schema()
        {
            var service = Service();

            var result = await service.SuggestTranslation(Query("Save"));

            result.Content.Should().Be("S Save");
            var call = _model.Calls.Single();
            call.Schema.Should().BeNull();
            call.Messages.Select(m => m.Role).Should().Equal("system", "user");
            call.System.Should().Be(new AiCompletionModel().ConstructCommand("x", 0.1).messages[0].content);
        }

        [Fact]
        public async Task C15_a_content_filtered_single_call_is_not_retried()
        {
            _model.SingleHandler = _ => Task.FromResult(Failed(ModelFailure.ContentFiltered, HttpStatusCode.BadRequest, "content_filter"));

            var result = await Service().SuggestTranslation(Query("Save"));

            result.Content.Should().BeNull();
            _model.Calls.Should().ContainSingle();
            _logger.Entries.Should().Contain(e => e.Message == "AiCompletion: Azure OpenAI answered BadRequest (content_filter); not retried");
        }

        [Fact]
        public void The_hosts_get_the_Azure_client_and_a_null_model_client_restores_it()
        {
            var service = Service();
            service.ModelClient.Should().BeSameAs(_model);

            service.ModelClient = null!;

            service.ModelClient.Should().BeOfType<AzureOpenAiTranslationModelClient>();
        }

        // ---------------------------------------------------------------- C16: logs

        [Fact]
        public async Task C16_batch_logs_carry_no_source_translation_context_or_glossary_content()
        {
            var website = NewGlossary("web", "Secretterm", GlossaryRule.Translate, "Hiddenvalue", definition: "Privatedefinition");
            var queries = new List<SuggestLanguageRequest>
            {
                Query("Confidential Secretterm", context: "Privatecontext"),
                Query("Sensitive text"),
                Query(new string('L', 6500))
            };
            _model.ThenBatch(Failed(ModelFailure.Retryable, HttpStatusCode.TooManyRequests, throttled: true))
                .ThenBatch(call => Task.FromResult(Json(AnswerFor(call, (i, s) => i == 2 ? "" : "Translatedsecret " + s))))
                .ThenBatch(Failed(ModelFailure.ContentFiltered, HttpStatusCode.BadRequest, "content_filter"));

            await Service(Cache(website)).SuggestTranslations(queries);

            var text = string.Join("\n", _logger.Entries.Select(e => e.Message));
            text.Should().NotContainAny("Confidential", "Sensitive", "Translatedsecret", "Privatecontext", "Secretterm", "Hiddenvalue", "Privatedefinition", "LLLL");
        }
    }
}
