using Blocks.Genesis;
using Localization.DomainService.Repositories;
using Localization.DomainService.Shared.Entities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Localization.DomainService.Shared.Utilities;

namespace Localization.DomainService.Services
{
    public partial class AssistantService : IAssistantService
    {
        public const int MaxAiCallsPerSuggestion = 4;
        public static readonly TimeSpan SuggestionTimeLimit = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan FailureRetryDelay = TimeSpan.FromSeconds(5);
        private const int MaxFailureRetries = 3;

        /// <summary>Named HttpClient for Azure OpenAI; see <see cref="AssistantServiceRegistration"/>.</summary>
        public const string HttpClientName = "AzureOpenAI";

        /// <summary>Configuration key: AI suggestions this process runs at once (default 8, 1 to 64).</summary>
        public const string MaxConcurrencyKey = "TranslationMaxConcurrency";
        public const int DefaultMaxConcurrency = 8;

        /// <summary>Configuration key: seconds one AI call may take before it is cancelled and retried (default 10, 1 to 30).</summary>
        public const string AttemptTimeoutKey = "TranslationAttemptTimeoutSeconds";
        public static readonly TimeSpan DefaultAttemptTimeLimit = TimeSpan.FromSeconds(10);

        /// <summary>
        /// Source characters per extra second of time: the answer is read whole, so a long text takes longer to come
        /// back. A text shorter than this keeps the base limits.
        /// </summary>
        public const int CharactersPerExtraSecond = 100;

        /// <summary>Most extra time one AI call gets for a long source text.</summary>
        public static readonly TimeSpan MaxLengthAllowance = TimeSpan.FromSeconds(90);

        /// <summary>Longest wait taken from a 429 Retry-After, for the retry and for the pause of new suggestions.</summary>
        public static readonly TimeSpan MaxThrottleWait = TimeSpan.FromSeconds(20);

        /// <summary>
        /// Configuration key: seconds one suggestion may wait in total for an Azure OpenAI call-gate slot (default 30,
        /// 1 to 300). The wait does not count against the per-call limit or the suggestion budget.
        /// </summary>
        public const string GateWaitKey = "TranslationGateWaitSeconds";
        public static readonly TimeSpan DefaultGateWaitLimit = TimeSpan.FromSeconds(30);

        /// <summary>The legacy prompt's base instruction; it always comes first.</summary>
        public const string LegacyInstruction =
            "The requirement is to translate a user interface element of a webpage. Output only the translated text (no quotes, no explanation).";

        /// <summary>Legacy-path cache of global and module glossary lists, per process.</summary>
        public const int MaxLegacyGlossaryCacheEntries = 1000;
        public static readonly TimeSpan LegacyGlossaryCacheTtl = GlossaryMatcherCache.Ttl;

        private readonly ILogger<AssistantService> _logger;
        private readonly IConfiguration _configuration;
        private readonly string _chatGptTemperature;
        private readonly AzureOpenAiTranslationModelClient _azureClient;
        private ITranslationModelClient _modelClient;
        private readonly IGlossaryRepository _glossaryRepository;
        private readonly IGlossaryMatcherCache? _matcherCache;
        private readonly TimeProvider _timeProvider;
        private readonly SemaphoreSlim _gate;
        private readonly IAssistantConcurrencyGate _callGate;
        private readonly TimeSpan _attemptTimeLimit;
        private readonly TimeSpan _gateWaitLimit;
        private readonly ConcurrentDictionary<LegacyCacheKey, LegacyCacheEntry> _legacyGlossaries = new();
        private long _throttledUntilUtcTicks;
        private readonly HttpClient _httpClient;
        private readonly ITranslationModelResolver? _modelResolver;
        private readonly bool _usesBlocksAgents;
        private bool _modelClientSet;

        /// <summary>
        /// The model chosen for the current flow: by a job scope (<see cref="BeginModelScopeAsync"/>), or at the entry of a
        /// suggestion or batch run. Every AI call of that flow uses it.
        /// </summary>
        private readonly AsyncLocal<ModelChoice?> _modelChoice = new();

        /// <summary>
        /// The model client every AI request goes through: the Azure OpenAI client unless a test sets another
        /// (null restores the Azure client). Not a constructor parameter, so the hosts keep building this service as before.
        /// A client set here is used for every call, with no model resolution.
        /// </summary>
        internal ITranslationModelClient ModelClient
        {
            get => _modelClient;
            set
            {
                _modelClient = value ?? _azureClient;
                _modelClientSet = value != null;
            }
        }

        public int MaxConcurrency { get; }
        public TimeSpan AttemptTimeLimit => _attemptTimeLimit;
        public TimeSpan GateWaitLimit => _gateWaitLimit;

        /// <summary>Entries in the legacy-path glossary cache (tests).</summary>
        internal int LegacyGlossaryCacheCount => _legacyGlossaries.Count;

        /// <summary>
        /// <paramref name="modelResolver"/> (registered by <see cref="AssistantServiceRegistration.AddAssistantService"/>)
        /// is used only when <c>Ai:Provider</c> is <c>BlocksAgents</c>; without it every call uses the Azure client.
        /// </summary>
        [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "DI constructor: each parameter is an injected dependency, the optional ones filled by ActivatorUtilities.")]
        public AssistantService(
            ILogger<AssistantService> logger,
            IConfiguration configuration,
            HttpClient httpClient,
            ILocalizationSecret localizationSecret,
            IGlossaryRepository glossaryRepository,
            IGlossaryMatcherCache? matcherCache = null,
            TimeProvider? timeProvider = null,
            IAssistantConcurrencyGate? callGate = null,
            ITranslationModelResolver? modelResolver = null
        )
        {
            _logger = logger;
            _configuration = configuration;
            _chatGptTemperature = _configuration["ChatGptTemperature"];
            _glossaryRepository = glossaryRepository;
            _matcherCache = matcherCache;
            _timeProvider = timeProvider ?? TimeProvider.System;
            MaxConcurrency = ReadInt(_configuration?[MaxConcurrencyKey], DefaultMaxConcurrency, 1, 64);
            _attemptTimeLimit = TimeSpan.FromSeconds(ReadInt(_configuration?[AttemptTimeoutKey], (int)DefaultAttemptTimeLimit.TotalSeconds, 1, 30));
            _gateWaitLimit = TimeSpan.FromSeconds(ReadInt(_configuration?[GateWaitKey], (int)DefaultGateWaitLimit.TotalSeconds, 1, 300));
            _gate = new SemaphoreSlim(MaxConcurrency, MaxConcurrency);
            _callGate = callGate ?? new SemaphoreAssistantConcurrencyGate();
            // Not registered in DI: the hosts keep building this service as before and get the Azure client.
            _azureClient = new AzureOpenAiTranslationModelClient(logger, configuration, httpClient, localizationSecret, _timeProvider);
            _modelClient = _azureClient;
            _httpClient = httpClient;
            _modelResolver = modelResolver;

            var aiSettings = configuration == null ? null : LocalizationAiSettings.Read(configuration);
            _usesBlocksAgents = modelResolver != null && aiSettings?.UsesBlocksAgents == true;
            if (aiSettings?.ProviderUnrecognised == true)
                _logger.LogWarning("Localization AI: unrecognised provider setting {Provider}; every call uses the Azure path", SafeCode(aiSettings.Provider));
        }

