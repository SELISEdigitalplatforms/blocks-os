using Localization.DomainService.Services;
using Localization.DomainService.Services.UilmStorage;
using Localization.DomainService.Shared.Entities;
using System.Linq.Expressions;

namespace Localization.DomainService.Repositories
{
    /// <param name="Ids">The matching ItemIds.</param>
    /// <param name="DuplicatesTruncated">With the duplicates filter: the duplicate list hit its cap, so the IDs are incomplete.</param>
    public record MatchingKeyIds(List<string> Ids, bool DuplicatesTruncated);

    /// <param name="Done">Distinct batches finished so far (a redelivered batch counts once).</param>
    /// <param name="Failed">Of those, batches whose latest outcome is a failure.</param>
    /// <param name="Completed">The operation's completion was already claimed (<c>CompletedAt</c> is set).</param>
    /// <param name="Skipped">Sum of the batches' skipped keys (changed or deleted while translating), one value per batch.</param>
    /// <param name="NotTranslated">Sum of the batches' keys left partly untranslated (answer not sent or empty), one value per batch.</param>
    public record BulkTranslateProgress(int Done, int Failed, bool Completed, int Skipped = 0, int NotTranslated = 0);

    /// <summary>Snapshots returned by atomic deletes, and per-ID failures.</summary>
    public record BulkKeyDeleteResult(List<BlocksLanguageKey> Deleted, Dictionary<string, string> Errors);

    public interface IKeyRepository
    {
        Task SaveKeyAsync(BlocksLanguageKey key);

