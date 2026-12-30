namespace Localization.DomainService.Services
{
    /// <summary>
    /// The size limits of a batched auto-translation call (Translate All and bulk translate with glossary enforcement
    /// on). All batching code reads the batch size and the character guard from here only.
    /// </summary>
    public static class TranslationBatching
    {
        /// <summary>
        /// Most (key, language) items in one AI call. Chosen by the 2026-12-10 quality check over batch sizes from 10
        /// to 100: 10 and 15 were not better; above 20 was not faster and was worse; about 14 times fewer calls and
        /// about 5 times faster on the sample.
        /// </summary>
        public const int KeysPerAiCall = 20;

        /// <summary>
        /// Most source characters (<see cref="string.Length"/> of the source texts, key context not counted) in one
        /// AI call. A key whose source text is longer goes through the single-item path on its own.
        /// </summary>
        public const int MaxSourceCharactersPerCall = 6000;
    }
}
