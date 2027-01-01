namespace Localization.DomainService.Repositories
{
    /// <summary>
    /// One key of a bulk save. A <see cref="GlossaryIdsOnly"/> save only sets GlossaryIds, LastUpdateDate and, with
    /// <see cref="SetGlossaryViolations"/>, GlossaryViolations on the stored key with the same <c>_id</c>; any other
    /// save replaces the key.
    /// A replacement matches the stored key by <c>_id</c> when <see cref="MatchById"/> is set, otherwise by KeyName and
    /// ModuleId. Either way it is an upsert. By <c>_id</c> it updates an existing key (which may be renamed or moved) or,
    /// for a key marked new with a fresh id, can only insert, so the unique key index refuses a concurrent duplicate.
    /// </summary>
    public record KeyBulkSave(BlocksLanguageKey Key, bool GlossaryIdsOnly, bool SetGlossaryViolations, bool MatchById = false);

    /// <summary>
    /// A bulk save entry the database rejected, by its index in the request. <see cref="IsConflict"/>: a guarded write
    /// found the key changed or deleted (D1).
    /// </summary>
    public record KeyBulkSaveError(int Index, bool IsDuplicateKey, string Message, bool IsConflict = false);
}