        /// <summary>
        /// Replaces the stored key with the same <c>_id</c>. With <paramref name="upsert"/> a key deleted meanwhile is
        /// written again. Returns false when nothing matched and nothing was inserted. A rename onto a pair another key
        /// holds fails with the unique index's duplicate-key error where that index exists.
        /// </summary>
        Task<bool> ReplaceKeyByIdAsync(BlocksLanguageKey key, bool upsert);
        Task<BlocksLanguageKey> GetKeyByNameAsync(string KeyName, string moduleId);
        /// <summary>The stored keys among the requested KeyName + ModuleId pairs, in one query.</summary>
        Task<List<BlocksLanguageKey>> GetKeysByNameAndModuleAsync(IReadOnlyCollection<(string KeyName, string ModuleId)> keys);
        /// <summary>
        /// Sets only GlossaryIds, LastUpdateDate and (with <paramref name="setGlossaryViolations"/>) GlossaryViolations
        /// on the stored key with the same <c>_id</c> (ItemId). False when no key matched.
        /// </summary>
        Task<bool> SetGlossaryIdsAsync(BlocksLanguageKey key, bool setGlossaryViolations);
        /// <summary>One unordered bulk write; returns the entries the database rejected (the others are stored).</summary>
        Task<IReadOnlyList<KeyBulkSaveError>> BulkSaveKeysAsync(IReadOnlyList<KeyBulkSave> saves);
        Task<GetKeysQueryResponse> GetAllKeysAsync(GetKeysRequest request);
        Task<List<Key>> GetAllKeysByModuleAsync(string moduleId);
        Task<bool> SaveNewUilmFiles(List<UilmFile> uilmfiles);
        Task<long> DeleteOldUilmFiles(List<UilmFile> uilmfiles);
        /// <summary>The module/language row to serve: the highest <c>Version</c> wins, legacy rows (no version) last.</summary>
        Task<UilmFile> GetUilmFile(GetUilmFileRequest request);
        Task<UilmFile> GetUilmFile(GetUilmFileRequestForClient request);
        /// <summary>
        /// For each module/language matching the optional exact filters, the row <see cref="GetUilmFile(GetUilmFileRequest)"/>
        /// would serve, without its content, with its file's state in the <c>UilmStoredFiles</c> ledger. Unsorted.
        /// </summary>
        Task<List<UilmManifestRow>> GetUilmManifestRowsAsync(string? moduleName, string? language);
        /// <summary>Every row of the module, legacy rows included.</summary>
        Task<List<UilmFile>> GetUilmFilesOfModuleAsync(string moduleName);
        /// <summary>
        /// Replaces (or inserts) the row with the pointer's deterministic id, only when the stored row has no
        /// version or a lower one.
        /// </summary>
        Task<UilmFilePointerWrite> ReplaceUilmFilePointerAsync(UilmFile pointer);
        /// <summary>Deletes the module/language rows other than <paramref name="keepId"/> (legacy duplicates).</summary>
        Task DeleteUilmFileDuplicatesAsync(string moduleName, string language, string keepId);
        /// <summary>
        /// Deletes the module's rows whose language is not in <paramref name="languages"/> and whose version is null or
        /// below <paramref name="olderThanVersion"/>, and returns the rows actually deleted. Each row is deleted with the
        /// version condition, so a row replaced meanwhile by a newer pointer is kept and not returned.
        /// </summary>
        Task<List<UilmFile>> DeleteUilmFilesOfOtherLanguagesAsync(string moduleName, IReadOnlyCollection<string> languages, int olderThanVersion);
        /// <summary>
        /// Deletes the rows of <paramref name="moduleName"/> (ordinal) whose <c>PublishedAt</c> is missing or before
        /// <paramref name="publishedBefore"/>, legacy rows included, and returns the rows deleted with only <c>Id</c>,
        /// <c>ModuleName</c>, <c>Language</c> and <c>FileId</c>. A row a concurrent publish replaced after the read is kept.
        /// </summary>
        Task<List<UilmFile>> DeleteUilmFilesOfModuleAsync(string moduleName, DateTime publishedBefore);
        /// <summary>As <see cref="DeleteUilmFilesOfModuleAsync"/>, for the rows of <paramref name="language"/> in every module.</summary>
        Task<List<UilmFile>> DeleteUilmFilesOfLanguageAsync(string language, DateTime publishedBefore);
        /// <summary>
        /// Deletes at most <paramref name="limit"/> rows whose module name is not in <paramref name="moduleNames"/>, whose
        /// version is null or below <paramref name="olderThanVersion"/> and whose <c>PublishedAt</c> is missing or before
        /// <paramref name="publishedBefore"/>. Returns the rows deleted, as <see cref="DeleteUilmFilesOfModuleAsync"/>.
        /// </summary>
        Task<List<UilmFile>> DeleteUilmFilesOfOtherModulesAsync(IReadOnlyCollection<string> moduleNames, int olderThanVersion, DateTime publishedBefore, int limit);
        /// <summary>The number of rows <see cref="DeleteUilmFilesOfOtherModulesAsync"/> would still delete.</summary>
        Task<long> CountUilmFilesOfOtherModulesAsync(IReadOnlyCollection<string> moduleNames, int olderThanVersion, DateTime publishedBefore);
        /// <summary>
        /// Confirms the pointer for a publish run: sets its <c>Version</c> to <paramref name="version"/> when it is null or lower, leaving every other
        /// field unchanged. Returns false when the row is missing or already at that version or above.
        /// </summary>
        Task<bool> ConfirmUilmFilePointerVersionAsync(string pointerId, int version);
        /// <summary>The subset of <paramref name="fileIds"/> that some <c>UilmFiles</c> row still points at.</summary>
        Task<HashSet<string>> GetReferencedUilmFileIdsAsync(IReadOnlyCollection<string> fileIds);
        /// <summary>
        /// Up to <paramref name="limit"/> module/language groups, in order, that have a row with <c>Content</c> and no
        /// file in the tenant's <c>UilmStoredFiles</c> ledger (no <c>FileId</c>, or one the ledger doesn't know).
        /// </summary>
        Task<List<UilmFileGroup>> GetUilmBackfillGroupsAsync(int limit);
        /// <summary>
        /// Writes the backfill pointer only while <paramref name="served"/> is still what the reader serves: the same
        /// row with the same <c>Version</c> and <c>FileId</c>, or, for a legacy row with another id, while no row with
        /// the pointer's id has a version or a file. False when a publish or another run changed the group meanwhile.
        /// </summary>
        Task<bool> ReplaceUilmFileFromBackfillAsync(UilmFile served, UilmFile pointer);
        /// <summary>The tenant's rows by state (#349 H10, H12).</summary>
        Task<UilmFileCounts> CountUilmFilesAsync();
        /// <summary>
        /// Rows whose <c>FileId</c> is <c>Live</c> in the ledger and that have a <c>ContentHash</c>, with
        /// (<paramref name="withContent"/>) or without <c>Content</c>, in id order after <paramref name="afterId"/>.
        /// <c>Content</c> itself is not loaded.
        /// </summary>
        Task<List<UilmFile>> GetUilmFilesWithLiveFileAsync(bool withContent, string? afterId, int limit);
        /// <summary>Removes <c>Content</c> while the row still has the same <c>FileId</c> and <c>ContentHash</c>.</summary>
        Task<bool> RemoveUilmFileContentAsync(UilmFile row);
        /// <summary>Writes <c>Content</c> while the row still has the same <c>FileId</c> and <c>ContentHash</c> and no content.</summary>
        Task<bool> RestoreUilmFileContentAsync(UilmFile row, string content);
        Task<Key> GetByIdAsync(string itemId);
        Task DeleteAsync(string itemId);
        Task<bool> HasKeysInModuleAsync(string moduleId);
        Task MoveKeysAsync(IReadOnlyCollection<string> itemIds, string targetModuleId);
        Task DeleteKeysAsync(IReadOnlyCollection<string> itemIds);

