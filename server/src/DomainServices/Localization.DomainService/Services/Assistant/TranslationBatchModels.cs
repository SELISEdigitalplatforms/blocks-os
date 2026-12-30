namespace Localization.DomainService.Services
{
    /// <summary>The answers of <see cref="IAssistantService.SuggestTranslations"/> and what the batching did.</summary>
    public sealed class BatchSuggestionResult
    {
        /// <summary>One result per query, in query order, shaped as <see cref="IAssistantService.SuggestTranslation"/>'s.</summary>
        public IReadOnlyList<SuggestionResult> Results { get; init; } = Array.Empty<SuggestionResult>();

        /// <summary>Counters for the job log; kept in memory only.</summary>
        public BatchSuggestionStats Stats { get; init; } = new();
    }

    /// <summary>Per-job batching counters and per-batch events (counts, positions and codes only, never text).</summary>
    public sealed class BatchSuggestionStats
    {
        /// <summary>Batches built and sent (each is one first AI call, retries aside).</summary>
        public int Batches { get; set; }

        /// <summary>AI requests made for batches and correction batches, retries included.</summary>
        public int BatchCalls { get; set; }

        /// <summary>Correction batches sent.</summary>
        public int CorrectionBatches { get; set; }

        /// <summary>Items that took the single-item path, by reason (<see cref="TranslationBatchReasons"/>).</summary>
        public Dictionary<string, int> SinglePathItems { get; } = new(StringComparer.Ordinal);

        /// <summary>One entry per batch fallback reason and per failed batch.</summary>
        public List<TranslationBatchEvent> Events { get; } = new();

        internal void AddSinglePath(string reason, int count = 1)
        {
            if (count <= 0) return;
            SinglePathItems[reason] = SinglePathItems.GetValueOrDefault(reason) + count;
        }

        internal void Add(BatchSuggestionStats other)
        {
            Batches += other.Batches;
            BatchCalls += other.BatchCalls;
            CorrectionBatches += other.CorrectionBatches;
            foreach (var (reason, count) in other.SinglePathItems)
                AddSinglePath(reason, count);
            Events.AddRange(other.Events);
        }
    }

    /// <summary>
    /// What happened to (some of) a batch's items: a fallback to the single-item path, or a failure that leaves them
    /// not translated. <see cref="QueryIndexes"/> are positions in the <see cref="IAssistantService.SuggestTranslations"/>
    /// input; the caller maps them to key ids for its log.
    /// </summary>
    public sealed record TranslationBatchEvent(string Reason, bool IsFailure, int BatchSize, IReadOnlyList<int> QueryIndexes, string? ErrorCode = null);

    /// <summary>The reason codes of the job log.</summary>
    public static class TranslationBatchReasons
    {
        // Items sent one at a time before any batch.
        public const string LongSource = "long_source";
        public const string MatchingFailed = "matching_failed";
        public const string SharedPart = "shared_part";

        // A batch answer that cannot be used for some or all items: those go one at a time.
        public const string BadJson = "bad_json";
        public const string NoContent = "no_content";
        public const string IndexOutOfRange = "index_out_of_range";
        public const string Index = "index";
        public const string Empty = "empty";
        public const string Placeholders = "placeholders";
        public const string ContentFilter = "content_filter";
        public const string Length = "length";

        // A failed batch call: its items are not translated, with no single-item call.
        public const string NoSlot = "no_slot";
        public const string Retries = "retries";
        public const string Budget = "budget";
        public const string NonRetryable = "non_retryable";
    }
}