        public async Task<SuggestionResult> SuggestTranslation(SuggestLanguageRequest query)
        {
            // Blank source: the system prompt makes the model answer "", so skip the paid call.
            if (string.IsNullOrWhiteSpace(query.SourceText))
            {
                return new SuggestionResult();
            }

            // One model for the whole suggestion, chosen before any slot or budget (unless a job or batch chose it).
            if (await NewModelChoiceAsync() is { } choice)
                _modelChoice.Value = choice;

            // Callers may start many suggestions at once (Translate All); the gate caps the calls in flight
            // across them. The time budget starts only once a slot is held, so queueing never uses it up.
            await _gate.WaitAsync();
            try
            {
                await WaitWhileThrottledAsync();

                var allowance = LengthAllowance(query.SourceText);
                using var budget = new SuggestionBudget(_timeProvider, _gateWaitLimit, ResolveTemperature(query),
                    _attemptTimeLimit + allowance, SuggestionTimeLimitFor(query.SourceText));
                try
                {
                    var result = await SuggestTranslation(query, budget);
                    if (budget.NoSlot && budget.CallCount == 0)
                    {
                        // Never sent: report it as such instead of as an empty answer.
                        result.Content = null;
                        result.NotSent = true;
                    }
                    return result;
                }
                finally
                {
                    if (budget.Stopped)
                        _logger.LogWarning("SuggestTranslation: stopped after {CallCount} AI calls in {ElapsedMs} ms (limit {LimitMs} ms)",
                            budget.CallCount, (long)budget.Elapsed.TotalMilliseconds, (long)budget.TimeLimit.TotalMilliseconds);
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>
        /// Extra time for a long source text: one second per <see cref="CharactersPerExtraSecond"/> characters, at most
        /// <see cref="MaxLengthAllowance"/>. Zero for a text shorter than <see cref="CharactersPerExtraSecond"/>.
        /// </summary>
        public static TimeSpan LengthAllowance(string? sourceText) => LengthAllowance(sourceText?.Length ?? 0);

        /// <summary><see cref="LengthAllowance(string?)"/> for a text of <paramref name="sourceLength"/> characters (a batch's total).</summary>
        public static TimeSpan LengthAllowance(int sourceLength)
        {
            var extra = TimeSpan.FromSeconds(sourceLength / CharactersPerExtraSecond);
            return extra > MaxLengthAllowance ? MaxLengthAllowance : extra;
        }

        /// <summary>
        /// The active-time budget of one suggestion: <see cref="SuggestionTimeLimit"/> plus the length allowance once for
        /// each of the two calls it must fit (the first try and one retry), so a long text is not cut off on every try.
        /// </summary>
        public static TimeSpan SuggestionTimeLimitFor(string? sourceText) => SuggestionTimeLimitFor(sourceText?.Length ?? 0);

        /// <summary><see cref="SuggestionTimeLimitFor(string?)"/> for <paramref name="sourceLength"/> source characters (a batch's total).</summary>
        public static TimeSpan SuggestionTimeLimitFor(int sourceLength) =>
            SuggestionTimeLimit + 2 * LengthAllowance(sourceLength);

        private static int ReadInt(string? value, int fallback, int min, int max) =>
            int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                ? Math.Clamp(parsed, min, max)
                : fallback;

        /// <summary>After a 429, new suggestions wait out the Retry-After instead of adding to the throttling.</summary>
        private async Task WaitWhileThrottledAsync()
        {
            var until = Interlocked.Read(ref _throttledUntilUtcTicks);
            if (until == 0) return;
            var wait = new DateTimeOffset(until, TimeSpan.Zero) - _timeProvider.GetUtcNow();
            if (wait > TimeSpan.Zero)
                await Delay(wait, CancellationToken.None);
        }

        private void NoteThrottled(TimeSpan retryAfter)
        {
            var wait = retryAfter > MaxThrottleWait ? MaxThrottleWait : retryAfter;
            var until = (_timeProvider.GetUtcNow() + wait).UtcTicks;
            long current;
            do
            {
                current = Interlocked.Read(ref _throttledUntilUtcTicks);
                if (current >= until) return;
            } while (Interlocked.CompareExchange(ref _throttledUntilUtcTicks, until, current) != current);
        }

        private async Task<SuggestionResult> SuggestTranslation(SuggestLanguageRequest query, SuggestionBudget budget)
        {
            if (!GlossaryEnforcement.IsEnabled(_configuration) || _matcherCache == null)
            {
                return new SuggestionResult { Content = await SuggestLegacyAsync(query, budget) };
            }

            TerminologyPrompt prompt;
            try
            {
                var matcher = await _matcherCache.GetAsync(BlocksContext.GetContext()?.TenantId ?? "");
                var matches = matcher.Match(query.SourceText ?? "", new MatchOptions
                {
                    SourceCulture = query.CurrentLanguageCode,
                    KeyGlossaryIds = query.GlossaryIds,
                    ModuleId = query.ModuleId,
                    Mode = GlossaryScopeMode.Applicable,
                    ApprovedOnly = true
                });
                prompt = TerminologyPromptBuilder.Build(query, matches);
            }
            catch (Exception ex)
            {
                // Degrade to today's prompt; the log carries no source text or glossary content.
                _logger.LogWarning(ex, "SuggestTranslation: glossary matching failed, using the legacy prompt path");
                return new SuggestionResult { Content = await SuggestLegacyAsync(query, budget) };
            }

            if (prompt.MissingTranslations.Count > 0)
            {
                // Translate All runs here too: this is the only trace of glossaries it could not apply.
                _logger.LogInformation("SuggestTranslation: {MissingCount} matched glossaries have no {Culture} translation",
                    prompt.MissingTranslations.Count, LogSafe.Value(query.DestinationLanguageCode));
            }

            var first = await CompleteAsync(prompt.Prompt, query, budget);
            if (first == null)
                return new SuggestionResult { AppliedTerms = prompt.AppliedTerms, MissingGlossaryTranslations = prompt.MissingTranslations };

            // A Keep term in another letter case ("Selise" for "SELISE") is put right without asking the AI again.
            first = KeepTermEnforcer.RepairCase(first, query.DestinationLanguageCode, prompt.RuleMatches);
            var violations = TranslationValidator.Validate(first, query.DestinationLanguageCode, prompt.RuleMatches);
            if (violations.Count == 0)
                return new SuggestionResult { Content = first, Validated = true, AppliedTerms = prompt.AppliedTerms, MissingGlossaryTranslations = prompt.MissingTranslations };

            // One correction attempt at most; if it fails or comes back empty, keep the first answer.
            var corrected = await CompleteCorrectionAsync(prompt, violations, query, budget);
            if (corrected != null)
                corrected = KeepTermEnforcer.RepairCase(corrected, query.DestinationLanguageCode, prompt.RuleMatches);
            _logger.LogInformation("SuggestTranslation: correction attempt made for {ViolationCount} glossary violations, succeeded: {Succeeded}",
                violations.Count, corrected != null);
            if (corrected == null)
                return new SuggestionResult
                {
                    Content = first,
                    Validated = true,
                    AppliedTerms = prompt.AppliedTerms,
                    GlossaryViolations = violations,
                    MissingGlossaryTranslations = prompt.MissingTranslations
                };

            return new SuggestionResult
            {
                Content = corrected,
                Validated = true,
                AppliedTerms = prompt.AppliedTerms,
                MissingGlossaryTranslations = prompt.MissingTranslations,
                GlossaryViolations = TranslationValidator.Validate(corrected, query.DestinationLanguageCode, prompt.RuleMatches)
            };
        }

        /// <summary>
        /// The correction attempt. When a Keep term is missing (the model translated or transliterated it, as
        /// "Portal" → "পোর্টাল"), the source is sent with that term replaced by a placeholder the model must copy,
        /// and the placeholder is put back as the stored spelling; asking again in words alone is not reliable.
        /// </summary>
        private async Task<string?> CompleteCorrectionAsync(TerminologyPrompt prompt, List<GlossaryViolationDto> violations, SuggestLanguageRequest query, SuggestionBudget budget)
        {
            var mask = KeepTermEnforcer.Mask(query.SourceText, prompt.RuleMatches, violations);
            if (mask.IsEmpty)
                return await CompleteAsync(TerminologyPromptBuilder.BuildCorrection(prompt, violations), query, budget).ConfigureAwait(false);

            var maskedQuery = WithSourceText(query, mask.Text);
            var maskedPrompt = new TerminologyPrompt
            {
                Context = prompt.Context + KeepTermEnforcer.PlaceholderLine + "\n",
                FinalLine = TerminologyPromptBuilder.FinalLine(maskedQuery),
                RuleMatches = prompt.RuleMatches,
                AppliedTerms = prompt.AppliedTerms,
                MissingTranslations = prompt.MissingTranslations
            };
            // The masked terms need no correction line: the placeholder carries them.
            var others = violations.Where(v => !(v.Kind == GlossaryViolationKinds.MissingKeep && mask.Covers(v.GlossaryId))).ToList();
            var text = others.Count == 0 ? maskedPrompt.Prompt : TerminologyPromptBuilder.BuildCorrection(maskedPrompt, others);

            // CompleteAsync checks the placeholders against the masked source, so a dropped one is retried, then refused.
            var output = await CompleteAsync(text, maskedQuery, budget).ConfigureAwait(false);
            return output == null ? null : mask.Restore(output);
        }

        private static SuggestLanguageRequest WithSourceText(SuggestLanguageRequest query, string sourceText) => new()
        {
            ElementType = query.ElementType,
            ElementApplicationContext = query.ElementApplicationContext,
            ElementDetailContext = query.ElementDetailContext,
            Temperature = query.Temperature,
            MaxCharacterLength = query.MaxCharacterLength,
            SourceText = sourceText,
            DestinationLanguage = query.DestinationLanguage,
            CurrentLanguage = query.CurrentLanguage,
            GlossaryIds = query.GlossaryIds,
            ModuleId = query.ModuleId,
            DestinationLanguageCode = query.DestinationLanguageCode,
            CurrentLanguageCode = query.CurrentLanguageCode
        };

        private async Task<string?> SuggestLegacyAsync(SuggestLanguageRequest query, SuggestionBudget budget)
        {
            var projectKey =  BlocksContext.GetContext()?.TenantId ?? "";

            // Tier 1: key-specific glossaries, read every time (by id, tenant-scoped).
            var keyGlossaries = query.GlossaryIds != null && query.GlossaryIds.Any()
                ? await _glossaryRepository.GetByIdsAsync(query.GlossaryIds) ?? new List<Glossary>()
                : new List<Glossary>();

            // Tier 2: module-specific glossaries (cached per tenant and module).
            var moduleGlossaries = !string.IsNullOrWhiteSpace(query.ModuleId)
                ? await GetCachedGlossariesAsync(projectKey, query.ModuleId)
                : new List<Glossary>();

            // Tier 3: global glossaries (cached per tenant).
            var globalGlossaries = await GetCachedGlossariesAsync(projectKey, null);

            // Merge key -> module -> global and deduplicate by ItemId (first wins).
            var allGlossaries = keyGlossaries
                .Concat(moduleGlossaries)
                .Concat(globalGlossaries)
                .Where(g => g != null)
                .GroupBy(g => g.ItemId)
                .Select(g => g.First())
                .ToList();

            var glossaryContext = BuildGlossaryContext(allGlossaries, query.DestinationLanguageCode, query.SourceText);

            var context = GenerateSuggestTranslationContext(query, glossaryContext);

            return await CompleteAsync(context, query, budget);
        }

        private readonly record struct LegacyCacheKey(string TenantId, string? ModuleId);

        private sealed record LegacyCacheEntry(Lazy<Task<List<Glossary>>> Glossaries, DateTimeOffset LoadedAt);

        /// <summary>
        /// The global (<paramref name="moduleId"/> null) or module glossary list of a tenant, read at most once per
        /// <see cref="LegacyGlossaryCacheTtl"/> in this process. An empty tenant id is never cached.
        /// </summary>
        private async Task<List<Glossary>> GetCachedGlossariesAsync(string tenantId, string? moduleId)
        {
            if (string.IsNullOrEmpty(tenantId))
                return await LoadLegacyGlossariesAsync(tenantId, moduleId);

            var key = new LegacyCacheKey(tenantId, moduleId);
            var now = _timeProvider.GetUtcNow();
            while (true)
            {
                if (_legacyGlossaries.TryGetValue(key, out var existing))
                {
                    if (now - existing.LoadedAt < LegacyGlossaryCacheTtl)
                        return await ReadCachedAsync(key, existing);
                    _legacyGlossaries.TryRemove(new KeyValuePair<LegacyCacheKey, LegacyCacheEntry>(key, existing));
                    continue;
                }

                TrimLegacyCache(now);
                var entry = new LegacyCacheEntry(new Lazy<Task<List<Glossary>>>(() => LoadLegacyGlossariesAsync(tenantId, moduleId)), now);
                if (_legacyGlossaries.TryAdd(key, entry))
                    return await ReadCachedAsync(key, entry);
            }
        }

        private async Task<List<Glossary>> ReadCachedAsync(LegacyCacheKey key, LegacyCacheEntry entry)
        {
            try
            {
                return await entry.Glossaries.Value;
            }
            catch
            {
                // A failed read is not cached; the next suggestion reads again.
                _legacyGlossaries.TryRemove(new KeyValuePair<LegacyCacheKey, LegacyCacheEntry>(key, entry));
                throw;
            }
        }

        private async Task<List<Glossary>> LoadLegacyGlossariesAsync(string tenantId, string? moduleId) =>
            (moduleId == null
                ? await _glossaryRepository.GetGlobalAsync(tenantId)
                : await _glossaryRepository.GetByModuleIdAsync(tenantId, moduleId)) ?? new List<Glossary>();

        /// <summary>Keeps the cache below its cap: expired entries go first, then the oldest.</summary>
        private void TrimLegacyCache(DateTimeOffset now)
        {
            if (_legacyGlossaries.Count < MaxLegacyGlossaryCacheEntries)
                return;

            foreach (var pair in _legacyGlossaries)
            {
                if (now - pair.Value.LoadedAt >= LegacyGlossaryCacheTtl)
                    _legacyGlossaries.TryRemove(pair);
            }

            var excess = _legacyGlossaries.Count - MaxLegacyGlossaryCacheEntries + 1;
            if (excess <= 0)
                return;
            foreach (var pair in _legacyGlossaries.OrderBy(p => p.Value.LoadedAt).Take(excess).ToList())
                _legacyGlossaries.TryRemove(pair);
        }

        /// <summary>
        /// One logical AI attempt: the completion with failure retries (up to 3, 5 s apart), formatted.
        /// Returns null when every try failed, the model answered empty, or formatting left nothing.
        /// </summary>
        private async Task<string?> CompleteAsync(string context, SuggestLanguageRequest query, SuggestionBudget budget)
        {
            var aiCompletionRequest = new AiCompletionRequest(context, budget.Temperature) { CancellationToken = budget.Token };

            var output = await CompleteWithFailureRetriesAsync(aiCompletionRequest, query, budget);
            if (output == null || PlaceholdersMatch(query.SourceText, output))
                return output;

            var retried = await CompleteWithFailureRetriesAsync(aiCompletionRequest, query, budget);
            if (retried == null)
                return null;
            if (!PlaceholdersMatch(query.SourceText, retried))
            {
                _logger.LogWarning("SuggestTranslation: placeholders changed in the translation ({SourcePlaceholderCount} in the source, {TranslationPlaceholderCount} in the translation); dropped",
                    PlaceholderMask.GetTokens(query.SourceText).Count, PlaceholderMask.GetTokens(retried).Count);
                return null;
            }

            return retried;
        }

        private async Task<string?> CompleteWithFailureRetriesAsync(AiCompletionRequest aiCompletionRequest, SuggestLanguageRequest query, SuggestionBudget budget)
        {
            var call = await CallAiAsync(aiCompletionRequest, budget);
            if (call.Final)
                return null;
            var aiText = call.Text;

            // AiCompletion returns null on failure. Only a retryable failure (408, 429, 5xx, a network error or the
            // per-call time limit) is retried, and every retry counts toward the calls of the suggestion. A 200 with
            // empty content is the model's answer, and asking again gets the same answer, so it is not retried.
            var retryCount = 0;
            while (aiText == null && call.Failure != AiCallFailure.NonRetryable && retryCount < MaxFailureRetries)
            {
                if (!budget.HasCallsLeft)
                {
                    // The cap is reached: the retry is refused at once, with no pause.
                    budget.Stop();
                    return null;
                }

                if (!await DelayAsync(RetryDelay(call.RetryAfter), budget))
                    return null;

                call = await CallAiAsync(aiCompletionRequest, budget);
                if (call.Final)
                    return null;
                aiText = call.Text;
                retryCount++;
            }
            if (aiText == null)
            {
                // A non-retryable failure was logged by AiCompletion.
                if (call.Failure != AiCallFailure.NonRetryable && !budget.Stopped)
                    _logger.LogError("SuggestTranslation -> CallAiCompletion: Maximum Retry count reached");
                return null;
            }
            if (aiText.Length == 0)
            {
                _logger.LogWarning("SuggestTranslation: the AI returned an empty translation; not retried");
                return null;
            }

            var output = FormatAiTextForSuggestTranslation(aiText, query.SourceText, query.DestinationLanguage);
            if (string.IsNullOrWhiteSpace(output))
            {
                // The AI text stays out of the log: logs carry counts and ids only, never translations.
                _logger.LogWarning("SuggestTranslation: formatting produced empty output for an AI text of {AiTextLength} characters", aiText.Length);
                return null;
            }

            return output;
        }

        /// <summary>The failure retry waits 5 s, or the 429 Retry-After when longer (at most <see cref="MaxThrottleWait"/>).</summary>
        private static TimeSpan RetryDelay(TimeSpan? retryAfter)
        {
            if (retryAfter is not { } wait || wait <= FailureRetryDelay)
                return FailureRetryDelay;

            return wait > MaxThrottleWait ? MaxThrottleWait : wait;
        }

        /// <summary>
        /// The outcome of one call: the text, or the failure class with the Retry-After. <see cref="Final"/> means no
        /// call was made or none may follow (the cap was reached, no gate slot came or the gate failed, or the budget ran out).
        /// </summary>
        private readonly record struct AiCallResult(string? Text, TimeSpan? RetryAfter, AiCallFailure? Failure, bool Final)
        {
            public static AiCallResult Ended => new(null, null, null, true);
            public static AiCallResult Failed(AiCallFailure failure, TimeSpan? retryAfter = null) => new(null, retryAfter, failure, false);
        }

        /// <summary>
        /// One AI call. The cap of <see cref="MaxAiCallsPerSuggestion"/> is checked before the call gate; the gate wait has
        /// its own allowance and does not use the suggestion budget. Once a slot is held the call is counted, and it is
        /// cancelled at the per-call limit (a hung connection then fails fast and is retried) or at the suggestion deadline.
        /// The slot is held until AiCompletion has finished, whatever the outcome.
        /// </summary>
        private async Task<AiCallResult> CallAiAsync(AiCompletionRequest template, SuggestionBudget budget)
        {
            AiCompletionRequest? request = null;
            var call = await GatedCallAsync(budget, token =>
            {
                request = new AiCompletionRequest(template.Message, template.Temperature) { CancellationToken = token };
                return AiCompletion(request);
            });

            return call.Outcome switch
            {
                GatedCallOutcome.Ended => AiCallResult.Ended,
                GatedCallOutcome.AttemptTimedOut => AiCallResult.Failed(AiCallFailure.Retryable),
                _ => call.Value != null
                    ? new AiCallResult(call.Value, request!.RetryAfter, null, false)
                    : AiCallResult.Failed(request!.Failure ?? AiCallFailure.Retryable, request.RetryAfter)
            };
        }

        private enum GatedCallOutcome
        {
            /// <summary>No request was sent, or none may follow (cap, no slot, gate failure, budget ran out).</summary>
            Ended,
            /// <summary>The request got no answer within the per-call limit; it may be retried.</summary>
            AttemptTimedOut,
            /// <summary>The request finished; <see cref="GatedCall{T}.Value"/> holds its result.</summary>
            Completed
        }

        private readonly record struct GatedCall<T>(GatedCallOutcome Outcome, T? Value);

        /// <summary>
        /// One AI request under the suggestion's (or batch's) budget and the call gate, shared by the single-item and the
        /// batch path. The cap is checked before the gate; once a slot is held the call is counted and cancelled at the
        /// per-call limit or at the budget deadline. The slot is held until the request has finished, whatever the outcome.
        /// </summary>
        private async Task<GatedCall<T>> GatedCallAsync<T>(SuggestionBudget budget, Func<CancellationToken, Task<T>> start)
        {
            var ended = new GatedCall<T>(GatedCallOutcome.Ended, default);
            if (budget.NoSlot || budget.Expired)
                return ended;
            if (!budget.HasCallsLeft)
            {
                // Refused before the gate: no wait, no pause, no retry.
                budget.Stop();
                return ended;
            }

            // No slot (timeout, gate failure or a stopped budget) means no request was sent: nothing to retry.
            var slot = await EnterCallGateAsync(budget);
            if (slot == null)
                return ended;

            if (budget.Expired)
            {
                slot.Dispose();
                return ended;
            }
            budget.CountCall();

            Task<T>? completion = null;
            CancellationTokenSource? attemptLimit = null;
            CancellationTokenSource? linked = null;
            try
            {
                // The per-call timer starts only now that the slot is held.
                attemptLimit = new CancellationTokenSource(budget.AttemptLimit, _timeProvider);
                linked = CancellationTokenSource.CreateLinkedTokenSource(budget.Token, attemptLimit.Token);
                completion = start(linked.Token);
                var value = await completion.WaitAsync(linked.Token);
                return new GatedCall<T>(GatedCallOutcome.Completed, value);
            }
            catch (OperationCanceledException) when (budget.Token.IsCancellationRequested)
            {
                budget.Stop();
                return ended;
            }
            catch (OperationCanceledException ex) when (attemptLimit?.Token.IsCancellationRequested == true)
            {
                _logger.LogWarning(ex, "SuggestTranslation: an AI call got no answer within {AttemptLimitMs} ms; cancelled and retried",
                    (long)budget.AttemptLimit.TotalMilliseconds);
                return new GatedCall<T>(GatedCallOutcome.AttemptTimedOut, default);
            }
            finally
            {
                ReleaseWhenDone(slot, completion, attemptLimit, linked);
            }
        }

        /// <summary>Gives the slot back once AiCompletion has finished (at once when it has, or when it does).</summary>
        private static void ReleaseWhenDone(IDisposable slot, Task? completion, CancellationTokenSource? attemptLimit, CancellationTokenSource? linked)
        {
            if (completion == null || completion.IsCompleted)
            {
                slot.Dispose();
                linked?.Dispose();
                attemptLimit?.Dispose();
                return;
            }

            completion.ContinueWith(static (_, state) =>
            {
                var (s, l, a) = ((IDisposable, CancellationTokenSource?, CancellationTokenSource?))state!;
                s.Dispose();
                l?.Dispose();
                a?.Dispose();
            }, (slot, linked, attemptLimit), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        /// <summary>
        /// Waits for a call-gate slot within what is left of the suggestion's gate allowance, with the budget deadline
        /// suspended. Null when no slot came in time (<see cref="SuggestionBudget.GateTimedOut"/>, one warning), the
        /// budget was stopped, or the gate failed (<see cref="SuggestionBudget.GateFailed"/>, one error). The deadline
        /// is resumed only when a slot is held.
        /// </summary>
        private async Task<IDisposable?> EnterCallGateAsync(SuggestionBudget budget)
        {
            var remaining = budget.GateWaitRemaining;
            if (remaining <= TimeSpan.Zero)
                return GateTimedOut(budget);

            budget.SuspendDeadline();
            var waitStarted = _timeProvider.GetTimestamp();
            IDisposable? slot = null;
            try
            {
                using var allowance = new CancellationTokenSource(remaining, _timeProvider);
                using var waitToken = CancellationTokenSource.CreateLinkedTokenSource(allowance.Token, budget.Token);
                try
                {
                    slot = await _callGate.EnterAsync(waitToken.Token).ConfigureAwait(false);
                    return slot;
                }
                catch (OperationCanceledException) when (allowance.IsCancellationRequested)
                {
                    return GateTimedOut(budget);
                }
                catch (OperationCanceledException) when (budget.Token.IsCancellationRequested)
                {
                    budget.Stop();
                    return null;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Like a gate timeout: no request was sent, so the suggestion ends here without a retry.
                    budget.MarkGateFailed();
                    _logger.LogError(ex, "SuggestTranslation: the Azure OpenAI call gate failed; the call was not sent");
                    return null;
                }
            }
            finally
            {
                budget.AddGateWait(_timeProvider.GetElapsedTime(waitStarted));
                // The active-time budget runs only while a slot is held; without one no call follows.
                if (slot != null)
                    budget.ResumeDeadline();
            }
        }

        private IDisposable? GateTimedOut(SuggestionBudget budget)
        {
            budget.MarkGateTimedOut();
            _logger.LogWarning("SuggestTranslation: no Azure OpenAI slot within {GateWaitMs} ms; the call was not sent",
                (long)_gateWaitLimit.TotalMilliseconds);
            return null;
        }

        private async Task<bool> DelayAsync(TimeSpan delay, SuggestionBudget budget)
        {
            if (budget.Expired)
                return false;
            try
            {
                await Delay(delay, budget.Token);
                return !budget.Expired;
            }
            catch (OperationCanceledException) when (budget.Token.IsCancellationRequested)
            {
                budget.Stop();
                return false;
            }
        }

        protected virtual Task Delay(TimeSpan delay, CancellationToken cancellationToken) =>
            Task.Delay(delay, _timeProvider, cancellationToken);

        /// <summary>
        /// The request's temperature when it is finite and in [0, 1]; otherwise the configured <c>ChatGptTemperature</c>
        /// (an out-of-range request value is logged once).
        /// </summary>
        private double ResolveTemperature(SuggestLanguageRequest query)
        {
            if (query.Temperature is { } requested)
            {
                if (SuggestLanguageRequest.IsValidTemperature(requested))
                    return requested;
                _logger.LogWarning("SuggestTranslation: request temperature out of range; using the configured value");
            }
            return double.TryParse(_chatGptTemperature, NumberStyles.Float, CultureInfo.InvariantCulture, out var temperature) ? temperature : 0;
        }

        /// <summary>
        /// The limits of one suggestion: at most <see cref="MaxAiCallsPerSuggestion"/> calls (every request handed to
        /// Azure, retries included), <see cref="SuggestionTimeLimit"/> of active time (gate waiting excluded), and the
        /// gate wait allowance.
        /// </summary>
        private sealed class SuggestionBudget : IDisposable
        {
            private readonly TimeProvider _timeProvider;
            private readonly CancellationTokenSource _deadline;
            private readonly TimeSpan _gateWaitLimit;
            private TimeSpan _activeBefore;
            private long? _activeSince;
            private bool _started;
            private TimeSpan _gateWaited;

            public SuggestionBudget(TimeProvider timeProvider, TimeSpan gateWaitLimit, double temperature, TimeSpan attemptLimit, TimeSpan timeLimit)
            {
                _timeProvider = timeProvider;
                _gateWaitLimit = gateWaitLimit;
                Temperature = temperature;
                AttemptLimit = attemptLimit;
                TimeLimit = timeLimit;
                _deadline = new CancellationTokenSource(Timeout.InfiniteTimeSpan, timeProvider);
            }

            public double Temperature { get; }
            /// <summary>Time one AI call may take: the configured limit plus the source text's length allowance.</summary>
            public TimeSpan AttemptLimit { get; }
            /// <summary>Active time of the whole suggestion; see <see cref="SuggestionTimeLimitFor"/>.</summary>
            public TimeSpan TimeLimit { get; }
            public int CallCount { get; private set; }
            public bool Stopped { get; private set; }
            public bool GateTimedOut { get; private set; }
            public bool GateFailed { get; private set; }
            /// <summary>A gate wait ended without a slot (timeout or gate failure): no further call is made.</summary>
            public bool NoSlot => GateTimedOut || GateFailed;
            public CancellationToken Token => _deadline.Token;
            public bool HasCallsLeft => CallCount < MaxAiCallsPerSuggestion;
            public TimeSpan GateWaitRemaining => _gateWaitLimit - _gateWaited;

            /// <summary>Active time: from the first slot held, without the time spent waiting for slots.</summary>
            public TimeSpan Elapsed => _activeBefore + (_activeSince.HasValue ? _timeProvider.GetElapsedTime(_activeSince.Value) : TimeSpan.Zero);

            public bool Expired
            {
                get
                {
                    if (!_deadline.IsCancellationRequested && (!_started || Elapsed < TimeLimit))
                        return false;
                    Stop();
                    return true;
                }
            }

            public void CountCall() => CallCount++;

            /// <summary>Stops the deadline while waiting for a gate slot.</summary>
            public void SuspendDeadline()
            {
                if (!_activeSince.HasValue)
                    return;
                _activeBefore += _timeProvider.GetElapsedTime(_activeSince.Value);
                _activeSince = null;
                if (!_deadline.IsCancellationRequested)
                    _deadline.CancelAfter(Timeout.InfiniteTimeSpan);
            }

            /// <summary>Starts (first slot) or re-arms the deadline with the active time left.</summary>
            public void ResumeDeadline()
            {
                if (_activeSince.HasValue || _deadline.IsCancellationRequested)
                    return;
                _started = true;
                _activeSince = _timeProvider.GetTimestamp();
                var remaining = TimeLimit - _activeBefore;
                _deadline.CancelAfter(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);
            }

            public void AddGateWait(TimeSpan waited) => _gateWaited += waited;

            public void MarkGateTimedOut() => GateTimedOut = true;

            public void MarkGateFailed() => GateFailed = true;

            public void Stop() => Stopped = true;

            public void Dispose() => _deadline.Dispose();
        }

        private static readonly Regex PlaceholderPattern = new(@"\{\{\s*(\w+)\s*\}\}", RegexOptions.Compiled, TimeSpan.FromSeconds(1));

        /// <summary>The <c>{{name}}</c> placeholders of a text, sorted (a name used twice appears twice).</summary>
        public static List<string> GetPlaceholders(string? text) =>
            string.IsNullOrEmpty(text)
                ? new List<string>()
                : PlaceholderPattern.Matches(text).Select(m => m.Groups[1].Value).OrderBy(n => n, StringComparer.Ordinal).ToList();

        /// <summary>True when the translation keeps exactly the source's placeholders (order may change).</summary>
        public static bool PlaceholdersMatch(string? sourceText, string? translatedText) =>
            !string.IsNullOrWhiteSpace(translatedText) &&
            PlaceholderMask.GetTokens(sourceText).SequenceEqual(PlaceholderMask.GetTokens(translatedText));

        /// <summary>
        /// The legacy prompt: <see cref="LegacyInstruction"/> first, then the key-context line, the module line, the
        /// glossary block, the placeholder line and the fenced final block. Glossary lines are dropped from the end until
        /// everything before the final block is at most <see cref="TerminologyPromptBuilder.MaxPromptCharacters"/>.
        /// </summary>
        public static string GenerateSuggestTranslationContext(SuggestLanguageRequest request, string? glossaryContext = null)
        {
            ArgumentNullException.ThrowIfNull(request);
            var head = new List<string> { LegacyInstruction };
            var keyLine = TerminologyPromptBuilder.KeyContextLine(request.ElementDetailContext);
            if (keyLine != null)
                head.Add(keyLine);
            var moduleLine = TerminologyPromptBuilder.ModuleContextLine(request.ElementApplicationContext);
            if (moduleLine != null)
                head.Add(moduleLine);

            var tail = new List<string>();
            var placeholders = GetPlaceholders(request.SourceText).Distinct().Select(n => $"{{{{{n}}}}}").ToList();
            if (placeholders.Count > 0)
                tail.Add($"Keep these placeholders exactly as written, untranslated: {string.Join(", ", placeholders)}.");

            var glossaryLines = string.IsNullOrWhiteSpace(glossaryContext)
                ? new List<string>()
                : glossaryContext.Split('\n').Where(l => !string.IsNullOrWhiteSpace(l)).ToList();

            var context = RenderLegacyContext(head, glossaryLines, tail);
            while (context.Length > TerminologyPromptBuilder.MaxPromptCharacters && glossaryLines.Count > 0)
            {
                glossaryLines.RemoveAt(glossaryLines.Count - 1);
                context = RenderLegacyContext(head, glossaryLines, tail);
            }

            return context + TerminologyPromptBuilder.FinalLine(request);
        }

        private static string RenderLegacyContext(List<string> head, List<string> glossaryLines, List<string> tail)
        {
            var lines = new List<string>(head);
            if (glossaryLines.Count > 0)
            {
                lines.Add("");
                lines.AddRange(glossaryLines);
            }
            lines.AddRange(tail);
            return string.Join("\n", lines) + "\n";
        }

        /// <summary>
        /// The legacy glossary block: approved glossaries (no status counts as approved) whose name or a variant occurs
        /// in <paramref name="sourceText"/>, in the given order (key, module, global), at most
        /// <see cref="TerminologyPromptBuilder.MaxPromptGlossaries"/>, one sanitized line each with the approved translation
        /// for <paramref name="targetCulture"/> under the translate rule. Empty when nothing matches.
        /// </summary>
        public static string BuildGlossaryContext(List<Glossary> glossaries, string? targetCulture, string? sourceText)
        {
            if (glossaries == null || glossaries.Count == 0 || string.IsNullOrEmpty(sourceText))
                return string.Empty;

            var glossaryLines = new List<string>();
            foreach (var glossary in glossaries)
            {
                if (glossaryLines.Count >= TerminologyPromptBuilder.MaxPromptGlossaries)
                    break;
                if (glossary == null || !IsApproved(glossary) || !OccursIn(glossary, sourceText))
                    continue;

                var name = TerminologyPromptBuilder.Sanitize(glossary.Name);
                if (name.Length == 0)
                    continue;
                var line = $"Glossary: {name}";
                var type = TerminologyPromptBuilder.Sanitize(glossary.Type);
                if (type.Length > 0)
                    line += $", Type: {type}";
                var context = TerminologyPromptBuilder.Sanitize(glossary.Context, TerminologyPromptBuilder.MaxDefinitionCharacters);
                if (context.Length > 0)
                    line += $", Context: {context}";
                var translation = TerminologyPromptBuilder.Sanitize(ApprovedTranslation(glossary, targetCulture));
                if (translation.Length > 0)
                    line += $", Translation: \"{translation}\"";
                glossaryLines.Add(line);
            }

            return string.Join("\n", glossaryLines);
        }

        private static bool IsApproved(Glossary glossary)
        {
            GlossaryWireValues.TryParseStatus(glossary.Status, out var status);
            return status == GlossaryStatus.Approved;
        }

        private static bool OccursIn(Glossary glossary, string sourceText)
        {
            var comparison = glossary.CaseSensitive == true ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            return new[] { glossary.Name }.Concat(glossary.Variants ?? Enumerable.Empty<string>())
                .Any(term => !string.IsNullOrWhiteSpace(term) && sourceText.Contains(term.Trim(), comparison));
        }

        private static string? ApprovedTranslation(Glossary glossary, string? targetCulture)
        {
            GlossaryWireValues.TryParseRule(glossary.Rule, out var rule);
            var terminology = new EffectiveTerminology
            {
                Rule = rule,
                Translations = (glossary.Translations ?? new List<GlossaryTranslationDto>())
                    .Where(t => t != null)
                    .Select(t => new GlossaryTranslation { Language = t.Language ?? "", Value = t.Value ?? "", ForbiddenValues = t.ForbiddenValues ?? new List<string>() })
                    .ToList()
            };
            return terminology.ActiveTranslation(targetCulture);
        }

        /// <summary>
        /// Normalises a raw AI completion into a bare translation: removes a wrapping
        /// quote pair and a label the model may have echoed from the prompt
        /// ("Translation: Enviar", "German: Senden"). A colon belonging to the text itself
        /// ("Zeit: 09:30", "Delete the event:", "um 9:30 Uhr", "Remarque : …") is preserved: the
        /// text before the first colon is removed only when <paramref name="sourceText"/> contained
        /// no colon and that text is a label (see <see cref="IsEchoedLabel"/>).
        /// </summary>
        public static string FormatAiTextForSuggestTranslation(string? aiText, string? sourceText = null, string? destinationLanguage = null)
        {
            if (string.IsNullOrWhiteSpace(aiText))
            {
                return string.Empty;
            }

            var text = aiText.Trim();
            if (!(sourceText?.StartsWith('`') ?? false))
                text = StripWrappingFence(text);
            text = StripWrappingQuotes(text);

            var sourceHasColon = sourceText?.Contains(':') ?? false;
            if (!sourceHasColon && text.Contains(':'))
            {
                var parts = text.Split(':', 2);
                var body = StripWrappingQuotes(parts[1].Trim());

                if (!string.IsNullOrWhiteSpace(body) && IsEchoedLabel(parts[0], destinationLanguage))
                {
                    text = body;
                }
            }

            return text.Trim();
        }

        /// <summary>
        /// "Translation", "Translated text", "Translation to German", "Output", "Result", "Answer", "Response", or the
        /// destination language's name ("German", "German translation"), in any case and with optional wrapping quotes
        /// or markdown emphasis. Anything else before a colon is part of the translation.
        /// </summary>
        private static readonly Regex _echoedLabel = new(
            @"^(?:the\s+)?(?:translat(?:ion|ed)(?:\s+text)?(?:\s+(?:in|to|into)\s+[\p{L}\p{M} ()-]{1,60})?|output|result|answer|response)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

        /// <summary>True when the text before an answer's first colon is a label the model echoed, not translated text.</summary>
        public static bool IsEchoedLabel(string? prefix, string? destinationLanguage = null)
        {
            var label = (prefix ?? "").Trim().Trim('*', '_', '"', '\'').Trim();
            if (label.Length == 0)
                return false;
            if (_echoedLabel.IsMatch(label))
                return true;

            var language = destinationLanguage?.Trim();
            if (string.IsNullOrEmpty(language))
                return false;
            return string.Equals(label, language, StringComparison.OrdinalIgnoreCase)
                || string.Equals(label, language + " translation", StringComparison.OrdinalIgnoreCase);
        }

        private static readonly Regex _wrappingFence = new(@"^`{3,}\r?\n(?<inner>.*)\r?\n`{3,}$", RegexOptions.Singleline, TimeSpan.FromSeconds(1));

        /// <summary>Removes one fence line pair wrapping the whole answer (the prompt sends the source text fenced).</summary>
        private static string StripWrappingFence(string text)
        {
            var match = _wrappingFence.Match(text);
            return match.Success ? match.Groups["inner"].Value.Trim() : text;
        }

        /// <summary>
        /// Strips matching outer quote pairs only, so apostrophes belonging to the
        /// translation survive (l'hotel, aujourd'hui, dell'utente).
        /// </summary>
        private static string StripWrappingQuotes(string text)
        {
            while (text.Length > 1 &&
                   ((text[0] == '"' && text[^1] == '"') || (text[0] == '\'' && text[^1] == '\'')))
            {
                text = text[1..^1].Trim();
            }

            return text;
        }

        /// <summary>
        /// One request to Azure OpenAI (through the <see cref="ITranslationModelClient"/>, with today's single-item
        /// messages and no response format). Returns the answer, or null on failure with
        /// <see cref="AiCompletionRequest.Failure"/> set: retryable for 408, 429, 5xx and network errors, non-retryable for
        /// any other status, a content-filtered request, a 200 without usable content, and configuration errors. Rethrows
        /// <see cref="OperationCanceledException"/> when the request's token was cancelled, so the caller logs the timeout once.
        /// </summary>
        public virtual async Task<string> AiCompletion(AiCompletionRequest request)
        {
            var client = await CurrentModelClientAsync();
            var completion = await client.CompleteAsync(AiCompletionModel.SingleItemMessages(request.Message), request.Temperature, null,
                request.CancellationToken);

            if (completion.Error != null)
            {
                request.Failure = completion.Failure == ModelFailure.Retryable ? AiCallFailure.Retryable : AiCallFailure.NonRetryable;
                _logger.LogError(completion.Error, "AiCompletionCommandHandler: Exception occurred");
                return null!;
            }

            if (completion.Throttled)
            {
                request.RetryAfter = completion.RetryAfter;
                NoteThrottled(completion.RetryAfter ?? FailureRetryDelay);
                _logger.LogWarning("AiCompletion: Azure OpenAI throttled the request (429); Retry-After {RetryAfterMs} ms",
                    (long?)completion.RetryAfter?.TotalMilliseconds);
            }

            if (completion.Failure == ModelFailure.Retryable)
            {
                request.Failure = AiCallFailure.Retryable;
                return null!;
            }

            if (completion.StatusCode is null or HttpStatusCode.OK)
            {
                if (completion.Failure == null && completion.Text != null)
                    return completion.Text;

                // A 200 without usable content (none, a refusal, or a content-filter finish) is not retried.
                request.Failure = AiCallFailure.NonRetryable;
                _logger.LogWarning("AiCompletion: Azure OpenAI returned no content (finish reason {FinishReason}); not retried",
                    SafeCode(completion.FinishReason));
                return null!;
            }

            request.Failure = AiCallFailure.NonRetryable;
            _logger.LogWarning("AiCompletion: Azure OpenAI answered {StatusCode} ({ErrorCode}); not retried",
                completion.StatusCode, completion.ErrorCode ?? "none");
            return null!;
        }

        /// <summary>
        /// Resolution is on: <c>Ai:Provider</c> is <c>BlocksAgents</c>, a resolver is registered and no test set
        /// <see cref="ModelClient"/>. Otherwise every call uses <see cref="ModelClient"/>, exactly as before.
        /// </summary>
        private bool ResolvesModels => _usesBlocksAgents && !_modelClientSet;

        /// <summary>
        /// Resolves the model once for the current project and keeps it for every AI call of the caller's flow until the
        /// returned scope is disposed (one Translate All run, one bulk-translate event, one translate-one-key event).
        /// A no-op scope when resolution is off.
        /// </summary>
        public Task<IAsyncDisposable> BeginModelScopeAsync()
        {
            if (!ResolvesModels)
                return Task.FromResult<IAsyncDisposable>(NoModelScope.Instance);

            // Set here, before any await, so the change is made in the caller's flow and not only in an async method's.
            var choice = new ModelChoice();
            var scope = new ModelScope(_modelChoice, _modelChoice.Value);
            _modelChoice.Value = choice;
            return scope.OpenAsync(choice, ResolveModelClientAsync());
        }

        /// <summary>A new choice for a suggestion or batch run; null when resolution is off or the flow already has one.</summary>
        private async Task<ModelChoice?> NewModelChoiceAsync()
        {
            if (!ResolvesModels || _modelChoice.Value?.Client != null)
                return null;
            return new ModelChoice { Client = await ResolveModelClientAsync() };
        }

        /// <summary>The client for one AI request: the flow's choice, else one resolved for this request alone.</summary>
        private Task<ITranslationModelClient> CurrentModelClientAsync()
        {
            if (!ResolvesModels)
                return Task.FromResult(_modelClient);
            if (_modelChoice.Value?.Client is { } chosen)
                return Task.FromResult(chosen);
            return ResolveModelClientAsync();
        }

        /// <summary>
        /// The project's resolved model, or the Azure client when it did not resolve. Either way each request logs one
        /// Information line naming the path: never a key, a URL query or any text.
        /// </summary>
        private async Task<ITranslationModelClient> ResolveModelClientAsync()
        {
            TranslationModelResolution model;
            try
            {
                model = await _modelResolver!.ResolveAsync(BlocksContext.GetContext()?.TenantId ?? "");
            }
            catch (Exception ex)
            {
                // The resolver does not throw; should one ever do, the call still goes to Azure (logged as such below).
                model = TranslationModelResolution.Failure(TranslationModelCauses.StoreUnreachable, null, ex.GetType().Name);
            }

            if (!model.Succeeded)
                return new LoggedModelClient(_azureClient,
                    () => _logger.LogInformation("Localization AI call: path AzureFallback ({Cause})", model.Cause));

            return new LoggedModelClient(new BlocksAgentsTranslationModelClient(_httpClient, model, _timeProvider),
                () => _logger.LogInformation("Localization AI call: path BlocksAgents, provider {Provider}, model {ModelId} ({ModelName}), host {EndpointHost}",
                    model.Provider, model.ModelId, model.ModelName, model.EndpointHost));
        }

        /// <summary>The model chosen for a flow; <see cref="Client"/> is null until the job scope's resolution has ended.</summary>
        private sealed class ModelChoice
        {
            public ITranslationModelClient? Client { get; set; }
        }

        /// <summary>A job's model scope: restores the flow's earlier choice when disposed.</summary>
        private sealed class ModelScope(AsyncLocal<ModelChoice?> slot, ModelChoice? previous) : IAsyncDisposable
        {
            public async Task<IAsyncDisposable> OpenAsync(ModelChoice choice, Task<ITranslationModelClient> client)
            {
                choice.Client = await client;
                return this;
            }

            public ValueTask DisposeAsync()
            {
                // Not async, so the caller's flow (where the scope was opened) gets the earlier choice back.
                slot.Value = previous;
                return ValueTask.CompletedTask;
            }
        }

        private sealed class NoModelScope : IAsyncDisposable
        {
            public static readonly NoModelScope Instance = new();

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        /// <summary>Logs the path line, then sends the request: one line per request, retries included.</summary>
        private sealed class LoggedModelClient(ITranslationModelClient inner, Action logCall) : ITranslationModelClient
        {
            public Task<ModelCompletion> CompleteAsync(IReadOnlyList<ModelMessage> messages, double temperature, ModelJsonSchema? jsonSchema,
                CancellationToken cancellationToken)
            {
                logCall();
                return inner.CompleteAsync(messages, temperature, jsonSchema, cancellationToken);
            }
        }

        /// <summary><c>error.code</c> of an Azure error body, or <c>none</c>; never any other part of the body.</summary>
        internal static string ReadErrorCode(string? body)
        {
            if (string.IsNullOrWhiteSpace(body))
                return "none";
            try
            {
                return SafeCode(JObject.Parse(body).SelectToken("error.code")?.ToString());
            }
            catch (JsonException)
            {
                return "none";
            }
        }

        /// <summary>A short machine code (letters, digits, '_', '-', '.') for a log, or <c>none</c>.</summary>
        internal static string SafeCode(string? code)
        {
            if (string.IsNullOrWhiteSpace(code) || code.Length > 64 || !code.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.'))
                return "none";
            return code;
        }

        /// <summary>
        /// Azure Chat Completions URL from Mongo <c>blocks-secret-localization</c>
        /// / vault, with optional <c>AiCompletionUrl</c> local fallback.
        /// </summary>
        public string? ResolveAzureEndpoint() => _azureClient.ResolveAzureEndpoint();

        /// <summary>
        /// Encrypted Azure API key from Mongo / configuration first, then vault.
        /// Does not read <c>ChatGptEncryptedSecret</c>.
        /// </summary>
        public string? GetEncryptedSecret() => _azureClient.GetEncryptedSecret();

        /// <summary>
        /// AES unwrap key from Mongo / configuration first, then vault.
        /// Does not read <c>ChatGptEncryptionKey</c>.
        /// </summary>
        public string? GetEncryptionKey() => _azureClient.GetEncryptionKey();

        /// <summary>The localization <c>Salt</c>; see <see cref="AzureOpenAiTranslationModelClient.GetSalt"/>.</summary>
        public byte[] GetSalt() => _azureClient.GetSalt();

        internal static byte[]? TryDecodeBase64Salt(string saltText)
        {
            try
            {
                return Convert.FromBase64String(saltText.Trim());
            }
            catch (FormatException)
            {
                return null;
            }
        }

        public static string Decrypt(string encryptedText, string key, byte[] salt)
        {
            var cipherText = Convert.FromBase64String(encryptedText);

            using (var aesAlg = Aes.Create())
            {
                var keyDerivationFunction = new Rfc2898DeriveBytes(key, salt);
                aesAlg.Key = keyDerivationFunction.GetBytes(aesAlg.KeySize / 8);
                aesAlg.IV = keyDerivationFunction.GetBytes(aesAlg.BlockSize / 8);

                var decryptor = aesAlg.CreateDecryptor(aesAlg.Key, aesAlg.IV);

                string decryptedText;
                using (var msDecrypt = new System.IO.MemoryStream(cipherText))
                {
                    using (var csDecrypt = new CryptoStream(msDecrypt, decryptor, CryptoStreamMode.Read))
                    {
                        using (var srDecrypt = new System.IO.StreamReader(csDecrypt))
                        {
                            decryptedText = srDecrypt.ReadToEnd();
                        }
                    }
                }

                return decryptedText;
            }
        }

        public static HttpRequestMessage PrepareHttpRequest(string requestUrl, HttpMethod httpRequestType, object content = null)
        {
            var httpRequestMessage = new HttpRequestMessage
            {
                Method = httpRequestType,
                RequestUri = new Uri(requestUrl)
            };

            if (content != null)
            {
                var jsonContent = new StringContent((string)content, Encoding.UTF8, "application/json");

                httpRequestMessage.Content = jsonContent;
            }

            return httpRequestMessage;
        }

        public Task<RestResponse> MakeRequestAsync(HttpRequestMessage httpRequestMessage, string secret, CancellationToken cancellationToken = default) =>
            _azureClient.MakeRequestAsync(httpRequestMessage, secret, cancellationToken);

        /// <summary>Azure's <c>retry-after-ms</c>, else the standard Retry-After (seconds or a date); null when absent.</summary>
        public static TimeSpan? ReadRetryAfter(HttpResponseMessage response, DateTimeOffset now)
        {
            if (response.Headers.TryGetValues("retry-after-ms", out var values) &&
                double.TryParse(values.FirstOrDefault(), NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) && ms > 0)
            {
                return TimeSpan.FromMilliseconds(ms);
            }

            var retryAfter = response.Headers.RetryAfter;
            if (retryAfter?.Delta is { } delta && delta > TimeSpan.Zero)
                return delta;
            if (retryAfter?.Date is { } date && date > now)
                return date - now;
            return null;
        }

        public static void ApplyApiKeyHeader(HttpRequestMessage httpRequestMessage, string secret)
        {
            httpRequestMessage.Headers.Remove("Authorization");
            httpRequestMessage.Headers.Remove("api-key");
            httpRequestMessage.Headers.TryAddWithoutValidation("api-key", secret);
        }

    }
}