        /// <summary>Atomically removes each ID and returns only keys actually deleted, with per-ID failures.</summary>
        Task<BulkKeyDeleteResult> DeleteKeysWithSnapshotsAsync(IReadOnlyCollection<string> itemIds);

        /// <summary>
        /// The ItemIds of at most <paramref name="limit"/> keys matching the Key/Gets filter, reading ItemId only.
        /// Paging fields of the filter are ignored. Throws <see cref="KeyListException"/> QUERY_TIMEOUT (503) past
        /// the key list time limit.
        /// </summary>
        Task<MatchingKeyIds> GetMatchingKeyIdsAsync(GetKeysRequest filter, int limit);

        /// <summary>
        /// Records one finished batch of a split bulk translate under its operation id as the entry
        /// <c>Batches.&lt;batchId&gt;</c>, atomically, and returns the totals so far. A redelivered batch overwrites its
        /// own entry (latest outcome wins) and never changes <c>Done</c>. The entry also stores the batch's
        /// <paramref name="skipped"/> and <paramref name="notTranslated"/> key counts, so the totals count a redelivered
        /// batch once. Also starts the tenant's TTL index check.
        /// </summary>
        /// <exception cref="ArgumentException"><paramref name="batchId"/> is empty, contains '.' or starts with '$'.</exception>
        Task<BulkTranslateProgress> RecordBulkTranslateBatchAsync(string operationId, string batchId, bool succeeded, int skipped, int notTranslated);

        /// <summary>
        /// Claims the completion of a split bulk translate: sets <c>CompletedAt</c> and <c>CompletedBy</c> =
        /// <paramref name="claimId"/> only while <c>CompletedAt</c> is unset. True when this call set it, or when the
        /// stored <c>CompletedBy</c> already equals <paramref name="claimId"/> (a retry of a claim whose write was
        /// applied but whose reply was lost); false when another claimant holds it (or the document does not exist).
        /// Concurrent claimers with different claim ids succeed exactly once.
        /// </summary>
        /// <param name="operationId">The bulk translate operation.</param>
        /// <param name="claimId">One id per claimant (delivery), reused across that claimant's retries.</param>
        Task<bool> TryCompleteBulkTranslateAsync(string operationId, string claimId);

        /// <summary>The keys with these ItemIds, in one query; missing IDs are left out.</summary>
        Task<List<BlocksLanguageKey>> GetKeysByIdsAsync(IReadOnlyCollection<string> itemIds);

        /// <summary>
        /// Pulls the glossary id from GlossaryIds and the glossary's entries from GlossaryViolations of every key
        /// in the tenant, in one update. Returns the modified count.
        /// </summary>
        Task<long> RemoveGlossaryIdFromKeysAsync(string glossaryId);

        Task SetGlossaryViolationsAsync(string keyId, List<KeyGlossaryViolation> violations);

        /// <summary>
        /// One page of keys for the glossary re-check, ordered by ItemId after <paramref name="afterItemId"/>, with
        /// only ItemId, ModuleId, GlossaryIds, Resources, GlossaryViolations and LastUpdateDate loaded. A null scope selects every key.
        /// </summary>
        Task<List<BlocksLanguageKey>> GetKeysForGlossaryRecheckAsync(GlossaryRecheckKeyScope? scope, string? afterItemId, int pageSize);

