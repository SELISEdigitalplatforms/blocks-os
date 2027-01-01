namespace Localization.DomainService.Repositories
{
    /// <summary>
    /// One key a translation job writes back. <see cref="ReadLastUpdateDate"/> is the key's LastUpdateDate when the
    /// job read it: the write only lands while the stored key still has it, so a save, move or delete made while the
    /// AI calls ran wins. <see cref="ViolationCultures"/> are the cultures whose glossary violations this run
    /// replaced, recomputed or removed (empty when none): only their stored violations are replaced.
    /// </summary>
    public record TranslatedKeyWrite(BlocksLanguageKey Key, DateTime ReadLastUpdateDate, IReadOnlyCollection<string> ViolationCultures);

    /// <summary>
    /// The outcome of a guarded translation write. <see cref="WriteTime"/> is the LastUpdateDate stored on every
    /// written key (UTC, whole milliseconds); default when nothing was sent.
    /// </summary>
    public record TranslatedKeysWriteResult(IReadOnlyList<string> WrittenIds, IReadOnlyList<string> SkippedIds, DateTime WriteTime);

    /// <summary>
    /// One key an import updates (spec F6): the key with its merged values, and <see cref="ExpectedLastUpdateDate"/>, the
    /// stored LastUpdateDate the merge was built from. The update lands only while the stored key still has it.
    /// </summary>
    public record ImportedKeyUpdate(BlocksLanguageKey Key, DateTime ExpectedLastUpdateDate);
}
