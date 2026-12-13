using Blocks.Genesis;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Localization.DomainService.Services
{
    /// <summary>
    /// Batched background translation (Translate All and bulk translate with glossary enforcement on): up to
    /// <see cref="TranslationBatching.KeysPerAiCall"/> items of one target language and module per AI call, each answer
    /// still cleaned, placeholder-checked and glossary-validated on its own. A doubtful answer sends the affected items
    /// through <see cref="SuggestTranslation(SuggestLanguageRequest)"/>; a failed call leaves them not translated.
    /// </summary>
    public partial class AssistantService
    {
        public async Task<BatchSuggestionResult> SuggestTranslations(IReadOnlyList<SuggestLanguageRequest> queries)
        {
            ArgumentNullException.ThrowIfNull(queries);

            // One model for the whole run, chosen before any slot or budget (unless a job chose it); its single items share it.
            if (queries.Any(q => !string.IsNullOrWhiteSpace(q?.SourceText)) && await NewModelChoiceAsync() is { } choice)
                _modelChoice.Value = choice;

            var results = new SuggestionResult[queries.Count];
            var stats = new BatchSuggestionStats();

            if (!GlossaryEnforcement.IsEnabled(_configuration) || _matcherCache == null)
            {
                // Batching needs the terminology pipeline; without it every item takes today's path.
                var answers = await Task.WhenAll(queries.Select(query => SuggestTranslation(query)));
                return new BatchSuggestionResult { Results = answers, Stats = stats };
            }

            var (batchable, singles) = await SelectBatchableAsync(queries, results, stats);
            var batches = PlanBatches(batchable);

            // Started together, as the one-at-a-time path starts all its suggestions; the gates cap what runs at once.
            var singleRuns = Task.WhenAll(singles.Select(async index => results[index] = await SuggestTranslation(queries[index])).ToList());
            var batchRuns = Task.WhenAll(batches.Select(batch => RunBatchAsync(batch, results)).ToList());
            await singleRuns;
            foreach (var batchStats in await batchRuns)
                stats.Add(batchStats);

            return new BatchSuggestionResult { Results = results, Stats = stats };
        }

        /// <summary>One batchable query: its position in the input and its glossary lines.</summary>
        internal sealed record BatchItem(int Index, SuggestLanguageRequest Query, BatchItemTerms Terms);

        /// <summary>
        /// Splits the queries into batchable items and single-path items (by reason): a blank source gets an empty
        /// result with no call; a source over <see cref="TranslationBatching.MaxSourceCharactersPerCall"/>, a failed
        /// glossary match, or an item whose own shared part does not fit goes one at a time.
        /// </summary>
        private async Task<(List<BatchItem> Batchable, List<int> Singles)> SelectBatchableAsync(IReadOnlyList<SuggestLanguageRequest> queries,
            SuggestionResult[] results, BatchSuggestionStats stats)
        {
            var batchable = new List<BatchItem>();
            var singles = new List<int>();
            var tenantId = BlocksContext.GetContext()?.TenantId ?? "";
            for (var index = 0; index < queries.Count; index++)
            {
                var query = queries[index];
                if (string.IsNullOrWhiteSpace(query.SourceText))
                {
                    results[index] = new SuggestionResult();
                    continue;
                }
                if (query.SourceText.Length > TranslationBatching.MaxSourceCharactersPerCall)
                {
                    singles.Add(index);
                    stats.AddSinglePath(TranslationBatchReasons.LongSource);
                    continue;
                }

                var (terms, failure) = await PrepareTermsAsync(query, tenantId);
                if (failure != null)
                {
                    // Logged after the catch with the exception type only: the log carries no source text or glossary content.
                    _logger.LogWarning("SuggestTranslations: glossary matching failed ({ExceptionType}); the item takes the single path", failure);
                    singles.Add(index);
                    stats.AddSinglePath(TranslationBatchReasons.MatchingFailed);
                    continue;
                }

                if (!SharedPartFits(query, new[] { terms! }))
                {
                    singles.Add(index);
                    stats.AddSinglePath(TranslationBatchReasons.SharedPart);
                    continue;
                }
                batchable.Add(new BatchItem(index, query, terms!));
            }
            return (batchable, singles);
        }

        /// <summary>The item's glossary lines, or the type name of the exception that matching threw.</summary>
        private async Task<(BatchItemTerms? Terms, string? Failure)> PrepareTermsAsync(SuggestLanguageRequest query, string tenantId)
        {
            try
            {
                var matcher = await _matcherCache!.GetAsync(tenantId);
                var matches = matcher.Match(query.SourceText, new MatchOptions
                {
                    SourceCulture = query.CurrentLanguageCode,
                    KeyGlossaryIds = query.GlossaryIds,
                    ModuleId = query.ModuleId,
                    Mode = GlossaryScopeMode.Applicable,
                    ApprovedOnly = true
                });
                return (TranslationBatchPromptBuilder.Prepare(query, matches), null);
            }
            catch (Exception ex)
            {
                // Only the type: the message could carry source text or glossary content (C16). Logged by the caller.
                return (null, ex.GetType().Name);
            }
        }

        private static bool SharedPartFits(SuggestLanguageRequest first, IReadOnlyCollection<BatchItemTerms> terms) =>
            terms.Max(t => t.OwnSharedGlossaryCount) <= TerminologyPromptBuilder.MaxPromptGlossaries
            && TranslationBatchPromptBuilder.SharedGlossaryCount(terms) <= TerminologyPromptBuilder.MaxPromptGlossaries
            && TranslationBatchPromptBuilder.SharedPart(first, terms).Length <= TerminologyPromptBuilder.MaxPromptCharacters;

        /// <summary>
        /// Groups the items by target language and module (a key with no module is in its own group, with no module
        /// line) and cuts each group, in input order, into batches of at most <paramref name="keysPerAiCall"/> items and
        /// <paramref name="maxSourceCharacters"/> source characters whose shared part fits the prompt limits.
        /// </summary>
        internal static List<List<BatchItem>> PlanBatches(IReadOnlyList<BatchItem> items,
            int keysPerAiCall = TranslationBatching.KeysPerAiCall, int maxSourceCharacters = TranslationBatching.MaxSourceCharactersPerCall)
        {
            var batches = new List<List<BatchItem>>();
            foreach (var group in items.GroupBy(GroupKey))
            {
                var current = new List<BatchItem>();
                var characters = 0;
                foreach (var item in group)
                {
                    var length = item.Query.SourceText.Length;
                    if (current.Count > 0 && (current.Count + 1 > keysPerAiCall || characters + length > maxSourceCharacters
                        || !SharedPartFits(current[0].Query, current.Append(item).Select(i => i.Terms).ToList())))
                    {
                        batches.Add(current);
                        current = new List<BatchItem>();
                        characters = 0;
                    }
                    current.Add(item);
                    characters += length;
                }
                if (current.Count > 0) batches.Add(current);
            }
            return batches;
        }

        /// <summary>Items share a batch only with the same languages and module (and so the same module line).</summary>
        private static (string?, string?, string?, string?, string?, string?) GroupKey(BatchItem item) =>
            (item.Query.DestinationLanguageCode, item.Query.DestinationLanguage, item.Query.CurrentLanguageCode, item.Query.CurrentLanguage,
                string.IsNullOrWhiteSpace(item.Query.ModuleId) ? null : item.Query.ModuleId, item.Query.ElementApplicationContext);

        /// <summary>
        /// One batch under its own per-process slot and budget (shared with its correction batch). The slot is given
        /// back before the fallback items run, each of which takes its own slot through the single path.
        /// </summary>
        private async Task<BatchSuggestionStats> RunBatchAsync(List<BatchItem> batch, SuggestionResult[] results)
        {
            var stats = new BatchSuggestionStats { Batches = 1 };
            var fallback = new List<BatchItem>();
            await _gate.WaitAsync();
            try
            {
                await WaitWhileThrottledAsync();
                var total = batch.Sum(item => item.Query.SourceText.Length);
                // Every background query of one job carries the same temperature, so the first item's stands for the batch.
                using var budget = new SuggestionBudget(_timeProvider, _gateWaitLimit, ResolveTemperature(batch[0].Query),
                    _attemptTimeLimit + LengthAllowance(total), SuggestionTimeLimitFor(total));
                try
                {
                    await TranslateBatchAsync(batch, budget, results, fallback, stats);
                }
                finally
                {
                    stats.BatchCalls = budget.CallCount;
                }
            }
            finally
            {
                _gate.Release();
            }

            await Task.WhenAll(fallback.Select(async item => results[item.Index] = await SuggestTranslation(item.Query)));
            return stats;
        }

        private async Task TranslateBatchAsync(List<BatchItem> batch, SuggestionBudget budget, SuggestionResult[] results,
            List<BatchItem> fallback, BatchSuggestionStats stats)
        {
            var promptItems = batch.Select(item => new BatchPromptItem(item.Query, item.Terms, item.Query.SourceText)).ToList();
            var answer = await CompleteBatchAsync(promptItems, budget);

            if (answer.FailureReason != null)
            {
                MarkFailed(batch, answer, budget, results, stats);
                return;
            }

            var mapped = answer.FallbackReason == null ? MapAnswer(answer.Text!, batch.Count) : AnswerMap.Whole(answer.FallbackReason);
            if (mapped.WholeBatchReason != null)
            {
                fallback.AddRange(batch);
                stats.AddSinglePath(mapped.WholeBatchReason, batch.Count);
                stats.Events.Add(new TranslationBatchEvent(mapped.WholeBatchReason, false, batch.Count, batch.Select(i => i.Index).ToList(), answer.ErrorCode));
                return;
            }

            var reasons = new Dictionary<string, List<BatchItem>>(StringComparer.Ordinal);
            var violating = new List<(BatchItem Item, string First, List<GlossaryViolationDto> Violations)>();
            for (var position = 0; position < batch.Count; position++)
            {
                var item = batch[position];
                var reason = CheckItem(item, mapped, position, out var formatted);
                if (reason != null)
                {
                    AddReason(reasons, reason, item);
                    continue;
                }

                // A Keep term in another letter case ("Selise" for "SELISE") is put right without asking again.
                var text = KeepTermEnforcer.RepairCase(formatted!, item.Query.DestinationLanguageCode, item.Terms.RuleMatches);

                var violations = TranslationValidator.Validate(text, item.Query.DestinationLanguageCode, item.Terms.RuleMatches);
                if (violations.Count == 0)
                    results[item.Index] = Validated(item, text, new List<GlossaryViolationDto>());
                else
                    violating.Add((item, text, violations));
            }

            foreach (var (reason, items) in reasons)
            {
                fallback.AddRange(items);
                stats.AddSinglePath(reason, items.Count);
                stats.Events.Add(new TranslationBatchEvent(reason, false, batch.Count, items.Select(i => i.Index).ToList()));
            }

            if (violating.Count > 0)
                await CorrectBatchAsync(violating, budget, results, stats);
        }

        /// <summary>A failed call: the items are not translated, and no single-item call is made for them.</summary>
        private static void MarkFailed(List<BatchItem> batch, BatchAnswer answer, SuggestionBudget budget, SuggestionResult[] results,
            BatchSuggestionStats stats)
        {
            var notSent = answer.FailureReason == TranslationBatchReasons.NoSlot && budget.CallCount == 0;
            foreach (var item in batch)
                results[item.Index] = new SuggestionResult { NotSent = notSent, AppliedTerms = item.Terms.AppliedTerms, MissingGlossaryTranslations = item.Terms.MissingTranslations };
            stats.Events.Add(new TranslationBatchEvent(answer.FailureReason!, true, batch.Count, batch.Select(i => i.Index).ToList(), answer.ErrorCode));
        }

        private static void AddReason(Dictionary<string, List<BatchItem>> reasons, string reason, BatchItem item)
        {
            if (!reasons.TryGetValue(reason, out var list))
                reasons[reason] = list = new List<BatchItem>();
            list.Add(item);
        }

        /// <summary>
        /// The usable text of one item, or the reason it goes one at a time: its index missing or duplicated, empty once
        /// formatted, or with other placeholders than its source.
        /// </summary>
        private static string? CheckItem(BatchItem item, AnswerMap mapped, int position, out string? text)
        {
            text = null;
            var count = mapped.Counts[position];
            if (count != 1)
                return TranslationBatchReasons.Index;

            var formatted = FormatAiTextForSuggestTranslation(mapped.Texts[position], item.Query.SourceText, item.Query.DestinationLanguage);
            if (string.IsNullOrWhiteSpace(formatted))
                return TranslationBatchReasons.Empty;
            if (!PlaceholdersMatch(item.Query.SourceText, formatted))
                return TranslationBatchReasons.Placeholders;

            text = formatted;
            return null;
        }

        private static SuggestionResult Validated(BatchItem item, string content, List<GlossaryViolationDto> violations) => new()
        {
            Content = content,
            Validated = true,
            AppliedTerms = item.Terms.AppliedTerms,
            GlossaryViolations = violations,
            MissingGlossaryTranslations = item.Terms.MissingTranslations
        };

        /// <summary>
        /// One correction batch for the items with glossary violations, within what is left of the batch budget. Keep
        /// terms the model rewrote are masked per item, as in the single-item correction. Any item the correction does
        /// not fix keeps its first answer with its violations recorded; none goes one at a time.
        /// </summary>
        private async Task CorrectBatchAsync(List<(BatchItem Item, string First, List<GlossaryViolationDto> Violations)> violating,
            SuggestionBudget budget, SuggestionResult[] results, BatchSuggestionStats stats)
        {
            foreach (var (item, first, violations) in violating)
                results[item.Index] = Validated(item, first, violations);
            if (!budget.HasCallsLeft || budget.Expired)
                return;

            var masks = new List<KeepMask>();
            var promptItems = new List<BatchPromptItem>();
            foreach (var (item, _, violations) in violating)
            {
                var mask = KeepTermEnforcer.Mask(item.Query.SourceText, item.Terms.RuleMatches, violations);
                masks.Add(mask);
                var lines = mask.IsEmpty
                    ? violations
                    : violations.Where(v => !(v.Kind == GlossaryViolationKinds.MissingKeep && mask.Covers(v.GlossaryId))).ToList();
                promptItems.Add(new BatchPromptItem(item.Query, item.Terms, mask.Text, TranslationBatchPromptBuilder.CorrectionLines(lines), !mask.IsEmpty));
            }

            var callsBefore = budget.CallCount;
            var answer = await CompleteBatchAsync(promptItems, budget);
            // Counted only when sent: a correction that got no slot or no budget made no call.
            if (budget.CallCount > callsBefore)
                stats.CorrectionBatches++;
            var corrected = 0;
            if (answer.FailureReason == null && answer.FallbackReason == null)
            {
                var mapped = MapAnswer(answer.Text!, violating.Count);
                for (var position = 0; mapped.WholeBatchReason == null && position < violating.Count; position++)
                {
                    var item = violating[position].Item;
                    var masked = item with { Query = WithSourceText(item.Query, masks[position].Text) };
                    if (CheckItem(masked, mapped, position, out var text) != null)
                        continue;

                    var restored = KeepTermEnforcer.RepairCase(masks[position].Restore(text!), item.Query.DestinationLanguageCode, item.Terms.RuleMatches);
                    results[item.Index] = Validated(item, restored, TranslationValidator.Validate(restored, item.Query.DestinationLanguageCode, item.Terms.RuleMatches));
                    corrected++;
                }
            }
            _logger.LogInformation("SuggestTranslations: correction batch for {ItemCount} items with glossary violations, {CorrectedCount} corrected",
                violating.Count, corrected);
        }

        /// <summary>The outcome of a batch call: the answer text, a whole-batch fallback reason, or a failure reason.</summary>
        private readonly record struct BatchAnswer(string? Text, string? FallbackReason, string? FailureReason, string? ErrorCode);

        /// <summary>
        /// The batch call with failure retries (as the single path: retryable failures only, up to
        /// <see cref="MaxFailureRetries"/>, 5 s or the Retry-After apart, while the budget has calls and time), and no
        /// placeholder repeat.
        /// </summary>
        private async Task<BatchAnswer> CompleteBatchAsync(IReadOnlyList<BatchPromptItem> items, SuggestionBudget budget)
        {
            var messages = TranslationBatchPromptBuilder.Messages(TranslationBatchPromptBuilder.BuildUserMessage(items[0].Query, items));
            var schema = TranslationBatchPromptBuilder.JsonSchema();
            var client = await CurrentModelClientAsync();
            var retries = 0;
            while (true)
            {
                var call = await GatedCallAsync(budget, token => client.CompleteAsync(messages, budget.Temperature, schema, token));
                if (call.Outcome == GatedCallOutcome.Ended)
                    return Failure(budget.NoSlot ? TranslationBatchReasons.NoSlot : TranslationBatchReasons.Budget);

                var completion = call.Outcome == GatedCallOutcome.Completed ? call.Value : null;
                var settled = completion == null ? null : Settle(completion);
                if (settled != null)
                    return settled.Value;

                var stop = await RetryOrStopAsync(retries, completion?.RetryAfter, budget);
                if (stop != null)
                    return Failure(stop);
                retries++;
            }
        }

        private static BatchAnswer Failure(string reason) => new(null, null, reason, null);

        /// <summary>Waits before the next try of a batch call; the failure reason instead when no try may follow.</summary>
        private async Task<string?> RetryOrStopAsync(int retries, TimeSpan? retryAfter, SuggestionBudget budget)
        {
            if (retries >= MaxFailureRetries)
            {
                _logger.LogError("SuggestTranslations: maximum retry count reached for a batch call");
                return TranslationBatchReasons.Retries;
            }
            if (!budget.HasCallsLeft)
            {
                budget.Stop();
                return TranslationBatchReasons.Budget;
            }
            return await DelayAsync(RetryDelay(retryAfter), budget) ? null : TranslationBatchReasons.Budget;
        }

        /// <summary>The final outcome of one completed request, or null when it failed retryably.</summary>
        private BatchAnswer? Settle(ModelCompletion completion)
        {
            if (completion.Throttled)
            {
                NoteThrottled(completion.RetryAfter ?? FailureRetryDelay);
                _logger.LogWarning("SuggestTranslations: Azure OpenAI throttled a batch call (429); Retry-After {RetryAfterMs} ms",
                    (long?)completion.RetryAfter?.TotalMilliseconds);
            }
            if (completion.Error != null)
                _logger.LogWarning("SuggestTranslations: a batch call failed ({ExceptionType})", completion.Error.GetType().Name);

            return completion.Failure switch
            {
                ModelFailure.Retryable => null,
                ModelFailure.NonRetryable => new BatchAnswer(null, null, TranslationBatchReasons.NonRetryable, completion.ErrorCode ?? "none"),
                ModelFailure.ContentFiltered => new BatchAnswer(null, TranslationBatchReasons.ContentFilter, null, completion.ErrorCode ?? SafeCode(completion.FinishReason)),
                _ when string.IsNullOrWhiteSpace(completion.Text) => new BatchAnswer(null, TranslationBatchReasons.NoContent, null, null),
                _ when string.Equals(completion.FinishReason, "length", StringComparison.OrdinalIgnoreCase) => new BatchAnswer(null, TranslationBatchReasons.Length, null, null),
                _ => new BatchAnswer(completion.Text, null, null, null)
            };
        }

        /// <summary>
        /// The answer mapped to item positions: per position, how many entries named it and the last text. A whole-batch
        /// reason when the answer is not JSON of the schema's shape or names an index outside 1…<paramref name="count"/>.
        /// </summary>
        internal sealed class AnswerMap
        {
            public string? WholeBatchReason { get; private init; }
            public int[] Counts { get; private init; } = Array.Empty<int>();
            public string?[] Texts { get; private init; } = Array.Empty<string?>();

            public static AnswerMap Whole(string reason) => new() { WholeBatchReason = reason };

            public static AnswerMap Of(int[] counts, string?[] texts) => new() { Counts = counts, Texts = texts };
        }

        /// <summary>
        /// Reads <c>{"items":[{"i":…,"text":…}]}</c>. Extra properties are ignored; an entry whose <c>text</c> is not a
        /// string counts as an empty item. Strings are read as written (no date parsing).
        /// </summary>
        internal static AnswerMap MapAnswer(string answer, int count)
        {
            JToken root;
            try
            {
                using var reader = new JsonTextReader(new StringReader(answer)) { DateParseHandling = DateParseHandling.None, MaxDepth = 16 };
                root = JToken.ReadFrom(reader);
                if (reader.Read())
                    return AnswerMap.Whole(TranslationBatchReasons.BadJson);
            }
            catch (JsonException)
            {
                return AnswerMap.Whole(TranslationBatchReasons.BadJson);
            }

            if (root is not JObject obj || obj["items"] is not JArray entries)
                return AnswerMap.Whole(TranslationBatchReasons.BadJson);

            var counts = new int[count];
            var texts = new string?[count];
            var outOfRange = false;
            foreach (var entry in entries)
            {
                var position = EntryPosition(entry, count);
                if (position == null)
                    return AnswerMap.Whole(TranslationBatchReasons.BadJson);
                if (position < 0)
                {
                    outOfRange = true;
                    continue;
                }
                counts[position.Value]++;
                texts[position.Value] = entry["text"] is JValue { Type: JTokenType.String } text ? (string?)text.Value : null;
            }
            return outOfRange ? AnswerMap.Whole(TranslationBatchReasons.IndexOutOfRange) : AnswerMap.Of(counts, texts);
        }

        /// <summary>The zero-based position an entry names; -1 when outside 1…<paramref name="count"/>; null when not of the schema's shape.</summary>
        private static int? EntryPosition(JToken entry, int count)
        {
            if (entry is not JObject item || item["i"] is not JValue { Type: JTokenType.Integer } index)
                return null;
            var number = index.Value is long l ? l : long.MinValue;
            return number < 1 || number > count ? -1 : (int)number - 1;
        }
    }
}