        /// <summary>
        /// Sets GlossaryViolations ($set, nothing else) of each key in one unordered bulk write, skipping keys whose
        /// LastUpdateDate changed since they were read. Returns the modified count.
        /// </summary>
        Task<long> SetGlossaryViolationsManyAsync(IReadOnlyList<GlossaryViolationUpdate> updates);

        /// <summary>Tagged key count, one page of tagged keys, their module ids and the count of keys with violations of the glossary.</summary>
        Task<GlossaryKeyUsage> GetGlossaryKeyUsageAsync(string glossaryId, int pageNumber, int pageSize);

        /// <summary>
        /// Keys the glossary applies to: every key for a global glossary; otherwise keys tagged with it, keys in its
        /// modules and keys with stored violations of it.
        /// </summary>
        Task<long> CountKeysAffectedByGlossaryAsync(string glossaryId, bool isGlobal, IReadOnlyCollection<string> moduleIds);

        /// <summary>
        /// Removes GlossaryIds entries that reference no existing glossary, in batches. Returns the number of
        /// entries removed (or that would be removed, with <paramref name="dryRun"/>).
        /// </summary>
        Task<long> RemoveStaleGlossaryIdsAsync(IReadOnlyCollection<string> existingGlossaryIds, bool dryRun, int batchSize = 200);

        /// <summary>
        /// Removes GlossaryViolations entries whose glossary no longer exists, in batches. Returns the number of
        /// entries removed (or that would be removed, with <paramref name="dryRun"/>).
        /// </summary>
        Task<long> RemoveStaleGlossaryViolationsAsync(IReadOnlyCollection<string> existingGlossaryIds, bool dryRun, int batchSize = 200);

        /// <summary>
        /// One Translate All page: up to <paramref name="size"/> full keys ordered by ItemId (<c>_id</c>) ascending,
        /// after <paramref name="afterItemId"/> when given, of <paramref name="moduleId"/> when given. Keyset paging
        /// stays stable while the job rewrites the keys it pages over.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="size"/> is outside 1..<see cref="KeyRepository.MaxKeyPageSize"/>.</exception>
        Task<List<BlocksLanguageKey>> GetUilmResourceKeysAfterAsync(string? afterItemId, int size, string? moduleId);
        Task<long?> UpdateUilmResourceKeysForChangeAll(List<BlocksLanguageKey> uilmResourceKeys);

        /// <summary>
        /// The guarded write-back of a translation job, in one unordered bulk write: each key is updated only while
        /// its LastUpdateDate is still the one read (never inserted), setting Resources, IsPartiallyTranslated, a
        /// fresh LastUpdateDate and, for its <see cref="TranslatedKeyWrite.ViolationCultures"/> only, its glossary
        /// violations. ModuleId and KeyName are not set. Duplicates by ItemId: the last wins. When not every key
        /// matched, one read-back classifies each key as written or skipped. An empty list makes no database call.
        /// </summary>
        Task<TranslatedKeysWriteResult> UpdateTranslatedKeysAsync(IReadOnlyList<TranslatedKeyWrite> writes);
        Task<T> GetUilmResourceKey<T>(Expression<Func<BlocksLanguageKey, bool>> expression);
        Task<BlocksLanguageKey> GetUilmResourceKey(Expression<Func<BlocksLanguageKey, bool>> expression, string tenantId);
        Task InsertUilmResourceKeys(IEnumerable<BlocksLanguageKey> entities);
        Task InsertUilmResourceKeys(IEnumerable<BlocksLanguageKey> entities, string tenantId);
        Task<(long upsertedCount, long modifiedCount)> UpsertResourceKeysWithMergeAsync(IEnumerable<BlocksLanguageKey> entities, string? tenantId = null);
        Task UpdateBulkUilmApplications(List<BlocksLanguageModule> uilmApplicationsToBeUpdated, string organizationId, bool isExternal, string clientTenantId);
        Task<bool> UpdateKeysCountOfAppAsync(string appId, bool isExternal, string tenantId, string organizationId);    
        Task InsertUilmApplications(List<BlocksLanguageModule> uilmApplicationsToBeInserted, string clientTenantId);
        Task InsertUilmApplications(IEnumerable<BlocksLanguageModule> entities);

        /// <summary>
        /// Inserts new keys; a key another writer created meanwhile (rejected by the unique key index) is
        /// merged into that row instead. Returns the keys that were merged rather than inserted.
        /// </summary>
        Task<List<BlocksLanguageKey>> InsertOrMergeResourceKeysAsync(List<BlocksLanguageKey> keys);

        /// <summary>
        /// Inserts new modules, skipping any whose name another writer took meanwhile (rejected by the unique
        /// module-name index). Returns the skipped modules.
        /// </summary>
        Task<List<BlocksLanguageModule>> InsertModulesSkippingTakenNamesAsync(List<BlocksLanguageModule> modules);
        Task<List<T>> GetUilmApplications<T>(Expression<Func<BlocksLanguageModule, bool>> expression);
        Task<List<BlocksLanguageKey>> GetUilmResourceKeys(Expression<Func<BlocksLanguageKey, bool>> expression, string tenantId);

        /// <summary>
        /// The stored keys of an import: exactly the keys of the given (module id, key name) pairs, never a key of one
        /// pair's module with another pair's name. Queried <see cref="Services.Import.UilmImportLimits.LookupChunkSize"/>
        /// pairs at a time, each query an <c>$or</c> of <c>{ ModuleId, KeyName: { $in } }</c> per module, with only the
        /// fields the import compares and the timeline keeps: ItemId, ModuleId, KeyName, Resources, Routes,
        /// IsPartiallyTranslated, CreateDate and LastUpdateDate.
        /// </summary>
        Task<List<BlocksLanguageKey>> GetKeysForImportAsync(IReadOnlyCollection<(string ModuleId, string KeyName)> pairs);

        /// <summary>
        /// As <see cref="GetKeysForImportAsync"/>, with only ItemId, ModuleId, KeyName and LastUpdateDate: what an import's
        /// review fingerprint is computed from.
        /// </summary>
        Task<List<BlocksLanguageKey>> GetKeyVersionsForImportAsync(IReadOnlyCollection<(string ModuleId, string KeyName)> pairs);

        /// <summary>
        /// The update of one chunk of imported keys, in one unordered bulk write: by ItemId, upserting, setting the same
        /// fields as <see cref="UpdateUilmResourceKeys"/> (GlossaryViolations only when not null). Returns the modified
        /// count. An empty list makes no database call.
        /// </summary>
        Task<long> UpdateImportedKeysAsync(IReadOnlyCollection<BlocksLanguageKey> keys);

        /// <summary>
        /// Sets NumberOfKeys of the given modules as <see cref="UpdateKeysCountOfAppAsync"/> does for each of them, with
        /// one aggregate (counts grouped by AppId; 0 for a module with no key) and one unordered bulk write per target
        /// collection. An empty list makes no database call.
        /// </summary>
        Task UpdateKeysCountOfAppsAsync(IReadOnlyCollection<string> appIds, bool isExternal, string tenantId, string organizationId);
        Task<List<T>> GetUilmResourceKeys<T>(Expression<Func<BlocksLanguageKey, bool>> expression);
        Task<BlocksLanguage> GetLanguageSettingAsync(string clientTenantId);
        Task<List<BlocksLanguage>> GetAllLanguagesAsync(string clientTenantId);
        Task<Dictionary<string, long>> DeleteCollectionsAsync(List<string> collections);
        Task SaveUilmExportedFileAsync(UilmExportedFile exportedFile);
        Task<GetUilmExportedFilesQueryResponse> GetUilmExportedFilesAsync(GetUilmExportedFilesRequest request);
        /// <summary>One export record of the current tenant, as stored (no effective status applied).</summary>
        Task<UilmExportedFile?> GetUilmExportedFileAsync(string fileId);
        /// <summary>
        /// Sets the outcome fields of <paramref name="finished"/> on its record if that record is still in progress.
        /// False when no such record matched (already finished, or missing).
        /// </summary>
        Task<bool> FinishUilmExportedFileAsync(UilmExportedFile finished);
        /// <summary>The keys of the given modules (all when empty) last updated within the inclusive range, with only the fields an export writes, read in batches.</summary>
        Task<List<BlocksLanguageKey>> GetUilmResourceKeysForExportAsync(IReadOnlyCollection<string>? moduleIds, DateTime? startDate, DateTime? endDate);
        Task<List<Key>> GetKeysByKeyNamesAsync(string[] keyNames, string? moduleId = null);
    }
}
