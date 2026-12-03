using Blocks.Genesis;
using ClosedXML.Excel;
using CsvHelper;
using CsvHelper.Configuration;
using DomainService.Storage;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Services.UilmStorage;
using Localization.DomainService.Shared;
using Localization.DomainService.Shared.Entities;
using Localization.DomainService.Shared.Events;
using Localization.DomainService.Shared.Utilities;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using Newtonsoft.Json;
using StorageDriver;
using System.Globalization;
using System.Linq.Expressions;
using System.Text;
using System.Xml.Linq;

namespace Localization.DomainService.Services
{
    public partial class KeyManagementService : IKeyManagementService
    {
        private readonly IKeyRepository _keyRepository;
        private readonly IKeyTimelineRepository _keyTimelineRepository;
        private readonly ILanguageFileGenerationHistoryRepository _languageFileGenerationHistoryRepository;
        private readonly IValidator<Key> _validator;
        private readonly ILogger<KeyManagementService> _logger;
        private readonly ILanguageManagementService _languageManagementService;
        private readonly IModuleManagementService _moduleManagementService;
        private readonly IMessageClient _messageClient;
        private readonly IAssistantService _assistantService;
        private readonly IStorageDriverService _storageDriverService;
        private readonly IServiceProvider _serviceProvider;
        private readonly StorageHelper _storageHelperService;
        private readonly INotificationService _notificationService;
        private readonly IGlossaryRepository _glossaryRepository;

        private BaseBlocksCommand _blocksBaseCommand;
        private static string CurrentTenantId => BlocksContext.GetContext()?.TenantId
            ?? throw new InvalidOperationException("A tenant context is required to save a key.");
        private const string DateTimeFormat = "yyyyMMddHHmmss";
        private const string ItemIdErrorKey = "ItemId";
        private const string SystemUserId = "System";

        private const string ItemIdColumn = "ItemId";
        private const string ModuleIdColumn = "ModuleId";
        private const string ModuleColumn = "Module";
        private const string KeyNameColumn = "KeyName";

        public KeyManagementService(
            IKeyRepository keyRepository,
            IKeyTimelineRepository keyTimelineRepository,
            ILanguageFileGenerationHistoryRepository languageFileGenerationHistoryRepository,
            IValidator<Key> validator,
            ILogger<KeyManagementService> logger,
            ILanguageManagementService languageManagementService,
            IModuleManagementService moduleManagementService,
            IMessageClient messageClient,
            IAssistantService assistantService,
            IStorageDriverService storageDriverService,
            StorageHelper storageHelperService,
            IServiceProvider serviceProvider,
            INotificationService notificationService,
            IGlossaryRepository glossaryRepository
            )
        {
            _keyRepository = keyRepository;
            _keyTimelineRepository = keyTimelineRepository;
            _languageFileGenerationHistoryRepository = languageFileGenerationHistoryRepository;
            _validator = validator;
            _logger = logger;
            _languageManagementService = languageManagementService;
            _moduleManagementService = moduleManagementService;
            _messageClient = messageClient;
            _assistantService = assistantService;
            _storageDriverService = storageDriverService;
            _storageHelperService = storageHelperService;
            _serviceProvider = serviceProvider;
            _notificationService = notificationService;
            _glossaryRepository = glossaryRepository;
        }

        /// <summary>Writes a publish's files (Storage or content only); registered in every host.</summary>
        private IUilmFilePublisher UilmFilePublisher => _serviceProvider.GetRequiredService<IUilmFilePublisher>();

        public async Task<ApiResponse> SaveKeyAsync(Key key)
        {
            var validationResult = await _validator.ValidateAsync(key);

            if (!validationResult.IsValid)
                return new ApiResponse(string.Empty, validationResult.Errors);

            try
            {
                await EnsureUniqueIndexesForWriteAsync();

                var (target, byId, collision) = await ResolveKeyTargetAsync(key);
                if (IsMove(target, key) && !await ModuleExistsAsync(key.ModuleId))
                {
                    // A move into a module that does not exist; nothing is written.
                    return new ApiResponse(string.Empty, [ModuleNotFoundFailure()]);
                }

                if (collision)
                {
                    // A rename or move onto a pair another key holds; nothing is written.
                    return new ApiResponse(string.Empty, [DuplicateKeyFailure()]);
                }

                var isNewKey = target == null;
                // MapIntoRepoKey changes the stored object it is given, so the timeline needs a copy taken first.
                var previousKey = target == null ? null : DeepCopy(target);
                var repoKey = MapIntoRepoKey(key, target, await ExistingGlossaryIdsAsync(key.GlossaryIds));
                var violationsRecomputed = await RecomputeGlossaryViolationsAsync(repoKey);
                await WriteSavedKeyAsync(key, repoKey, isNewKey, byId, violationsRecomputed);
                await PublishSavedKeyAsync(key, previousKey, repoKey);

                // Create timeline entry
                if (isNewKey)
                {
                    await CreateKeyTimelineEntryAsync(null, repoKey, LogFromConstants.KeyCreate);
                }
                else
                {
                    await CreateKeyTimelineEntryAsync(previousKey, repoKey, LogFromConstants.KeySave);
                }
            }
            catch (Exception ex) when (DuplicateKeyRetry.IsDuplicateKey(ex))
            {
                // The unique index caught a concurrent save of the same new key; answer as the validator would.
                // User-supplied names stay out of the log; the response carries the details.
                // The exception is not logged because its message repeats the duplicate KeyName and ModuleId.
#pragma warning disable S6667
                _logger.LogWarning("A key save was rejected by the unique key index");
#pragma warning restore S6667
                return new ApiResponse(string.Empty, [DuplicateKeyFailure()]);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error while saving BlocksLanguage {ErrorMessage} : {StackTrace}", ex.Message, ex.StackTrace);
                return new ApiResponse(ex.Message);
            }

            return new ApiResponse();
        }

        /// <summary>Writes a single save's key, choosing the write by how the stored key was resolved.</summary>
        private async Task WriteSavedKeyAsync(Key key, BlocksLanguageKey repoKey, bool isNewKey, bool byId, bool violationsRecomputed)
        {
            if (isNewKey)
            {
                if (key.IsNewKey)
                    // Insert-only: the filter is the key's fresh _id, which matches no stored row, so a concurrent
                    // create of the same pair can never be overwritten; the unique key index refuses it instead.
                    await _keyRepository.ReplaceKeyByIdAsync(repoKey, upsert: true);
                else
                    // Not marked new but not found (for example deleted meanwhile): today's name-filtered upsert.
                    await _keyRepository.SaveKeyAsync(repoKey);
                return;
            }

            if (key.GlossaryIdsOnly == true && await _keyRepository.SetGlossaryIdsAsync(repoKey, violationsRecomputed))
            {
                // Tags only, set on the resolved key by its _id, so a concurrent rename is kept.
                return;
            }

            if (byId)
                // Named by ItemId: by _id, so a rename or move updates this key; an upsert re-creates it if it was
                // deleted meanwhile.
                await _keyRepository.ReplaceKeyByIdAsync(repoKey, upsert: true);
            else
                // Found by name: the name-filtered upsert as before SPEC3. By _id it would write this copy over a
                // concurrent rename of the key.
                await _keyRepository.SaveKeyAsync(repoKey);
        }

        /// <summary>Sends a single save's publish event when it asks for one; a moved key is also published in its previous module.</summary>
        private async Task PublishSavedKeyAsync(Key key, BlocksLanguageKey? previousKey, BlocksLanguageKey repoKey)
        {
            if (key.ShouldPublish != true) return;

            var request = new GenerateUilmFilesRequest
            {
                Guid = key.ItemId,
                ModuleId = key.ModuleId,
                ProjectKey = BlocksContext.GetContext().TenantId??""
            };
            await SendGenerateUilmFilesEvent(request);

            // A moved key must also drop out of its previous module's files.
            if (previousKey != null && previousKey.ModuleId != repoKey.ModuleId)
            {
                await SendGenerateUilmFilesEvent(new GenerateUilmFilesRequest
                {
                    Guid = Guid.NewGuid().ToString(),
                    ModuleId = previousKey.ModuleId,
                    ProjectKey = BlocksContext.GetContext()?.TenantId ?? ""
                });
            }
        }

        /// <summary>
        /// The stored key a single save updates: the one with the request's <c>ItemId</c> for an existing key
        /// (<c>IsNewKey</c> false), otherwise the one with the request's KeyName and ModuleId; null for a new key.
        /// <c>ById</c> is true when the key was found by its <c>ItemId</c>. <c>Collision</c> is true when a rename or
        /// move would land on a pair another key holds, or when a new key's pair was created by a concurrent save after
        /// validation.
        /// At most one id read and one name read.
        /// </summary>
        private async Task<(BlocksLanguageKey? Target, bool ById, bool Collision)> ResolveKeyTargetAsync(Key key)
        {
            BlocksLanguageKey? byId = null;
            if (!key.IsNewKey && !string.IsNullOrWhiteSpace(key.ItemId))
            {
                // The request tenant's database only, so an ItemId of another tenant is never found.
                byId = (await _keyRepository.GetKeysByIdsAsync(new[] { key.ItemId }))?.FirstOrDefault();
            }

            if (byId == null)
            {
                var byName = await _keyRepository.GetKeyByNameAsync(key.KeyName, key.ModuleId);
                // A new key never updates a stored one. The validator already refused an existing pair; finding one
                // now means a concurrent save created it in between, which is the same duplicate. (A save that
                // passes this read and still races is refused by the insert-only write and the unique index.)
                return key.IsNewKey && byName != null ? (null, false, true) : (byName, false, false);
            }

            if (key.GlossaryIdsOnly == true || IsSamePair(byId, key))
            {
                return (byId, true, false);
            }

            var holder = await _keyRepository.GetKeyByNameAsync(key.KeyName, key.ModuleId);
            return (byId, true, holder != null && holder.ItemId != byId.ItemId);
        }

        private static bool IsSamePair(BlocksLanguageKey stored, Key key) =>
            stored.KeyName == key.KeyName && stored.ModuleId == key.ModuleId;

        /// <summary>True when the save moves the stored key to another module (a tag-only save never moves it).</summary>
        private static bool IsMove(BlocksLanguageKey? stored, Key key) =>
            stored != null && key.GlossaryIdsOnly != true && stored.ModuleId != key.ModuleId;

        private async Task<bool> ModuleExistsAsync(string moduleId) =>
            (await _moduleManagementService.GetModulesAsync(moduleId))?.Count > 0;

        public const string ModuleNotFoundMessage = "Module does not exist.";

        private static ValidationFailure ModuleNotFoundFailure() => new(nameof(Key.ModuleId), ModuleNotFoundMessage);

        /// <summary>
        /// The module ids of the tenant, read at most once per bulk save and only when an entry moves a key.
        /// </summary>
        private sealed class ModuleLookup(IModuleManagementService modules)
        {
            private Task<HashSet<string>>? _moduleIds;

            public async Task<bool> ExistsAsync(string moduleId) =>
                (await (_moduleIds ??= LoadAsync())).Contains(moduleId);

            private async Task<HashSet<string>> LoadAsync() =>
                ((await modules.GetModulesAsync(null)) ?? new List<BlocksLanguageModule>())
                    .Select(module => module.ItemId)
                    .ToHashSet(StringComparer.Ordinal);
        }

        private static BlocksLanguageKey DeepCopy(BlocksLanguageKey key) =>
            JsonConvert.DeserializeObject<BlocksLanguageKey>(JsonConvert.SerializeObject(key))!;

        /// <summary>
        /// Ensures the tenant's unique key and module indexes before a write, waiting at most
        /// <see cref="LocalizationUniquenessRepository.EnsureWaitCap"/>. Never fails the write; skipped in hosts
        /// that register no uniqueness repository.
        /// </summary>
        private async Task EnsureUniqueIndexesForWriteAsync()
        {
            var tenantId = BlocksContext.GetContext()?.TenantId;
            var uniqueness = _serviceProvider?.GetService<ILocalizationUniquenessRepository>();
            if (uniqueness == null || string.IsNullOrEmpty(tenantId)) return;

            try
            {
                await uniqueness.EnsureForWriteAsync(tenantId, LocalizationUniquenessRepository.EnsureWaitCap);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Unique indexes could not be ensured before a key save");
            }
        }

        public const int SaveKeysBatchSize = 500;

        /// <param name="Identity">The stored key's id for an existing key, or the requested pair for a new one.</param>
        /// <param name="FinalPair">The KeyName and ModuleId the key has after this save.</param>
        /// <param name="MatchById">Written by <c>_id</c>: an existing key named by its ItemId (which may be renamed or
        /// moved) or a key marked new. A stored key found by name is written by name, as before SPEC3.</param>
        private sealed record PlannedKeySave(int Index, Key Key, BlocksLanguageKey? PreviousKey, BlocksLanguageKey RepoKey, bool GlossaryIdsOnly,
            string Identity, (string KeyName, string ModuleId) FinalPair, bool MatchById);

        public async Task<ApiResponse> SaveKeysAsync(List<Key> keys)
        {
            if (keys == null || !keys.Any())
            {
                return new ApiResponse("Keys list cannot be null or empty.");
            }

            var errors = new string?[keys.Count];
            var bulkOperationId = Guid.NewGuid().ToString();
            var existingGlossaryIds = await LoadExistingGlossaryIdsAsync(keys.SelectMany(k => k.GlossaryIds ?? new List<string>()));
            await EnsureUniqueIndexesForWriteAsync();

            // The last entry for a stored key (or, for a new key, for its KeyName + ModuleId) is the one stored; an
            // earlier one counts as saved. Two different keys ending at the same pair: the later entry is refused.
            var planned = new Dictionary<string, PlannedKeySave>(StringComparer.Ordinal);
            var claimedPairs = new Dictionary<(string KeyName, string ModuleId), string>();
            var modules = new ModuleLookup(_moduleManagementService);
            foreach (var chunk in Enumerable.Range(0, keys.Count).Chunk(SaveKeysBatchSize))
            {
                foreach (var save in await PlanKeySavesAsync(keys, chunk, existingGlossaryIds, modules, errors))
                {
                    MergePlannedKeySave(save, planned, claimedPairs, errors);
                }
            }

            var saves = planned.Values.OrderBy(save => save.Index).ToList();
            var violationsRecomputed = await RecomputeGlossaryViolationsAsync(saves.Select(save => save.RepoKey).ToList());
            var savedToPublish = new List<PlannedKeySave>();
            for (var start = 0; start < saves.Count; start += SaveKeysBatchSize)
            {
                var batch = saves.Skip(start).Take(SaveKeysBatchSize).ToList();
                await WriteKeySavesAsync(batch, violationsRecomputed.Skip(start).Take(batch.Count).ToList(), errors, bulkOperationId, savedToPublish);
            }
            await SendModulePublishEventsAsync(savedToPublish, errors);

            var errorLines = errors.Where(error => error != null).ToList();
            _logger.LogInformation("Bulk save completed. Success: {SuccessCount}, Errors: {ErrorCount}", keys.Count - errorLines.Count, errorLines.Count);

            if (errorLines.Any())
            {
                var errorMessage = string.Format("Bulk save completed with {0} errors out of {1} keys:\n{2}", errorLines.Count, keys.Count, string.Join("\n", errorLines));
                return new ApiResponse(errorMessage);
            }

            return new ApiResponse();
        }

        /// <summary>
        /// Adds one planned entry of a bulk save to the saves planned so far. The last entry for a key is the one
        /// stored; an entry ending at a pair another key already claimed is refused with an error line.
        /// </summary>
        private static void MergePlannedKeySave(PlannedKeySave save, Dictionary<string, PlannedKeySave> planned,
            Dictionary<(string KeyName, string ModuleId), string> claimedPairs, string?[] errors)
        {
            if (save.Key.GlossaryIdsOnly == true && planned.TryGetValue(save.Identity, out var earlier) && earlier.Key.GlossaryIdsOnly != true)
            {
                // A tag-only entry after a full save of the same key keeps that save's resources.
                earlier.RepoKey.GlossaryIds = save.RepoKey.GlossaryIds;
                return;
            }

            if (claimedPairs.TryGetValue(save.FinalPair, out var owner) && owner != save.Identity)
            {
                var duplicate = DuplicateKeyFailure();
                errors[save.Index] = KeyErrorLine(save.Key, $"{duplicate.PropertyName}: {duplicate.ErrorMessage}");
                return;
            }

            if (planned.TryGetValue(save.Identity, out var replaced) && replaced.FinalPair != save.FinalPair
                && claimedPairs.TryGetValue(replaced.FinalPair, out var replacedOwner) && replacedOwner == save.Identity)
            {
                claimedPairs.Remove(replaced.FinalPair);
            }

            claimedPairs[save.FinalPair] = save.Identity;
            planned[save.Identity] = save;
        }

        /// <summary>
        /// Validates one chunk of a bulk save against one read of its stored keys and maps the valid keys.
        /// Error lines go into <paramref name="errors"/> at the key's index.
        /// </summary>
        private async Task<List<PlannedKeySave>> PlanKeySavesAsync(List<Key> keys, int[] chunk, HashSet<string>? existingGlossaryIds, ModuleLookup modules, string?[] errors)
        {
            var planned = new List<PlannedKeySave>();
            List<BlocksLanguageKey> stored;
            Dictionary<string, BlocksLanguageKey> storedById;
            try
            {
                (stored, storedById) = await ReadStoredKeysForChunkAsync(keys, chunk);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error while reading {KeyCount} keys for a bulk save: {ErrorMessage}", chunk.Length, ex.Message);
                foreach (var i in chunk) errors[i] = KeyErrorLine(keys[i], ex.Message);
                return planned;
            }
            var storedByName = stored
                .GroupBy(k => (k.KeyName, k.ModuleId))
                .ToDictionary(g => g.Key, g => g.First());

            foreach (var index in chunk)
            {
                var key = keys[index];
                try
                {
                    var save = await PlanKeySaveAsync(index, key, storedByName, storedById, existingGlossaryIds, modules, errors);
                    if (save != null) planned.Add(save);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error while saving Key '{KeyName}' in Module '{ModuleId}': {ErrorMessage}", key.KeyName, key.ModuleId, ex.Message);
                    errors[index] = KeyErrorLine(key, ex.Message);
                }
            }
            return planned;
        }

        /// <summary>
        /// One read of a bulk chunk's stored keys by KeyName and ModuleId, and one by id for the entries that name
        /// an existing key.
        /// </summary>
        private async Task<(List<BlocksLanguageKey> Stored, Dictionary<string, BlocksLanguageKey> StoredById)> ReadStoredKeysForChunkAsync(List<Key> keys, int[] chunk)
        {
            var stored = await _keyRepository.GetKeysByNameAndModuleAsync(chunk.Select(i => (keys[i].KeyName, keys[i].ModuleId)).Distinct().ToList());

            // One id read per chunk, for entries that name an existing key.
            var ids = chunk.Where(i => IdentifiesExistingKey(keys[i])).Select(i => keys[i].ItemId!).Distinct(StringComparer.Ordinal).ToList();
            var storedById = ids.Count == 0
                ? new Dictionary<string, BlocksLanguageKey>(StringComparer.Ordinal)
                : ((await _keyRepository.GetKeysByIdsAsync(ids)) ?? new List<BlocksLanguageKey>())
                    .GroupBy(k => k.ItemId, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            return (stored, storedById);
        }

        /// <summary>
        /// Validates and maps one bulk entry against its chunk's stored keys. Returns null, with an error line in
        /// <paramref name="errors"/> at <paramref name="index"/>, when the entry is refused.
        /// </summary>
        private async Task<PlannedKeySave?> PlanKeySaveAsync(int index, Key key,
            Dictionary<(string KeyName, string ModuleId), BlocksLanguageKey> storedByName, Dictionary<string, BlocksLanguageKey> storedById,
            HashSet<string>? existingGlossaryIds, ModuleLookup modules, string?[] errors)
        {
            storedByName.TryGetValue((key.KeyName, key.ModuleId), out var holder);
            BlocksLanguageKey? storedKey = null;
            if (IdentifiesExistingKey(key)) storedById.TryGetValue(key.ItemId!, out storedKey);
            var foundById = storedKey != null;
            storedKey ??= holder;

            var validationErrors = await ValidateInBulkAsync(key, holder != null);
            if (validationErrors.Count > 0)
            {
                errors[index] = KeyErrorLine(key, string.Join("; ", validationErrors));
                return null;
            }

            if (IsMove(storedKey, key) && !await modules.ExistsAsync(key.ModuleId))
            {
                errors[index] = KeyErrorLine(key, $"{nameof(Key.ModuleId)}: {ModuleNotFoundMessage}");
                return null;
            }

            var glossaryIdsOnly = storedKey != null && key.GlossaryIdsOnly == true;
            // A rename or move is checked against the names stored before the batch, never against other
            // entries' new names, so swaps and chains onto a stored name are refused.
            if (storedKey != null && !glossaryIdsOnly && !IsSamePair(storedKey, key) && holder != null && holder.ItemId != storedKey.ItemId)
            {
                var duplicate = DuplicateKeyFailure();
                errors[index] = KeyErrorLine(key, $"{duplicate.PropertyName}: {duplicate.ErrorMessage}");
                return null;
            }

            var previousKey = storedKey == null ? null : DeepCopy(storedKey);
            var repoKey = MapIntoRepoKey(key, storedKey, KeepExistingGlossaryIds(key.GlossaryIds, existingGlossaryIds));
            var identity = storedKey != null ? "id:" + storedKey.ItemId : "new:" + key.ModuleId + "\u0000" + key.KeyName;
            return new PlannedKeySave(index, key, previousKey, repoKey, glossaryIdsOnly,
                identity, (repoKey.KeyName, repoKey.ModuleId),
                // A key named by its ItemId is replaced by its _id; a key marked new is written by its fresh
                // _id, which can only insert, so a concurrent create of the same pair is refused, never
                // overwritten. A key found by name is written by name, so a concurrent rename is not undone.
                MatchById: foundById || (storedKey == null && key.IsNewKey));
        }

        private static bool IdentifiesExistingKey(Key key) => !key.IsNewKey && !string.IsNullOrWhiteSpace(key.ItemId);

        /// <summary>
        /// The validator's failures for a bulk entry, with the IsNewKey rule checked against the stored keys
        /// already read for the chunk instead of one read per key.
        /// </summary>
        private async Task<List<string>> ValidateInBulkAsync(Key key, bool exists)
        {
            var isNewKey = key.IsNewKey;
            key.IsNewKey = false;
            ValidationResult validationResult;
            try
            {
                validationResult = await _validator.ValidateAsync(key);
            }
            finally
            {
                key.IsNewKey = isNewKey;
            }

            var failures = validationResult.Errors.Select(e => $"{e.PropertyName}: {e.ErrorMessage}").ToList();
            if (isNewKey && exists) failures.Add($"{nameof(Key.IsNewKey)}: {DuplicateKeyMessage}");
            return failures;
        }

        /// <summary>
        /// Sends one publish event per module that has keys saved with <c>ShouldPublish</c>, each with a new
        /// generation id. When a send fails, every one of those keys of the module gets an error line; their
        /// timeline entries were already written with the save.
        /// </summary>
        private async Task SendModulePublishEventsAsync(List<PlannedKeySave> savedToPublish, string?[] errors)
        {
            // A moved key is published in its previous module as well, so that module's files drop it.
            var byModule = savedToPublish
                .SelectMany(save => new[] { save.Key.ModuleId, save.PreviousKey?.ModuleId }
                    .Where(moduleId => moduleId != null)
                    .Distinct()
                    .Select(moduleId => (ModuleId: moduleId!, Save: save)))
                .GroupBy(entry => entry.ModuleId, entry => entry.Save);
            foreach (var module in byModule)
            {
                try
                {
                    await SendGenerateUilmFilesEvent(new GenerateUilmFilesRequest
                    {
                        Guid = Guid.NewGuid().ToString(),
                        ModuleId = module.Key,
                        ProjectKey = BlocksContext.GetContext().TenantId ?? ""
                    });
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error while queueing the publish of Module '{ModuleId}' after a bulk save: {ErrorMessage}", module.Key, ex.Message);
                    foreach (var save in module) errors[save.Index] = KeyErrorLine(save.Key, ex.Message);
                }
            }
        }

        private async Task WriteKeySavesAsync(List<PlannedKeySave> batch, List<bool> violationsRecomputed, string?[] errors, string bulkOperationId, List<PlannedKeySave> savedToPublish)
        {
            IReadOnlyList<KeyBulkSaveError> failures;
            try
            {
                failures = await _keyRepository.BulkSaveKeysAsync(batch
                    .Select((save, i) => new KeyBulkSave(save.RepoKey, save.GlossaryIdsOnly, violationsRecomputed[i], save.MatchById))
                    .ToList());
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error while saving {KeyCount} keys in bulk: {ErrorMessage}", batch.Count, ex.Message);
                foreach (var save in batch) errors[save.Index] = KeyErrorLine(save.Key, ex.Message);
                return;
            }

            var failed = RecordWriteFailures(batch, failures, errors);

            for (var i = 0; i < batch.Count; i++)
            {
                if (failed.Contains(i)) continue;
                var save = batch[i];
                if (save.Key.ShouldPublish == true)
                {
                    savedToPublish.Add(save);
                }
                try
                {
                    await CreateBulkKeyTimelineEntryAsync(save.PreviousKey, save.RepoKey, bulkOperationId);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error while saving Key '{KeyName}' in Module '{ModuleId}': {ErrorMessage}", save.Key.KeyName, save.Key.ModuleId, ex.Message);
                    errors[save.Index] = KeyErrorLine(save.Key, ex.Message);
                }
            }
        }

        private HashSet<int> RecordWriteFailures(List<PlannedKeySave> batch, IReadOnlyList<KeyBulkSaveError> failures, string?[] errors)
        {
            var failed = new HashSet<int>();
            foreach (var failure in failures)
            {
                var save = batch[failure.Index];
                failed.Add(failure.Index);
                if (failure.IsDuplicateKey)
                {
                    var duplicate = DuplicateKeyFailure();
                    errors[save.Index] = KeyErrorLine(save.Key, $"{duplicate.PropertyName}: {duplicate.ErrorMessage}");
                }
                else
                {
                    errors[save.Index] = KeyErrorLine(save.Key, failure.Message);
                }
            }
            if (failures.Any(f => f.IsDuplicateKey))
            {
                // User-supplied names stay out of the log; the response carries the details.
#pragma warning disable S6667
                _logger.LogWarning("A key save was rejected by the unique key index");
#pragma warning restore S6667
            }
            if (failures.Any(f => !f.IsDuplicateKey))
                _logger.LogError("Bulk save: {FailedCount} keys could not be written", failures.Count(f => !f.IsDuplicateKey));
            return failed;
        }

        private static string KeyErrorLine(Key key, string message) => $"Key '{key.KeyName}' in Module '{key.ModuleId}': {message}";

        private async Task CreateBulkKeyTimelineEntryAsync(BlocksLanguageKey? previousKey, BlocksLanguageKey? repoKey, string bulkOperationId)
        {
            if (repoKey == null)
            {
                return;
            }

            if (previousKey == null)
            {
                await CreateKeyTimelineEntryAsync(null, repoKey, LogFromConstants.KeyBulkCreate, bulkOperationId);
            }
            else
            {
                await CreateKeyTimelineEntryAsync(previousKey, repoKey, LogFromConstants.KeyBulkSave, bulkOperationId);
            }
        }

        /// <summary>The glossary repository, when this host registers one (tests and older hosts may not).</summary>
        private IGlossaryRepository? GlossaryRepository => _serviceProvider?.GetService<IGlossaryRepository>();

        /// <summary>
        /// The requested glossary ids that still exist, de-duplicated. A client holding a cached list cannot tag a key
        /// with a deleted glossary (for example a save racing the delete's untagging).
        /// </summary>
        private async Task<List<string>?> ExistingGlossaryIdsAsync(List<string>? ids) =>
            KeepExistingGlossaryIds(ids, await LoadExistingGlossaryIdsAsync(ids));

        /// <summary>The ids among <paramref name="ids"/> that exist, or null when there is nothing to look up.</summary>
        private async Task<HashSet<string>?> LoadExistingGlossaryIdsAsync(IEnumerable<string>? ids)
        {
            var requested = ids?.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToList();
            var repository = GlossaryRepository;
            if (requested is not { Count: > 0 } || repository == null) return null;

            return (await repository.GetStoredByIdsAsync(requested))
                .Select(g => g.ItemId)
                .ToHashSet(StringComparer.Ordinal);
        }

        private static List<string>? KeepExistingGlossaryIds(List<string>? ids, HashSet<string>? existing)
        {
            var requested = ids?.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToList();
            if (requested is not { Count: > 0 } || existing == null) return requested ?? ids;
            return requested.Where(existing.Contains).ToList();
        }

        /// <summary>The terminology service, when this host registers one (tests and older hosts may not).</summary>
        private IGlossaryTerminologyService? TerminologyService => _serviceProvider?.GetService<IGlossaryTerminologyService>();

        /// <summary>
        /// With glossary enforcement on, replaces the key's stored glossary violations with ones recomputed from
        /// its saved translations (matcher and validator only, no AI). With it off, or if the check fails, the
        /// stored violations are left as they are: no client sends them, so a save never clears them.
        /// </summary>
        private async Task<bool> RecomputeGlossaryViolationsAsync(BlocksLanguageKey repoKey)
        {
            var terminology = TerminologyService;
            if (terminology?.IsEnforcementEnabled != true) return false;

            try
            {
                var violations = await terminology.ComputeKeyViolationsAsync(repoKey);
                if (violations == null) return false;
                repoKey.GlossaryViolations = violations;
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not recompute glossary violations for key {ItemId}; stored violations kept", repoKey.ItemId);
                return false;
            }
        }

        /// <summary>
        /// <see cref="RecomputeGlossaryViolationsAsync(BlocksLanguageKey)"/> for a bulk save: one language-setting read
        /// and one matcher. Returns, per key, whether its violations were replaced.
        /// </summary>
        private async Task<List<bool>> RecomputeGlossaryViolationsAsync(List<BlocksLanguageKey> repoKeys)
        {
            var recomputed = repoKeys.Select(_ => false).ToList();
            var terminology = TerminologyService;
            if (terminology?.IsEnforcementEnabled != true || repoKeys.Count == 0) return recomputed;

            try
            {
                var violations = await terminology.ComputeKeyViolationsAsync(repoKeys);
                if (violations == null) return recomputed;
                for (var i = 0; i < repoKeys.Count && i < violations.Count; i++)
                {
                    if (violations[i] == null) continue;
                    repoKeys[i].GlossaryViolations = violations[i];
                    recomputed[i] = true;
                }
                var failed = recomputed.Count(r => !r);
                if (failed > 0)
                    _logger.LogWarning("Could not recompute glossary violations for {KeyCount} keys; stored violations kept", failed);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not recompute glossary violations for {KeyCount} keys; stored violations kept", repoKeys.Count);
            }
            return recomputed;
        }

        // GlossaryViolations is deliberately not copied from the request: no client sends it, so the stored
        // value survives a save (flag off) or is recomputed (flag on). ItemId, CreateDate and TenantId of a stored key are kept.
        private static BlocksLanguageKey MapIntoRepoKey(Key key, BlocksLanguageKey? repoKey, List<string>? glossaryIds)
        {
            if (repoKey == null)
                repoKey = new BlocksLanguageKey { ItemId = Guid.NewGuid().ToString(), CreateDate = DateTime.UtcNow, TenantId = CurrentTenantId };
            else if (key.GlossaryIdsOnly == true)
            {
                repoKey.LastUpdateDate = DateTime.UtcNow;
                repoKey.GlossaryIds = glossaryIds;
                return repoKey;
            }

            repoKey.LastUpdateDate = DateTime.UtcNow;
            repoKey.KeyName = key.KeyName;
            repoKey.ModuleId = key.ModuleId;
            repoKey.Resources = key.Resources;
            repoKey.IsPartiallyTranslated = key.IsPartiallyTranslated;
            repoKey.Routes = key.Routes;
            repoKey.GlossaryIds = glossaryIds;
            repoKey.Context = key.Context;

            return repoKey;
        }

        public async Task<GetKeysQueryResponse> GetKeysAsync(GetKeysRequest query)
        {
            return await _keyRepository.GetAllKeysAsync(query);
        }

        // Same property and message as KeyValidator's key-pair rule, so the failure looks the
        // same whether the validator or the unique index catches it.
        public const string DuplicateKeyMessage = "KeyName and ModuleId combination must not already exist for this key.";

        private static ValidationFailure DuplicateKeyFailure() => new(nameof(Key.IsNewKey), DuplicateKeyMessage);

        public async Task<GetDuplicateSummaryResponse> GetDuplicateSummaryAsync()
        {
            return await _serviceProvider.GetRequiredService<ILocalizationUniquenessRepository>()
                .GetDuplicateSummaryAsync(CurrentTenantId);
        }

        public async Task<EnforceUniquenessResponse> EnforceUniquenessAsync()
        {
            return await _serviceProvider.GetRequiredService<ILocalizationUniquenessRepository>()
                .EnsureUniqueIndexesAsync(CurrentTenantId);
        }

        public async Task<GetKeysByKeyNamesResponse> GetKeysByKeyNamesAsync(GetKeysByKeyNamesRequest request)
        {
            if (request.KeyNames == null || request.KeyNames.Length == 0)
            {
                return new GetKeysByKeyNamesResponse { ErrorMessage = "KeyNames must not be empty." };
            }

            try
            {
                var keys = await _keyRepository.GetKeysByKeyNamesAsync(request.KeyNames, request.ModuleId);
                return new GetKeysByKeyNamesResponse { Keys = keys };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving keys by key names.");
                return new GetKeysByKeyNamesResponse { ErrorMessage = "An error occurred while retrieving keys." };
            }
        }

        public async Task<GetUilmExportedFilesQueryResponse> GetUilmExportedFilesAsync(GetUilmExportedFilesRequest request)
        {
            return await _keyRepository.GetUilmExportedFilesAsync(request);
        }

        public async Task<GetKeyTimelineQueryResponse> GetKeyTimelineAsync(GetKeyTimelineRequest query)
        {
            return await _keyTimelineRepository.GetKeyTimelineAsync(query);
        }

        public async Task<GetLocalizationTimelineResponse> GetLocalizationTimelineAsync(GetLocalizationTimelineRequest query)
        {
            return await _keyTimelineRepository.GetLocalizationTimelineAsync(query);
        }

        public async Task<GetKeyTimelineQueryResponse> GetTimelineByOperationIdAsync(GetTimelineByOperationIdRequest query)
        {
            return await _keyTimelineRepository.GetTimelineByOperationIdAsync(query);
        }

        public async Task<Key?> GetAsync(GetKeyRequest request)
        {
            var key = await _keyRepository.GetByIdAsync(request.ItemId);
            return key;
        }

        public const int DefaultSuggestedGlossaries = 5;
        public const int MaxSuggestedGlossaries = 20;

        /// <summary>
        /// Glossaries found in the key's default-language text (the whole-word matcher over every glossary of
        /// the tenant) that are not tagged on the key, not global, not linked to its module and not Deprecated.
        /// </summary>
        public async Task<GetSuggestedGlossariesResponse> GetSuggestedGlossariesAsync(GetSuggestedGlossariesRequest request)
        {
            var response = new GetSuggestedGlossariesResponse();

            var terminology = TerminologyService;
            if (terminology == null)
            {
                _logger.LogWarning("GetSuggestedGlossaries: no glossary terminology service is registered");
                return response;
            }

            var key = await _keyRepository.GetByIdAsync(request.ItemId);
            if (key?.Resources == null || key.Resources.Length == 0)
                return response;

            var maxResults = request.MaxResults <= 0 ? DefaultSuggestedGlossaries : Math.Min(request.MaxResults, MaxSuggestedGlossaries);
            var ids = await terminology.SuggestGlossaryIdsAsync(key, maxResults);
            if (ids.Count == 0)
                return response;

            var byId = (await _glossaryRepository.GetByIdsAsync(ids))
                .Where(g => g.ItemId != null)
                .ToDictionary(g => g.ItemId!, StringComparer.Ordinal);
            response.SuggestedGlossaries = ids.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
            return response;
        }

        public async Task<BaseMutationResponse> DeleteAsync(DeleteKeyRequest request)
        {
            _logger.LogInformation("Deleting Key start");

            var key = await _keyRepository.GetByIdAsync(request.ItemId);
            if (key == null)
            {
                _logger.LogInformation("Deleting Key end -- Key not found");

                return new BaseMutationResponse
                {
                    IsSuccess = false,
                    Errors = new Dictionary<string, string>
                    {
                        { ItemIdErrorKey, "Key not found" }
                    }
                };
            }

            // Create timeline entry before deletion
            BlocksLanguageKey? repoKey = null;
            try
            {
                // Get the repository key for timeline before deletion
                repoKey = await _keyRepository.GetKeyByNameAsync(key.KeyName, key.ModuleId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to get key data for timeline before deletion {KeyId}: {Error}", key.ItemId, ex.Message);
            }

            await _keyRepository.DeleteAsync(request.ItemId);

            // Create timeline entry after successful deletion � CurrentData is null since the key is deleted
            if (repoKey != null)
            {
                try
                {
                    await CreateKeyTimelineEntryAsync(repoKey, null, LogFromConstants.KeyDelete, entityId: repoKey.ItemId);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to create timeline entry for deleted Key {KeyId}: {Error}", key.ItemId, ex.Message);
                }
            }

            _logger.LogInformation("Deleting Key end -- Success");
            return new BaseMutationResponse { IsSuccess = true };
        }

        public async Task<BulkKeyActionResponse> DeleteKeysAsync(DeleteKeysRequest request)
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var isFilterForm = request.Filter != null;
            var itemIds = isFilterForm
                ? await ResolveBulkKeyTargetAsync(request.Filter!, request.ExcludedItemIds, request.ExpectedCount ?? 0)
                : request.ItemIds.Distinct().ToList();

            // Filter values are user content; only the form and the counts are logged.
            _logger.LogInformation("Bulk deleting Keys start. Form: {Form}, Count: {Count}", isFilterForm ? "filter" : "ids", itemIds.Count);

            var errors = new Dictionary<string, string>();
            var bulkOperationId = Guid.NewGuid().ToString();
            var tenantId = BlocksContext.GetContext()?.TenantId ?? "";

            foreach (var batch in itemIds.Chunk(BulkKeyTarget.DeleteBatchSize))
            {
                try
                {
                    var result = await _keyRepository.DeleteKeysWithSnapshotsAsync(batch);
                    foreach (var (itemId, message) in result.Errors) errors[itemId] = message;
                    if (result.Deleted.Count > 0)
                        await CreateBulkDeleteTimelineEntriesAsync(result.Deleted, bulkOperationId, tenantId);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error while bulk deleting a batch of {Count} Keys: {Error}", batch.Length, ex.Message);
                    foreach (var itemId in batch.Where(id => !errors.ContainsKey(id)))
                    {
                        errors[itemId] = ex.Message;
                    }
                }
            }

            _logger.LogInformation("Bulk deleting Keys end. Form: {Form}, Count: {Count}, Errors: {ErrorCount}, Duration: {DurationMs} ms",
                isFilterForm ? "filter" : "ids", itemIds.Count, errors.Count, stopwatch.ElapsedMilliseconds);

            return new BulkKeyActionResponse
            {
                IsSuccess = errors.Count == 0,
                Errors = errors.Count == 0 ? null : errors,
                MatchedCount = itemIds.Count
            };
        }

        private async Task CreateBulkDeleteTimelineEntriesAsync(List<BlocksLanguageKey> deletedKeys, string bulkOperationId, string tenantId)
        {
            try
            {
                var context = BlocksContext.GetContext();
                var timelines = deletedKeys.Select(key => new KeyTimeline
                {
                    EntityId = key.ItemId,
                    PreviousData = key,
                    CurrentData = null,
                    LogFrom = LogFromConstants.KeyBulkDelete,
                    UserId = context?.UserId ?? SystemUserId,
                    CreateDate = DateTime.UtcNow,
                    LastUpdateDate = DateTime.UtcNow,
                    OperationId = bulkOperationId
                }).ToList();

                await _keyTimelineRepository.BulkSaveKeyTimelinesAsync(timelines, tenantId);
            }
            catch (Exception ex)
            {
                // The keys are already deleted; a timeline failure must not report them as failed.
                _logger.LogError(ex, "Failed to create timeline entries for {Count} bulk deleted Keys: {Error}", deletedKeys.Count, ex.Message);
            }
        }

        /// <summary>
        /// The keys a filter-form bulk action acts on: the keys matching <paramref name="filter"/> minus
        /// <paramref name="excludedIds"/>, refused when over <see cref="BulkKeyTarget.MaxKeys"/> or when they no
        /// longer number <paramref name="expectedCount"/>.
        /// </summary>
        private async Task<List<string>> ResolveBulkKeyTargetAsync(GetKeysRequest filter, IReadOnlyCollection<string>? excludedIds, long expectedCount)
        {
            var excluded = excludedIds?.ToHashSet() ?? new HashSet<string>();
            // One past the cap after exclusions tells an over-cap set apart without reading all of it.
            var matching = await _keyRepository.GetMatchingKeyIdsAsync(filter, BulkKeyTarget.MaxKeys + excluded.Count + 1);
            var target = matching.Ids.Where(id => !excluded.Contains(id)).Distinct().ToList();

            if (matching.DuplicatesTruncated || target.Count > BulkKeyTarget.MaxKeys)
            {
                throw new BulkKeyTargetException(BulkKeyTarget.TooManyKeys, 400, target.Count);
            }
            if (target.Count != expectedCount)
            {
                throw new BulkKeyTargetException(BulkKeyTarget.KeySetChanged, 409, target.Count);
            }

            return target;
        }

        /// <summary>Keys per Translate All page (one read and one write-back per page).</summary>
        public const int ChangeAllPageSize = 1000;

        public async Task<TranslationRunResult> ChangeAll(TranslateAllEvent request)
        {
            List<Language> languageSetting = await _languageManagementService.GetLanguagesAsync();

            // The source is the tenant's default language, resolved before any read: without one (or with an
            // ambiguous one) the run ends here, with no AI call and no write.
            var sourceLanguage = ResolveSourceLanguage(languageSetting, request.DefaultLanguage);
            if (sourceLanguage == null)
            {
                return TranslationRunResult.Failed();
            }
            var planningRequest = WithSourceLanguage(request, sourceLanguage);
            var skippedCount = 0;
            var notTranslatedCount = 0;

            var pageSize = ChangeAllPageSize;
            var changeAllOperationId = Guid.NewGuid().ToString();
            string? afterItemId = null;

            while (true)
            {
                // Keyset paging on _id: each key that exists for the whole run is visited exactly once, even while
                // this loop (or a user) rewrites keys between reads.
                var page = await _keyRepository.GetUilmResourceKeysAfterAsync(afterItemId, pageSize, request.ModuleId)
                    ?? new List<BlocksLanguageKey>();

                if (page.Count == 0)
                {
                    break;
                }

                // Taken before processing: planning may fill in a missing ItemId on the in-memory key.
                var lastItemId = page[^1].ItemId;
                IQueryable<BlocksLanguageKey> dbResourceKeys = page.AsQueryable();

                // Create deep copies of original keys for timeline tracking
                var originalResourceKeys = new Dictionary<string, BlocksLanguageKey>();
                foreach (var key in dbResourceKeys)
                {
                    var originalKey = JsonConvert.DeserializeObject<BlocksLanguageKey>(JsonConvert.SerializeObject(key));
                    if (originalKey != null)
                    {
                        originalResourceKeys[key.ItemId] = originalKey;
                    }
                }

                var resourceKeys = new List<BlocksLanguageKey>();
                var outcome = await ProcessResourceKeysAsync(dbResourceKeys.AsEnumerable().Select(key => (planningRequest, key)).ToList(), languageSetting, resourceKeys);
                notTranslatedCount += outcome.NotTranslatedCount;

                if (resourceKeys.Any())
                {
                    skippedCount += await UpdateResourceKey(resourceKeys, planningRequest, originalResourceKeys, changeAllOperationId, LogFromConstants.TranslateAll, outcome.ViolationCultures);
                }

                if (page.Count < pageSize || string.IsNullOrEmpty(lastItemId))
                {
                    break;
                }

                afterItemId = lastItemId;
            }

            return new TranslationRunResult(true, skippedCount, notTranslatedCount, sourceLanguage);
        }

        /// <summary>
        /// The tenant's source language: its one default language (with a code and a name). With several defaults
        /// (data from before one default was enforced), the one whose code is <paramref name="requestedLanguage"/>;
        /// otherwise, or with none, null.
        /// </summary>
        public static string? FindSourceLanguage(List<Language>? languageSetting, string? requestedLanguage)
        {
            var defaults = (languageSetting ?? new List<Language>())
                .Where(l => l != null && l.IsDefault && !string.IsNullOrWhiteSpace(l.LanguageCode) && !string.IsNullOrWhiteSpace(l.LanguageName))
                .ToList();
            return defaults.Count switch
            {
                1 => defaults[0].LanguageCode,
                > 1 => defaults.FirstOrDefault(l => string.Equals(l.LanguageCode, requestedLanguage, StringComparison.Ordinal))?.LanguageCode,
                _ => null
            };
        }

        /// <summary>
        /// <see cref="FindSourceLanguage"/>, logged: an error when there is no unambiguous default, and the two codes
        /// (no key data) when the event asked for another source than the tenant default.
        /// </summary>
        private string? ResolveSourceLanguage(List<Language>? languageSetting, string? requestedLanguage)
        {
            var sourceLanguage = FindSourceLanguage(languageSetting, requestedLanguage);
            if (sourceLanguage == null)
            {
                _logger.LogError("Translate: no unambiguous default language for tenant {TenantId}", BlocksContext.GetContext()?.TenantId);
                return null;
            }

            if (!string.Equals(sourceLanguage, requestedLanguage, StringComparison.Ordinal))
            {
                _logger.LogInformation("Translate: the event's source language {EventLanguage} differs from the tenant default {SourceLanguage}; translating from the tenant default",
                    requestedLanguage, sourceLanguage);
            }
            return sourceLanguage;
        }

        /// <summary>A copy of <paramref name="request"/> that translates from <paramref name="sourceLanguage"/>; the event itself is left as it came.</summary>
        private static TranslateAllEvent WithSourceLanguage(TranslateAllEvent request, string sourceLanguage) => new()
        {
            ModuleId = request.ModuleId,
            MessageCoRelationId = request.MessageCoRelationId,
            ProjectKey = request.ProjectKey,
            DefaultLanguage = sourceLanguage,
            RetranslateExisting = request.RetranslateExisting
        };

        /// <summary>The configured name of <paramref name="languageCode"/>, or null when it has no non-empty name.</summary>
        private static string? GetSourceLanguageName(List<Language>? languageSetting, string? languageCode) =>
            languageSetting?.FirstOrDefault(x => x != null && x.LanguageCode == languageCode && !string.IsNullOrWhiteSpace(x.LanguageName))?.LanguageName;

        public async Task<TranslationRunResult> TranslateBlocksLanguageKey(TranslateBlocksLanguageKeyEvent request)
        {
            string? sourceLanguage = null;
            try
            {
                List<Language> languageSetting = await _languageManagementService.GetLanguagesAsync();

                sourceLanguage = ResolveSourceLanguage(languageSetting, request.DefaultLanguage);
                if (sourceLanguage == null)
                {
                    return TranslationRunResult.Failed();
                }

                // Get the specific key by ID
                var resourceKey = await _keyRepository.GetUilmResourceKey(
                    x => x.ItemId == request.KeyId,
                    BlocksContext.GetContext()?.TenantId ?? ""
                );

                if (resourceKey == null)
                {
                    _logger.LogWarning("TranslateBlocksLanguageKey: Key with ID {KeyId} not found", request.KeyId);
                    return TranslationRunResult.Failed(sourceLanguage);
                }

                // Create deep copy for timeline tracking
                var originalKey = JsonConvert.DeserializeObject<BlocksLanguageKey>(JsonConvert.SerializeObject(resourceKey));

                var uilmResourceKeyList = new List<BlocksLanguageKey>();

                // Convert event to TranslateAllEvent format for reusing existing logic
                var translateAllEvent = new TranslateAllEvent
                {
                    MessageCoRelationId = request.MessageCoRelationId,
                    ProjectKey = request.ProjectKey,
                    DefaultLanguage = sourceLanguage,
                    ModuleId = resourceKey.ModuleId, // Use the ModuleId from the retrieved key
                    RetranslateExisting = true
                };

                // Taken before processing: planning may fill in a missing ItemId on the in-memory key.
                var readItemId = resourceKey.ItemId;
                var outcome = await ProcessResourceKeysAsync(new List<(TranslateAllEvent, BlocksLanguageKey)> { (translateAllEvent, resourceKey) }, languageSetting, uilmResourceKeyList);

                var skippedCount = 0;
                if (uilmResourceKeyList.Any())
                {
                    var originalResourceKeys = new Dictionary<string, BlocksLanguageKey>();
                    if (originalKey != null && !string.IsNullOrEmpty(readItemId))
                    {
                        originalResourceKeys[readItemId] = originalKey;
                    }

                    skippedCount = await UpdateResourceKey(uilmResourceKeyList, translateAllEvent, originalResourceKeys, null, LogFromConstants.TranslateKey, outcome.ViolationCultures);
                }

                return new TranslationRunResult(true, skippedCount, outcome.NotTranslatedCount, sourceLanguage);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred while translating BlocksLanguageKey with ID {KeyId}", request.KeyId);
                return TranslationRunResult.Failed(sourceLanguage);
            }
        }

        public async Task<TranslationRunResult> TranslateBlocksLanguageKeys(TranslateBlocksLanguageKeysEvent request)
        {
            string? sourceLanguage = null;
            try
            {
                List<Language> languageSetting = await _languageManagementService.GetLanguagesAsync();

                sourceLanguage = ResolveSourceLanguage(languageSetting, request.DefaultLanguage);
                if (sourceLanguage == null)
                {
                    return TranslationRunResult.Failed();
                }

                var uilmResourceKeyList = new List<BlocksLanguageKey>();
                var originalResourceKeys = new Dictionary<string, BlocksLanguageKey>();
                var keysToTranslate = new List<(TranslateAllEvent, BlocksLanguageKey)>();

                foreach (var keyId in request.KeyIds)
                {
                    var resourceKey = await _keyRepository.GetUilmResourceKey(
                        x => x.ItemId == keyId,
                        BlocksContext.GetContext()?.TenantId ?? ""
                    );

                    if (resourceKey == null)
                    {
                        _logger.LogWarning("TranslateBlocksLanguageKeys: Key with ID {KeyId} not found", keyId);
                        continue;
                    }

                    var originalKey = JsonConvert.DeserializeObject<BlocksLanguageKey>(JsonConvert.SerializeObject(resourceKey));
                    if (originalKey != null && !string.IsNullOrEmpty(resourceKey.ItemId))
                    {
                        originalResourceKeys[resourceKey.ItemId] = originalKey;
                    }

                    var translateAllEvent = new TranslateAllEvent
                    {
                        MessageCoRelationId = request.MessageCoRelationId,
                        ProjectKey = request.ProjectKey,
                        DefaultLanguage = sourceLanguage,
                        ModuleId = resourceKey.ModuleId
                    };

                    keysToTranslate.Add((translateAllEvent, resourceKey));
                }

                var outcome = await ProcessResourceKeysAsync(keysToTranslate, languageSetting, uilmResourceKeyList);

                var skippedCount = 0;
                if (uilmResourceKeyList.Any())
                {
                    var translateAllEvent = new TranslateAllEvent
                    {
                        MessageCoRelationId = request.MessageCoRelationId,
                        ProjectKey = request.ProjectKey,
                        DefaultLanguage = sourceLanguage
                    };

                    skippedCount = await UpdateResourceKey(uilmResourceKeyList, translateAllEvent, originalResourceKeys, request.OperationId, LogFromConstants.BulkTranslateKey, outcome.ViolationCultures);
                }

                return new TranslationRunResult(true, skippedCount, outcome.NotTranslatedCount, sourceLanguage);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred while bulk translating BlocksLanguageKeys");
                return TranslationRunResult.Failed(sourceLanguage);
            }
        }

        public async Task<TranslationRunResult?> CompleteTranslateBlocksLanguageKeysBatchAsync(TranslateBlocksLanguageKeysEvent request, TranslationRunResult result)
        {
            ArgumentNullException.ThrowIfNull(result);
            var batchCount = request.BatchCount ?? 1;
            if (batchCount <= 1) return result;

            try
            {
                var progress = await _keyRepository.RecordBulkTranslateBatchAsync(request.OperationId, GetBulkTranslateBatchId(request), result.Succeeded,
                    result.SkippedCount, result.NotTranslatedCount);

                // Already claimed: a late redelivery after the completion notification was sent.
                if (progress.Completed) return null;
                if (progress.Done < batchCount) return null;

                // Several deliveries can see the last batch; only the one that claims the completion notifies, with the
                // totals over every batch's entry (a redelivered batch counts once).
                return await TryClaimBulkTranslateCompletionAsync(request.OperationId, result.Succeeded) switch
                {
                    true => new TranslationRunResult(progress.Failed == 0, progress.Skipped, progress.NotTranslated, result.SourceLanguage),
                    false => null,
                    // Unclaimed: the same totals and success rule as a claimed completion (any failed batch fails it).
                    null => result with
                    {
                        Succeeded = result.Succeeded && progress.Failed == 0,
                        SkippedCount = progress.Skipped,
                        NotTranslatedCount = progress.NotTranslated
                    }
                };
            }
            catch (Exception ex)
            {
                // Without the counter, notifying for this batch (with its own counts) beats never notifying at all.
                _logger.LogError(ex, "Failed to record bulk translate batch for operation {OperationId}: {Error}", request.OperationId, ex.Message);
                return result;
            }
        }

        /// <summary>
        /// Claims the completion once, retrying once on a database error. True: this caller claimed it; false:
        /// already claimed; null: both attempts failed, so the caller notifies with its own batch result. Both attempts
        /// carry the same claim id, so a first attempt that was applied but whose reply was lost is recognized as ours.
        /// </summary>
        private async Task<bool?> TryClaimBulkTranslateCompletionAsync(string operationId, bool succeeded)
        {
            var claimId = Guid.NewGuid().ToString("N");
            try
            {
                return await _keyRepository.TryCompleteBulkTranslateAsync(operationId, claimId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to claim bulk translate completion for operation {OperationId}, retrying: {Error}", operationId, ex.Message);
            }

            try
            {
                return await _keyRepository.TryCompleteBulkTranslateAsync(operationId, claimId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to claim bulk translate completion for operation {OperationId} twice; notifying with this batch's result {Succeeded}: {Error}",
                    operationId, succeeded, ex.Message);
                return null;
            }
        }

        /// <summary>
        /// The batch's identity in its operation's progress document: "b" + <see cref="TranslateBlocksLanguageKeysEvent.BatchIndex"/>,
        /// or, for events queued before BatchIndex existed, "k" + the lowercase hex SHA-256 of the first key ID (the
        /// batches are disjoint, so the first ID identifies one). Both are valid MongoDB field names.
        /// </summary>
        public static string GetBulkTranslateBatchId(TranslateBlocksLanguageKeysEvent request)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (request.BatchIndex.HasValue)
            {
                return "b" + request.BatchIndex.Value.ToString(CultureInfo.InvariantCulture);
            }

            var firstKeyId = request.KeyIds?.FirstOrDefault() ?? "";
            var hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(firstKeyId));
            return "k" + Convert.ToHexString(hash).ToLowerInvariant();
        }

        public async Task<List<BlocksLanguageKey>> ProcessChangeAll(TranslateAllEvent request, IQueryable<BlocksLanguageKey> dbResourceKeys, List<Language> languageSetting)
        {
            var uilmResourceKeyList = new List<BlocksLanguageKey>();
            await ProcessResourceKeysAsync(dbResourceKeys.AsEnumerable().Select(key => (request, key)).ToList(), languageSetting, uilmResourceKeyList);
            return uilmResourceKeyList;
        }

        public async Task ProcessResourceKey(TranslateAllEvent request, BlocksLanguageKey resourceKey, List<Language> languageSetting, List<BlocksLanguageKey> uilmResourceKeyList)
        {
            await ProcessResourceKeysAsync(new List<(TranslateAllEvent, BlocksLanguageKey)> { (request, resourceKey) }, languageSetting, uilmResourceKeyList);
        }

        /// <summary>What translating one key needs: worked out before any AI call, applied after all of them.</summary>
        private sealed class KeyTranslationPlan
        {
            public required TranslateAllEvent Request { get; init; }
            public required BlocksLanguageKey Key { get; init; }
            public List<Resource>? Resources { get; init; }
            public Resource? DefaultResource { get; init; }
            public List<BlocksLanguageKey> ReservedKeywordKeys { get; } = new();
            public List<Resource> MissingResources { get; init; } = new();
            /// <summary>Answers put on the key; a key with none (and no reserved-keyword change) is not written.</summary>
            public int AppliedCount { get; set; }
            /// <summary>At least one culture's answer was not sent or came back empty, so it was left as read.</summary>
            public bool NotTranslated { get; set; }
            /// <summary>Cultures whose violations a validated answer replaced.</summary>
            public HashSet<string> ValidatedCultures { get; } = new(StringComparer.Ordinal);
            /// <summary>Cultures whose text an unvalidated answer changed under glossary enforcement.</summary>
            public HashSet<string> UnvalidatedCultures { get; } = new(StringComparer.Ordinal);
            /// <summary>Cultures whose text the reserved-keyword rule emptied: their violations describe cleared text.</summary>
            public HashSet<string> EmptiedCultures { get; } = new(StringComparer.Ordinal);
        }

        private readonly record struct MissingResourceTranslation(bool Translated, SuggestionResult? Suggestion);

        /// <summary>What applying one answer did to the key.</summary>
        private enum AppliedAnswer
        {
            /// <summary>Not sent, null or empty: the culture is left as read.</summary>
            NotApplied,
            /// <summary>Applied; violations untouched (enforcement off, or unvalidated text equal to the stored one).</summary>
            Applied,
            /// <summary>Applied with its validated violations replacing the culture's.</summary>
            AppliedValidated,
            /// <summary>Applied without validation under enforcement, changing the text: its violations must be recomputed.</summary>
            AppliedUnvalidated
        }

        /// <summary>
        /// The per-call result of <see cref="ProcessResourceKeysAsync"/>: keys left partly untranslated, and per
        /// written key the cultures whose violations this run replaced, recomputed or removed.
        /// </summary>
        private sealed class TranslationOutcome
        {
            public int NotTranslatedCount { get; set; }
            public Dictionary<string, IReadOnlyCollection<string>> ViolationCultures { get; } = new(StringComparer.Ordinal);
        }

        /// <summary>
        /// Translates the missing resources of several keys. All the AI calls are started together and the
        /// assistant caps how many run at once; the answers are then applied one at a time, in key and
        /// language order, exactly as the one-call-at-a-time loop applied them. Only the waiting overlaps.
        /// </summary>
        private async Task<TranslationOutcome> ProcessResourceKeysAsync(IReadOnlyList<(TranslateAllEvent Request, BlocksLanguageKey Key)> items,
            List<Language> languageSetting, List<BlocksLanguageKey> uilmResourceKeyList)
        {
            var plans = items.Select(item => PlanResourceKey(item.Request, item.Key, languageSetting)).ToList();
            var moduleDescriptions = await GetModuleDescriptionsAsync(plans.Where(plan => plan.MissingResources.Count > 0).ToList());

            var translations = await Task.WhenAll(plans.SelectMany(plan => plan.MissingResources.Select(missing =>
                FetchMissingResourceAsync(plan.Request, plan.Key, plan.DefaultResource, missing, languageSetting,
                    moduleDescriptions.GetValueOrDefault(plan.Key.ModuleId ?? "")))));

            var outcome = new TranslationOutcome();
            var writtenPlans = new List<KeyTranslationPlan>();
            var next = 0;
            foreach (var plan in plans)
            {
                // Emptied reserved keywords are written (under the same guard as any key) even without an answer.
                uilmResourceKeyList.AddRange(plan.ReservedKeywordKeys);
                RemoveEmptiedCultureViolations(plan, outcome);
                if (plan.MissingResources.Count == 0)
                {
                    continue;
                }

                next = ApplyMissingResourceAnswers(plan, translations, next);

                if (plan.NotTranslated)
                {
                    outcome.NotTranslatedCount++;
                }

                // Nothing applied: the key stays exactly as read (no write, no timeline entry).
                if (plan.AppliedCount == 0)
                {
                    continue;
                }

                // LastUpdateDate is left as read here: the guarded write sets the write time.
                plan.Key.Resources = plan.Resources!.ToArray();
                plan.Key.ItemId = string.IsNullOrWhiteSpace(plan.Key.ItemId) ? Guid.NewGuid().ToString() : plan.Key.ItemId;

                uilmResourceKeyList.Add(plan.Key);
                writtenPlans.Add(plan);
            }

            await RecomputeUnvalidatedViolationsAsync(writtenPlans.Where(plan => plan.UnvalidatedCultures.Count > 0).ToList());
            RecordViolationCultures(writtenPlans, outcome);

            return outcome;
        }

        /// <summary>
        /// The cultures the reserved-keyword rule emptied have stored violations that describe cleared text: they
        /// are removed from the key, and the write records those cultures.
        /// </summary>
        private static void RemoveEmptiedCultureViolations(KeyTranslationPlan plan, TranslationOutcome outcome)
        {
            if (plan.EmptiedCultures.Count == 0 || string.IsNullOrEmpty(plan.Key.ItemId)) return;

            plan.Key.GlossaryViolations = plan.Key.GlossaryViolations?
                .Where(v => v == null || !plan.EmptiedCultures.Contains(v.Culture)).ToList();
            outcome.ViolationCultures[plan.Key.ItemId] = plan.EmptiedCultures.ToList();
        }

        /// <summary>
        /// Applies a plan's answers, which start at <paramref name="next"/> in <paramref name="translations"/>, in
        /// its missing-resource order. Returns the index of the next plan's first answer.
        /// </summary>
        private int ApplyMissingResourceAnswers(KeyTranslationPlan plan, MissingResourceTranslation[] translations, int next)
        {
            foreach (var missingResource in plan.MissingResources)
            {
                var translation = translations[next++];
                if (!translation.Translated)
                {
                    // No AI call was made (e.g. the target language has no configured name): left as read.
                    plan.NotTranslated = true;
                    continue;
                }

                switch (ApplyMissingResource(plan.Key, missingResource, plan.Resources!, translation.Suggestion))
                {
                    case AppliedAnswer.NotApplied:
                        plan.NotTranslated = true;
                        break;
                    case AppliedAnswer.AppliedValidated:
                        plan.AppliedCount++;
                        plan.ValidatedCultures.Add(missingResource.Culture);
                        break;
                    case AppliedAnswer.AppliedUnvalidated:
                        plan.AppliedCount++;
                        plan.UnvalidatedCultures.Add(missingResource.Culture);
                        break;
                    default:
                        plan.AppliedCount++;
                        break;
                }
            }

            return next;
        }

        /// <summary>Records, per written key, the cultures whose violations this run replaced, recomputed or removed.</summary>
        private static void RecordViolationCultures(List<KeyTranslationPlan> writtenPlans, TranslationOutcome outcome)
        {
            foreach (var plan in writtenPlans)
            {
                var cultures = plan.EmptiedCultures.Concat(plan.ValidatedCultures).Concat(plan.UnvalidatedCultures).Distinct(StringComparer.Ordinal).ToList();
                if (cultures.Count > 0)
                {
                    outcome.ViolationCultures[plan.Key.ItemId] = cultures;
                }
            }
        }

        /// <summary>
        /// Answers applied without validation under glossary enforcement leave violations that describe the old
        /// text. One bulk recompute (matcher and validator, no AI) gives those keys new violations; only the cultures
        /// applied without validation take them, the others keep what the key had. When a key's recompute fails,
        /// its violations for those cultures are removed instead.
        /// </summary>
        private async Task RecomputeUnvalidatedViolationsAsync(List<KeyTranslationPlan> plans)
        {
            if (plans.Count == 0) return;

            var keys = plans.Select(plan => plan.Key).ToList();
            var before = keys.Select(key => key.GlossaryViolations?.ToList() ?? new List<KeyGlossaryViolation>()).ToList();
            var recomputed = await RecomputeGlossaryViolationsAsync(keys);

            for (var i = 0; i < plans.Count; i++)
            {
                var cultures = plans[i].UnvalidatedCultures;
                var key = keys[i];
                var fresh = recomputed[i]
                    ? (key.GlossaryViolations ?? new List<KeyGlossaryViolation>()).Where(v => v != null && cultures.Contains(v.Culture)).ToList()
                    : new List<KeyGlossaryViolation>();
                if (!recomputed[i])
                {
                    _logger.LogWarning("Translate: glossary violations of key {ItemId} could not be recomputed; its violations for {CultureCount} retranslated cultures are removed",
                        key.ItemId, cultures.Count);
                }

                key.GlossaryViolations = before[i].Where(v => v == null || !cultures.Contains(v.Culture)).Concat(fresh).ToList();
            }
        }

        /// <summary>
        /// Plans one key. A key whose planning throws gets an empty plan (no AI call, not written) so the rest of the
        /// page goes on; the warning names its ItemId only.
        /// </summary>
        private KeyTranslationPlan PlanResourceKey(TranslateAllEvent request, BlocksLanguageKey resourceKey, List<Language> languageSetting)
        {
            try
            {
                return PlanResourceKeyCore(request, resourceKey, languageSetting);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Translate: planning key {ItemId} failed ({ExceptionType}); the key is skipped", resourceKey?.ItemId, ex.GetType().Name);
                return new KeyTranslationPlan { Request = request, Key = resourceKey! };
            }
        }

        private KeyTranslationPlan PlanResourceKeyCore(TranslateAllEvent request, BlocksLanguageKey resourceKey, List<Language> languageSetting)
        {
            var keyName = resourceKey.KeyName;
            // A key with no resources has no default value: it is skipped below, not written.
            var resources = resourceKey.Resources?.ToList() ?? new List<Resource>();
            var reservedKeywordKeys = new List<BlocksLanguageKey>();

            var culturesWithText = resources.Where(r => r != null && r.Culture != null && !string.IsNullOrEmpty(r.Value)).Select(r => r.Culture).ToList();
            EmptyResourcesThatHasReservedKeywords(reservedKeywordKeys, resourceKey, resources, request.DefaultLanguage);

            var defaultResource = resources?.FirstOrDefault(x => x.Culture == request.DefaultLanguage);

            // No default-language text means nothing to translate: the AI would answer "" for every language.
            var missingResources = new List<Resource>();
            if (!ShouldSkipResource(defaultResource, keyName, request))
            {
                missingResources = GetMissingResources(keyName, resources, defaultResource, request.DefaultLanguage, request.RetranslateExisting);
                CompareAndAddResources(missingResources, resources, languageSetting);
            }

            // No configured source-language name: no AI call, and the key is left as it is (not written).
            if (missingResources.Count > 0 && string.IsNullOrWhiteSpace(GetSourceLanguageName(languageSetting, request.DefaultLanguage)))
            {
                _logger.LogWarning("Translate: source language {Code} is not configured; key {ItemId} is not translated", request.DefaultLanguage, resourceKey.ItemId);
                missingResources = new List<Resource>();
            }

            var plan = new KeyTranslationPlan
            {
                Request = request,
                Key = resourceKey,
                Resources = resources,
                DefaultResource = defaultResource,
                MissingResources = missingResources
            };
            plan.ReservedKeywordKeys.AddRange(reservedKeywordKeys);
            if (reservedKeywordKeys.Count > 0)
            {
                plan.EmptiedCultures.UnionWith(culturesWithText);
            }
            return plan;
        }

        public static bool ShouldSkipResource(Resource defaultResource, string keyName, TranslateAllEvent request)
        {
            // A value equal to the key name ("Cancel" for key "Cancel") is real text and is still translated.
            return string.IsNullOrWhiteSpace(defaultResource?.Value);
        }

        public static List<Resource> GetMissingResources(string keyName, List<Resource> resources, Resource defaultResource, string defaultLanguage,
            bool includeExisting = false)
        {
            return resources.Where(x => x.Culture != defaultLanguage &&
                (includeExisting || x.Value == "" || x.Value == null)).ToList();
        }

        public void CompareAndAddResources(List<Resource> missingResources, IEnumerable<Resource> resources,
            List<Language> languageSetting)
        {
            var languageCodes = languageSetting.Select(x => x.LanguageCode).ToList();
            var resourceCultures = resources.Select(x => x.Culture).ToList();

            var missingCultures = languageCodes.Except(resourceCultures).ToList();

            if (missingCultures.Any())
            {
                foreach (var missingCulture in missingCultures)
                {
                    missingResources.Add(new Resource
                    {
                        Culture = missingCulture
                    });
                }
            }
        }

        /// <summary>
        /// The description of each module the plans translate in, read once for the whole batch from the
        /// event's tenant. A failed read leaves the batch without module context instead of failing it.
        /// </summary>
        private async Task<Dictionary<string, string>> GetModuleDescriptionsAsync(List<KeyTranslationPlan> plans)
        {
            var descriptions = new Dictionary<string, string>(StringComparer.Ordinal);
            if (plans.Count == 0) return descriptions;

            var projectKey = plans.Select(plan => plan.Request.ProjectKey).FirstOrDefault(key => !string.IsNullOrWhiteSpace(key))
                ?? BlocksContext.GetContext()?.TenantId ?? "";
            var moduleIds = plans.Select(plan => plan.Key.ModuleId).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToList();
            if (moduleIds.Count == 0) return descriptions;

            try
            {
                var modules = moduleIds.Count == 1
                    ? await _moduleManagementService.GetModulesAsync(projectKey, moduleIds[0])
                    : await _moduleManagementService.GetModulesAsync(projectKey, null);
                var described = (modules ?? new List<BlocksLanguageModule>())
                    .Where(module => !string.IsNullOrWhiteSpace(module?.ItemId) && !string.IsNullOrWhiteSpace(module.Description));
                foreach (var module in described)
                {
                    descriptions[module.ItemId] = module.Description!;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Translate: module lookup failed, translating without module context");
            }
            return descriptions;
        }

        public async Task ProcessMissingResource(TranslateAllEvent request, BlocksLanguageKey resourceKey, Resource defaultResource, Resource missingResource, List<Resource> resources, List<Language> languageSetting)
        {
            var translation = await FetchMissingResourceAsync(request, resourceKey, defaultResource, missingResource, languageSetting);
            if (translation.Translated)
            {
                ApplyMissingResource(resourceKey, missingResource, resources, translation.Suggestion);
            }
        }

        /// <summary>The AI call for one missing resource; reads the key, changes nothing, so calls can overlap.</summary>
        private async Task<MissingResourceTranslation> FetchMissingResourceAsync(TranslateAllEvent request, BlocksLanguageKey resourceKey,
            Resource? defaultResource, Resource missingResource, List<Language> languageSetting, string? moduleDescription = null)
        {
            var languageName = languageSetting?.FirstOrDefault(x => x.LanguageCode == missingResource.Culture)?.LanguageName;

            if (string.IsNullOrEmpty(languageName))
            {
                _logger.LogError("ChangeAll: No language name found for languageCode {MisssingResourceCulture}", missingResource.Culture);
                return new MissingResourceTranslation(false, null);
            }

            // The source is resolved like the destination: without its name the AI would be asked to translate "from  to ...".
            if (string.IsNullOrEmpty(GetSourceLanguageName(languageSetting, request.DefaultLanguage)))
            {
                _logger.LogError("ChangeAll: No language name found for source languageCode {SourceCulture}", request.DefaultLanguage);
                return new MissingResourceTranslation(false, null);
            }

            var suggestion = await _assistantService.SuggestTranslation(ConstructQuery(request, resourceKey, defaultResource, missingResource, languageName, languageSetting, moduleDescription));
            return new MissingResourceTranslation(true, suggestion);
        }

        /// <summary>
        /// Puts one answer on the key; runs one at a time, as it changes the key's resources and violations. An
        /// answer that was not sent, is null or is empty is not applied: the culture keeps the value it was read with
        /// (empty stays empty, existing text stays) and its violations are untouched.
        /// </summary>
        private AppliedAnswer ApplyMissingResource(BlocksLanguageKey resourceKey, Resource missingResource, List<Resource> resources, SuggestionResult? suggestion)
        {
            if (suggestion == null || suggestion.NotSent || string.IsNullOrWhiteSpace(suggestion.Content))
            {
                return AppliedAnswer.NotApplied;
            }

            var previousValue = missingResource.Value;
            missingResource.Value = suggestion.Content;

            var applied = AppliedAnswer.Applied;
            if (TerminologyService?.IsEnforcementEnabled == true)
            {
                if (suggestion.Validated)
                {
                    ReplaceCultureGlossaryViolations(resourceKey, missingResource.Culture, suggestion.GlossaryViolations);
                    applied = AppliedAnswer.AppliedValidated;
                }
                else if (!string.Equals(previousValue, suggestion.Content, StringComparison.Ordinal))
                {
                    // Legacy fallback answer: the culture's stored violations describe text that is being replaced.
                    applied = AppliedAnswer.AppliedUnvalidated;
                }
            }

            var matchedResource = resources.FirstOrDefault(x => x.Culture == missingResource.Culture);
            if (matchedResource != null)
            {
                resources.Remove(matchedResource);
            }
            resources.Add(missingResource);
            return applied;
        }

        /// <summary>
        /// Replaces the key's stored violations for one culture with this translation's (an empty result removes
        /// them); UpdateUilmResourceKeys persists the list with the key.
        /// </summary>
        public static void ReplaceCultureGlossaryViolations(BlocksLanguageKey resourceKey, string culture, List<GlossaryViolationDto>? violations)
        {
            var detectedAt = DateTime.UtcNow;
            resourceKey.GlossaryViolations = (resourceKey.GlossaryViolations ?? new List<KeyGlossaryViolation>())
                .Where(v => v.Culture != culture)
                .Concat((violations ?? new List<GlossaryViolationDto>())
                    .Select(v => GlossaryTerminologyService.ToKeyViolation(v, culture, detectedAt)))
                .ToList();
        }

        public static SuggestLanguageRequest ConstructQuery(TranslateAllEvent request, BlocksLanguageKey resourceKey,
            Resource defaultResource, Resource missingResource, string languageName, List<Language> languageSetting, string? moduleDescription = null)
        {
            return new()
            {
                Temperature = 0.1,
                ElementDetailContext = resourceKey.Context,
                ElementApplicationContext = moduleDescription,
                SourceText = defaultResource?.Value,
                DestinationLanguage = languageName,
                CurrentLanguage = languageSetting?.FirstOrDefault(x => x.LanguageCode == request.DefaultLanguage)?.LanguageName,
                GlossaryIds = resourceKey.GlossaryIds,
                DestinationLanguageCode = missingResource.Culture,
                CurrentLanguageCode = request.DefaultLanguage,
                ModuleId = resourceKey.ModuleId
            };
        }

        public static void EmptyResourcesThatHasReservedKeywords(List<BlocksLanguageKey> missingResourceKeyResponseList, BlocksLanguageKey resourceKey, List<Resource> resources, string defaultLanguage)
        {
            if (HasKeywordValue(resources, defaultLanguage))
            {
                foreach (var item in resources)
                {
                    item.Value = "";
                }

                missingResourceKeyResponseList.Add(resourceKey);
            }
        }

        public static bool HasKeywordValue(List<Resource>? resources, string defaultLanguage)
        {
            if (resources == null) return false;

            var keywordResources = resources.FirstOrDefault(x => x.Culture == defaultLanguage && x.Value?.ToUpper() == "KEY_MISSING");

            return keywordResources != null;
        }

        /// <summary>
        /// The guarded write-back of translated keys: each key is written only while its stored LastUpdateDate is
        /// still the one in <paramref name="originalResourceKeys"/> (read before the AI calls); a key without one is
        /// not written. Timeline entries are written for written keys only. Returns the number of skipped keys.
        /// </summary>
        /// <param name="violationCultures">Per ItemId, the cultures whose violations this run replaced, recomputed or removed.</param>
        public async Task<int> UpdateResourceKey(List<BlocksLanguageKey> resourceKeys, TranslateAllEvent request, Dictionary<string, BlocksLanguageKey>? originalResourceKeys = null,
            string? translateAllOperationId = null, string logFrom = null, IReadOnlyDictionary<string, IReadOnlyCollection<string>>? violationCultures = null)
        {
            logFrom ??= LogFromConstants.TranslateAll;
            translateAllOperationId ??= Guid.NewGuid().ToString();

            // One write per ItemId (the last wins), in first-seen order.
            var keysById = new Dictionary<string, BlocksLanguageKey>(StringComparer.Ordinal);
            var order = new List<string>();
            var skippedCount = 0;
            foreach (var resourceKey in resourceKeys.Where(key => key != null))
            {
                if (string.IsNullOrEmpty(resourceKey.ItemId))
                {
                    skippedCount++;
                    continue;
                }
                if (!keysById.ContainsKey(resourceKey.ItemId)) order.Add(resourceKey.ItemId);
                keysById[resourceKey.ItemId] = resourceKey;
            }

            var writes = new List<TranslatedKeyWrite>();
            foreach (var itemId in order)
            {
                if (originalResourceKeys == null || !originalResourceKeys.TryGetValue(itemId, out var originalKey) || originalKey == null)
                {
                    // Without the read timestamp the guard can't tell a concurrent change apart: never write blind.
                    _logger.LogWarning("Translate: key {ItemId} has no read snapshot; it is not written", itemId);
                    skippedCount++;
                    continue;
                }

                IReadOnlyCollection<string> cultures = violationCultures != null && violationCultures.TryGetValue(itemId, out var changed) && changed != null
                    ? changed
                    : Array.Empty<string>();
                writes.Add(new TranslatedKeyWrite(keysById[itemId], originalKey.LastUpdateDate, cultures));
            }

            var result = writes.Count > 0
                ? await _keyRepository.UpdateTranslatedKeysAsync(writes)
                : new TranslatedKeysWriteResult(Array.Empty<string>(), Array.Empty<string>(), default);
            skippedCount += result.SkippedIds.Count;

            // One timeline entry per written key, against the original key, written in one batch.
            var writtenIds = result.WrittenIds.Where(keysById.ContainsKey).ToList();
            foreach (var writtenId in writtenIds)
            {
                keysById[writtenId].LastUpdateDate = result.WriteTime;
            }

            if (writtenIds.Count > 0)
            {
                try
                {
                    var context = BlocksContext.GetContext();
                    var timelines = writtenIds.Select(itemId => new KeyTimeline
                    {
                        EntityId = itemId,
                        CurrentData = keysById[itemId],
                        PreviousData = originalResourceKeys != null && originalResourceKeys.TryGetValue(itemId, out var previousKey)
                            ? previousKey
                            : null,
                        LogFrom = logFrom,
                        UserId = context?.UserId ?? SystemUserId,
                        CreateDate = DateTime.UtcNow,
                        LastUpdateDate = DateTime.UtcNow,
                        OperationId = translateAllOperationId
                    }).ToList();

                    await _keyTimelineRepository.BulkSaveKeyTimelinesAsync(timelines, context?.TenantId ?? "");
                }
                catch (Exception ex)
                {
                    // The keys are already saved; a timeline failure must not fail the translation.
                    _logger.LogError(ex, "Failed to create timeline entries for {Count} Keys during TranslateAll: {Error}", writtenIds.Count, ex.Message);
                }
            }

            _logger.LogInformation("Translate: {WrittenCount} keys written, {SkippedCount} keys skipped because they changed or were deleted after they were read",
                writtenIds.Count, skippedCount);
            return skippedCount;
        }

        public async Task<bool> GenerateAsync(GenerateUilmFilesEvent command)
        {
            var projectKey = !string.IsNullOrWhiteSpace(command.ProjectKey)
                ? command.ProjectKey
                : throw new InvalidOperationException("A target project key is required to generate language files.");
            _logger.LogInformation("++ Started JsonOutputGeneratorService: GenerateAsync()...");

            var uilmFilePublisher = UilmFilePublisher;
            // The languages are read before the run takes its version, so a run with a higher version has not read an
            // older language list than a run with a lower one (dropped-language removal relies on that).
            List<Language> languageSetting = await _languageManagementService.GetLanguagesAsync();
            var session = await uilmFilePublisher.BeginAsync(projectKey, command.ForceUpload);

            List<BlocksLanguageModule> applications = string.IsNullOrWhiteSpace(command.ModuleId)
                ? await _moduleManagementService.GetModulesAsync()
                : await _moduleManagementService.GetModulesAsync(command.ModuleId);

            _logger.LogInformation("++ JsonOutputGeneratorService: GenerateAsync()... Found {ApplicationsCount} UilmApplications.", applications.Count);

            var publishedKeys = new List<Key>();
            var failedKeys = new List<Key>();
            var failedModules = new List<string>();
            var uploadedFiles = 0;
            var skippedFiles = 0;

            foreach (BlocksLanguageModule application in applications)
            {
                List<Key> resourceKeys = await _keyRepository.GetAllKeysByModuleAsync(application.ItemId);
                _logger.LogInformation("++ JsonOutputGeneratorService: GenerateAsync()... Found {ResourceKeysCount} UilmResourceKeys for UilmApplication={ApplicationName}.", resourceKeys.Count, application.ModuleName);

                try
                {
                    List<UilmFile> uilmfiles = ProcessUilmFile(command, languageSetting, resourceKeys, application);

                    _logger.LogInformation("++Saving {UilmfilesCount} UilmFiles for UilmApplication={ApplicationName}", uilmfiles.Count, application.ModuleName);
                    var result = await uilmFilePublisher.PublishModuleAsync(session, application.ModuleName, uilmfiles);
                    if (result.Failed)
                    {
                        // An upload failed: the module keeps its previous files (spec C1).
                        failedKeys.AddRange(resourceKeys);
                        failedModules.Add(application.ModuleName);
                        continue;
                    }

                    uploadedFiles += result.UploadedFiles;
                    skippedFiles += result.SkippedFiles;
                    publishedKeys.AddRange(resourceKeys);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to publish keys for module {ModuleId}: {Error}", application.ItemId, ex.Message);
                    failedKeys.AddRange(resourceKeys);
                    failedModules.Add(application.ModuleName);
                }
            }
            // Create history entry for this generation; its version was taken when the publish started.
            var newVersion = session.Version;

            var status = PublishStatus(failedModules.Count, applications.Count);
            // A Partial run still reports success: the published modules are updated, the others keep their files.
            var isSuccess = status != LanguageFileGenerationStatus.Failed;
            var historyEntry = new LanguageFileGenerationHistory
            {
                ItemId = Guid.NewGuid().ToString(),
                CreateDate = DateTime.UtcNow,
                Version = newVersion,
                ModuleId = command.ModuleId,
                ProjectKey = command.ProjectKey ?? "",
                Status = status,
                UploadedFiles = uploadedFiles,
                SkippedFiles = skippedFiles,
                FailedModules = failedModules
            };

            await _languageFileGenerationHistoryRepository.SaveAsync(historyEntry);
            _logger.LogInformation("++Created LanguageFileGenerationHistory entry with Version={Version} for ProjectKey={ProjectKey}", newVersion, command.ProjectKey);

            LogGenerateFinished(_logger, status);

            if (!string.IsNullOrWhiteSpace(command.ModuleId))
            {
                await _notificationService.NotifyExtensionEvent(isSuccess, command.ProjectKey);
            }

            try
            {
                await WritePublishTimelinesAsync(publishedKeys, failedKeys, projectKey, command.ProjectKey ?? "").ConfigureAwait(false);
            }
#pragma warning disable CA1031 // the files and the history row are already written; a timeline failure doesn't change the outcome.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogPublishTimelineFailed(_logger, ex, newVersion, command.ProjectKey);
            }

            return isSuccess;
        }

        private async Task WritePublishTimelinesAsync(List<Key> publishedKeys, List<Key> failedKeys, string projectKey, string timelineProjectKey)
        {
            // Bulk-insert timeline entries after all operations are complete
            if (publishedKeys.Any())
            {
                var mappedPublishedKeys = publishedKeys.Select(key => MapKeyToBlocksLanguageKey(key, projectKey)).ToList();
                var entityIds = mappedPublishedKeys.Select(k => k.ItemId).ToList();
                var previousPublishTimelines = await _keyTimelineRepository.GetLatestPublishTimelinesAsync(entityIds, timelineProjectKey) ?? new Dictionary<string, KeyTimeline>();

                // Filter out keys with no resource changes since last publish
                var changedKeys = mappedPublishedKeys
                    .Where(key => HasResourceChanges(key, previousPublishTimelines))
                    .ToList();

                if (changedKeys.Any())
                {
                    var previousKeys = changedKeys
                        .Where(k => previousPublishTimelines.ContainsKey(k.ItemId) && previousPublishTimelines[k.ItemId].CurrentData != null)
                        .Select(k => previousPublishTimelines[k.ItemId].CurrentData!)
                        .ToList();

                    await CreateBulkKeyTimelineEntriesAsync(changedKeys, previousKeys, LogFromConstants.Published, timelineProjectKey);
                }
                else
                {
                    // All keys unchanged � create a single no-change publish timeline entry
                    await CreateNoChangePublishTimelineEntryAsync(LogFromConstants.Published, timelineProjectKey);
                }
            }

            if (failedKeys.Any())
            {
                var mappedFailedKeys = failedKeys.Select(key => MapKeyToBlocksLanguageKey(key, projectKey)).ToList();
                await CreateBulkKeyTimelineEntriesAsync(mappedFailedKeys, LogFromConstants.PublishFailed, timelineProjectKey);
            }
        }

        private static string PublishStatus(int failedModules, int modules)
        {
            if (failedModules == 0) return LanguageFileGenerationStatus.Success;
            return failedModules == modules ? LanguageFileGenerationStatus.Failed : LanguageFileGenerationStatus.Partial;
        }

        [LoggerMessage(Level = LogLevel.Information, Message = "++JsonOutputGeneratorService: GenerateAsync finished with Status={Status}")]
        private static partial void LogGenerateFinished(ILogger logger, string status);

        [LoggerMessage(Level = LogLevel.Error, Message = "Failed to write the publish timeline of version {Version} for ProjectKey={ProjectKey}")]
        private static partial void LogPublishTimelineFailed(ILogger logger, Exception exception, int version, string? projectKey);

        public List<UilmFile> ProcessUilmFile(GenerateUilmFilesEvent command, List<Language> languages, List<Key> resourceKeys, BlocksLanguageModule application)
        {
            var keyLang = new Language
            {
                LanguageName = UilmFile.KeyLanguage,
                LanguageCode = UilmFile.KeyLanguage,
            };
            if (languages.FindIndex(x => x.LanguageName == UilmFile.KeyLanguage) == -1)
            {
                languages.Add(keyLang);
            }
            // Ordinal key order, so the same keys always produce the same bytes and hash (spec H11). The sort is
            // stable, so a repeated KeyName still ends with the same value as before.
            var orderedKeys = resourceKeys.OrderBy(k => k.KeyName, StringComparer.Ordinal).ToList();
            List<UilmFile> uilmfiles = new List<UilmFile>();
            foreach (Language language in languages)
            {
                Dictionary<string, object> dictionary = new Dictionary<string, object>();
                if (language.LanguageCode == "key")
                {
                    var flattenedKeys = AssignResourceKeysToDictionaryForKeyMode(resourceKeys, dictionary);
                    if (flattenedKeys > 0)
                    {
                        _logger.LogWarning("Key-mode file for module {ModuleName}: {Count} keys overlap another key's path and were written as flat top-level entries.", application.ModuleName, flattenedKeys);
                    }
                }
                else
                {
                    AssignResourceKeysToDictionary(orderedKeys, language, dictionary);
                }
                UilmFile uilmFile = new UilmFile()
                {
                    Id = Guid.NewGuid().ToString(),
                    Language = language.LanguageCode,
                    ModuleName = application.ModuleName,
                    Content = JsonConvert.SerializeObject(dictionary)
                };

                uilmfiles.Add(uilmFile);
            }
            return uilmfiles;
        }

        private static void AssignResourceKeysToDictionary(
           List<Key> resourceKeys,
           Language language,
           Dictionary<string, object> dictionary)
        {
            resourceKeys.ForEach((Key reosurceKey) =>
            {
                Resource resource = reosurceKey.Resources.FirstOrDefault(reosurce => reosurce.Culture == language.LanguageCode);

                string resourceValue = resource == null ? "[ KEY MISSING ]" : resource.Value;

                dictionary[reosurceKey.KeyName] = resourceValue;
            });
        }

        // The key-mode file is nested by '.' (external consumers read it that way). Nesting cannot hold a key
        // that is also a prefix of another key ("crm.customers" and "crm.customers.noCode"), so the key that
        // does not fit is written as a flat top-level entry instead of being dropped. Keys are sorted so the
        // result does not depend on the order the database returns them in: the shorter key always stays nested.
        // Returns how many keys were written flat.
        private static int AssignResourceKeysToDictionaryForKeyMode(
           List<Key> resourceKeys,
           Dictionary<string, object> dictionary)
        {
            var flattened = 0;
            foreach (var keyName in resourceKeys.Select(k => k.KeyName).Where(k => !string.IsNullOrEmpty(k)).OrderBy(k => k, StringComparer.Ordinal))
            {
                if (TryAssignNested(dictionary, keyName))
                {
                    continue;
                }
                dictionary[keyName] = keyName;
                flattened++;
            }
            return flattened;
        }

        private static bool TryAssignNested(Dictionary<string, object> dictionary, string keyName)
        {
            string[] segments = keyName.Split('.');
            Dictionary<string, object> current = dictionary;

            for (int i = 0; i < segments.Length - 1; i++)
            {
                if (!current.TryGetValue(segments[i], out var next))
                {
                    next = new Dictionary<string, object>();
                    current[segments[i]] = next;
                }
                if (next is not Dictionary<string, object> nested)
                {
                    return false; // a shorter key already occupies this path
                }
                current = nested;
            }

            var leaf = segments[^1];
            if (current.TryGetValue(leaf, out var existing) && existing is Dictionary<string, object>)
            {
                return false; // longer keys already live under this path
            }
            current[leaf] = keyName;
            return true;
        }

        public async Task<bool> SaveUniqeFiles(List<UilmFile> uilmfiles)
        {
            await _keyRepository.DeleteOldUilmFiles(uilmfiles);
            await _keyRepository.SaveNewUilmFiles(uilmfiles);
            return true;
        }

        public async Task<string> GetUilmFile(GetUilmFileRequest request)
        {
            var uilmFile = await _keyRepository.GetUilmFile(request);
            return uilmFile?.Content;
        }
        public async Task<string> GetUilmFile(GetUilmFileRequestForClient request)
        {
            var uilmFile = await _keyRepository.GetUilmFile(request);
            return uilmFile?.Content;
        }

        public async Task SendTranslateAllEvent(TranslateAllRequest request)
        {
            await _messageClient.SendToConsumerAsync(
                new ConsumerMessage<TranslateAllEvent>
                {
                    ConsumerName = Utilities.Constants.TranslateAllKeysQueue,
                    Payload = new TranslateAllEvent
                    {
                        MessageCoRelationId = request.MessageCoRelationId,
                        ProjectKey =BlocksContext.GetContext().TenantId??"",
                        DefaultLanguage = request.DefaultLanguage,
                        ModuleId = string.IsNullOrWhiteSpace(request.ModuleId) ? null : request.ModuleId.Trim()
                    }
                }
            );
        }

        public async Task SendTranslateBlocksLanguageKeyEvent(TranslateBlocksLanguageKeyRequest request)
        {
            await _messageClient.SendToConsumerAsync(
                new ConsumerMessage<TranslateBlocksLanguageKeyEvent>
                {
                    ConsumerName = Utilities.Constants.TranslateBlocksLanguageKeyQueue,
                    Payload = new TranslateBlocksLanguageKeyEvent
                    {
                        MessageCoRelationId = request.MessageCoRelationId,
                        ProjectKey =BlocksContext.GetContext().TenantId??"",
                        DefaultLanguage = request.DefaultLanguage,
                        KeyId = request.KeyId
                    }
                }
            );
        }

        public async Task<BulkKeyActionResponse> SendTranslateBlocksLanguageKeysEvent(TranslateBlocksLanguageKeysRequest request)
        {
            var isFilterForm = request.Filter != null;
            var keyIds = isFilterForm
                ? await ResolveBulkKeyTargetAsync(request.Filter!, request.ExcludedKeyIds, request.ExpectedCount ?? 0)
                : request.KeyIds?.Distinct().ToList() ?? new List<string>();
            var operationId = Guid.NewGuid().ToString();
            var batches = keyIds.Chunk(BulkKeyTarget.TranslateEventBatchSize).ToList();

            // Small events keep each message well under the broker's size limit; they share the operation.
            for (var batchIndex = 0; batchIndex < batches.Count; batchIndex++)
            {
                var batch = batches[batchIndex];
                await _messageClient.SendToConsumerAsync(
                    new ConsumerMessage<TranslateBlocksLanguageKeysEvent>
                    {
                        ConsumerName = Utilities.Constants.TranslateBlocksLanguageKeysQueue,
                        Payload = new TranslateBlocksLanguageKeysEvent
                        {
                            MessageCoRelationId = request.MessageCoRelationId,
                            ProjectKey = BlocksContext.GetContext().TenantId??"",
                            DefaultLanguage = request.DefaultLanguage,
                            KeyIds = batch.ToList(),
                            OperationId = operationId,
                            BatchCount = batches.Count > 1 ? batches.Count : null,
                            BatchIndex = batches.Count > 1 ? batchIndex : null
                        }
                    }
                );
            }

            _logger.LogInformation("Bulk translate queued. Form: {Form}, Count: {Count}", isFilterForm ? "filter" : "ids", keyIds.Count);
            return new BulkKeyActionResponse { IsSuccess = true, MatchedCount = keyIds.Count };
        }

        public async Task SendUilmImportEvent(UilmImportRequest request)
        {
            await _messageClient.SendToConsumerAsync(
                new ConsumerMessage<UilmImportEvent>
                {
                    ConsumerName = Utilities.Constants.UilmImportExportQueue,
                    Payload = new UilmImportEvent
                    {
                        FileId = request.FileId,
                        MessageCoRelationId = request.MessageCoRelationId,
                        ProjectKey = BlocksContext.GetContext().TenantId??""
                    }
                }
            );
        }

        public async Task SendUilmExportEvent(UilmExportRequest request)
        {
            var exportFileId = Guid.NewGuid().ToString();

            await _messageClient.SendToConsumerAsync(
                new ConsumerMessage<UilmExportEvent>
                {
                    ConsumerName = Utilities.Constants.UilmImportExportQueue,
                    Payload = new UilmExportEvent
                    {
                        FileId = exportFileId,
                        MessageCoRelationId = request.MessageCoRelationId,
                        ProjectKey = BlocksContext.GetContext().TenantId??"",
                        AppIds = request.AppIds,
                        CallerTenantId = request.CallerTenantId,
                        EndDate = request.EndDate,
                        StartDate = request.StartDate,
                        Languages = request.Languages,
                        OutputType = request.OutputType,
                        ReferenceFileId = request.ReferenceFileId
                    }
                }
            );
        }

        public async Task SendGenerateUilmFilesEvent(GenerateUilmFilesRequest request)
        {
            await _messageClient.SendToConsumerAsync(
                new ConsumerMessage<GenerateUilmFilesEvent>
                {
                    ConsumerName = Utilities.Constants.UilmQueue,
                    Payload = new GenerateUilmFilesEvent
                    {
                        Guid = request.Guid,
                        ProjectKey = BlocksContext.GetContext().TenantId??"",
                        ModuleId = request.ModuleId,
                        ForceUpload = request.ForceUpload
                    }
                }
            );
        }

        public async Task<bool> ImportUilmFile(UilmImportEvent request)
        {
            _logger.LogInformation("Importing Uilm file with ID: {FileId}", request.FileId);
            var (fileData, stream) = await GetFileStream(request.FileId, request.ProjectKey);
            if (fileData == null)
            {
                _logger.LogError("Uilm file with ID {FileId} not found", request.FileId);
                return false;
            }
            var extension = Path.GetExtension(fileData.Name ?? string.Empty);
            if (extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
            {
                return await ImportExcelFile(stream, fileData);
            }
            if (extension.Equals(".json", StringComparison.OrdinalIgnoreCase))
            {
                return await ImportJsonFile(stream, fileData);
            }
            if (extension.Equals(".csv", StringComparison.OrdinalIgnoreCase))
            {
                return await ImportCsvFile(stream, fileData);
            }
            if (extension.Equals(".xlf", StringComparison.OrdinalIgnoreCase))
            {
                return await ImportXlfFile(stream, fileData);
            }

            LogUnsupportedImportFileType(_logger, extension, request.FileId);
            return false;
        }

        /// <summary>The import step a failure happened in: <c>Parse</c> writes nothing, <c>Write</c> may have written some data.</summary>
        private enum ImportStage
        {
            Parse,
            Write
        }

        /// <summary>
        /// Tracks one import's stage and the modules it may have written to. It flows through <see cref="_importProgress"/>
        /// so the Process* methods keep their signatures; the service is shared by concurrent consumers, so it is not a field.
        /// </summary>
        private sealed class ImportProgress
        {
            public ImportStage Stage { get; private set; } = ImportStage.Parse;
            public HashSet<string> TouchedModuleIds { get; } = new();

            public void StartWriting(IEnumerable<BlocksLanguageModule> modules, params List<BlocksLanguageKey>[] keyLists)
            {
                Stage = ImportStage.Write;
                Touch(modules, keyLists);
            }

            public void Touch(IEnumerable<BlocksLanguageModule> modules, params List<BlocksLanguageKey>[] keyLists)
            {
                foreach (var id in modules.Select(m => m?.ItemId).Concat(keyLists.SelectMany(l => l).Select(k => k?.ModuleId)))
                {
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        TouchedModuleIds.Add(id);
                    }
                }
            }
        }

        private static readonly AsyncLocal<ImportProgress?> _importProgress = new();

        [LoggerMessage(Level = LogLevel.Warning, Message = "ImportUilmFile: unsupported file type {Extension} for FileId {FileId}")]
        private static partial void LogUnsupportedImportFileType(ILogger logger, string extension, string? fileId);

        [LoggerMessage(Level = LogLevel.Error, Message = "{Method}: Failed to import FileId:{Id}, FileName: {Name}, Stage: {Stage}; nothing was written")]
        private static partial void LogImportFailedNothingWritten(ILogger logger, Exception exception, string method, string? id, string? name, ImportStage stage);

        [LoggerMessage(Level = LogLevel.Error, Message = "{Method}: Failed to import FileId:{Id}, FileName: {Name}, Stage: {Stage}; the import was partially applied, re-importing the same file completes it")]
        private static partial void LogImportFailedPartiallyApplied(ILogger logger, Exception exception, string method, string? id, string? name, ImportStage stage);

        [LoggerMessage(Level = LogLevel.Error, Message = "{Method}: Could not recompute the key count of module {ModuleId} after a failed import of FileId:{Id}")]
        private static partial void LogImportRecountFailed(ILogger logger, Exception exception, string method, string moduleId, string? id);

        [LoggerMessage(Level = LogLevel.Error, Message = "GetFileStream: Download failed with status {StatusCode} for FileId {FileId}")]
        private static partial void LogDownloadFailedStatus(ILogger logger, int statusCode, string? fileId);

        [LoggerMessage(Level = LogLevel.Error, Message = "GetFileStream: Download failed for FileId {FileId}")]
        private static partial void LogDownloadFailed(ILogger logger, Exception exception, string? fileId);

        private static ImportProgress BeginImport()
        {
            var progress = new ImportProgress();
            _importProgress.Value = progress;
            return progress;
        }

        /// <summary>
        /// Logs a failed import with its stage. After a write-stage failure the import is partially applied: the touched
        /// modules' key counts are recomputed (best effort), and re-importing the same file completes it.
        /// </summary>
        private async Task ReportImportFailureAsync(string method, FileResponse fileData, ImportProgress progress, Exception ex)
        {
            if (progress.Stage == ImportStage.Parse)
            {
                LogImportFailedNothingWritten(_logger, ex, method, fileData.ItemId, fileData.Name, progress.Stage);
                return;
            }

            LogImportFailedPartiallyApplied(_logger, ex, method, fileData.ItemId, fileData.Name, progress.Stage);

            foreach (var moduleId in progress.TouchedModuleIds)
            {
                try
                {
                    // Same arguments as the recount after a successful import (null-forgiving as the repository is called there).
                    await _keyRepository.UpdateKeysCountOfAppAsync(moduleId, _blocksBaseCommand?.IsExternal ?? false, _blocksBaseCommand?.ClientTenantId!, _blocksBaseCommand?.OrganizationId!).ConfigureAwait(false);
                }
#pragma warning disable CA1031 // best effort: a failed recount is logged and the next module is still recounted.
                catch (Exception countEx)
#pragma warning restore CA1031
                {
                    LogImportRecountFailed(_logger, countEx, method, moduleId, fileData.ItemId);
                }
            }
        }

        private async Task<bool> ImportCsvFile(Stream stream, FileResponse fileData)
        {
            var progress = BeginImport();
            try
            {
                var languageJsonModels = ExtractModelsFromCsv(stream);
                var dbApplications = await GetLanguageApplications(null);
                await ProcessJsonFile(dbApplications, languageJsonModels);

                _logger.LogInformation("ImportCsvFile: Successfully imported FileId:{Id}, FileName: {Name}", fileData.ItemId, fileData.Name);
                return true;
            }
            catch (Exception ex)
            {
                await ReportImportFailureAsync("ImportCsvFile", fileData, progress, ex).ConfigureAwait(false);
                return false;
            }
        }

        // Columns the CSV export writes that are not cultures (CsvOutputGeneratorService), plus the optional flag.
        private static readonly string[] _csvRequiredColumns = { ItemIdColumn, ModuleIdColumn, ModuleColumn, KeyNameColumn };
        private static readonly HashSet<string> _csvSystemColumns = new(StringComparer.Ordinal)
        {
            ItemIdColumn, ModuleIdColumn, ModuleColumn, KeyNameColumn, "IsPartiallyTranslated"
        };
        private const string _characterLengthSuffix = "_CharacterLength";

        private static List<LanguageJsonModel> ExtractModelsFromCsv(Stream stream)
        {
            var dataStream = new MemoryStream();
            if (stream.CanSeek)
            {
                stream.Position = 0;
            }
            stream.CopyTo(dataStream);
            dataStream.Seek(0, SeekOrigin.Begin);

            var config = new CsvConfiguration(CultureInfo.InvariantCulture)
            {
                Delimiter = ",",
                HasHeaderRecord = true,
                // "fr-FR " and " fr-FR" match the culture fr-FR.
                PrepareHeaderForMatch = args => args.Header.Trim()
            };

            using (var reader = new StreamReader(dataStream))
            {
                using (var csv = new CsvReader(reader, config))
                {
                    if (!csv.Read())
                    {
                        throw new InvalidDataException("The CSV file is empty: it has no header row");
                    }
                    csv.ReadHeader();

                    // The parsed header has its quotes removed; names are matched by name, not by position.
                    var headers = (csv.HeaderRecord ?? Array.Empty<string>())
                        .Select(h => h?.Trim())
                        .Where(h => !string.IsNullOrEmpty(h))
                        .Select(h => h!)
                        .ToList();

                    var missingColumns = _csvRequiredColumns.Where(c => !headers.Contains(c, StringComparer.Ordinal)).ToList();
                    if (missingColumns.Count > 0)
                    {
                        throw new InvalidDataException($"The CSV file is missing the required columns {string.Join(", ", missingColumns)}");
                    }

                    // Each culture column maps to its <culture>_CharacterLength column, when there is one.
                    var cultures = new Dictionary<string, string?>();
                    foreach (var header in headers)
                    {
                        if (_csvSystemColumns.Contains(header) || header.EndsWith(_characterLengthSuffix, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var characterLengthColumn = headers.FirstOrDefault(h => h.Equals(header + _characterLengthSuffix, StringComparison.OrdinalIgnoreCase));
                        cultures.TryAdd(header, characterLengthColumn);
                    }

                    var languageJsonModels = new List<LanguageJsonModel>();

                    while (csv.Read())
                    {
                        // Helper method to safely get optional fields
                        bool TryGetField<T>(string fieldName, out T value)
                        {
                            try
                            {
                                if (csv.TryGetField<T>(fieldName, out value))
                                {
                                    return true;
                                }
                            }
                            catch
                            {
                                // Field doesn't exist or conversion failed
                            }
                            value = default(T);
                            return false;
                        }

                        var languageJsonModel = new LanguageJsonModel
                        {
                            _id = csv.GetField<string>(ItemIdColumn),
                            Module = csv.GetField<string>(ModuleColumn),
                            KeyName = csv.GetField<string>(KeyNameColumn),
                            // Resources will be populated from individual culture columns below
                            ModuleId = csv.GetField<string>(ModuleIdColumn),
                            IsPartiallyTranslated = TryGetField<bool>("IsPartiallyTranslated", out bool isPartiallyTranslated) ? isPartiallyTranslated : false,
                        };

                        var resources = new List<Resource>();

                        foreach (var culture in cultures)
                        {
                            var resource = new Resource();
                            resource.Culture = culture.Key;
                            resource.Value = csv.GetField<string>(culture.Key);
                            // Export writes an empty CharacterLength when the key has no resource for this culture
                            resource.CharacterLength = !string.IsNullOrEmpty(culture.Value) && int.TryParse(csv.GetField<string>(culture.Value), out var characterLength) ? characterLength : 0;

                            resources.Add(resource);
                        }

                        languageJsonModel.Resources = resources.ToArray();

                        languageJsonModels.Add(languageJsonModel);
                    }

                    return languageJsonModels;
                }
            }
        }

        private async Task<bool> ImportJsonFile(Stream stream, FileResponse fileData)
        {
            var progress = BeginImport();
            try
            {
                var languageJsonModels = ExtractModelsFromJson(stream);
                var dbApplications = await GetLanguageApplications(null);
                await ProcessJsonFile(dbApplications, languageJsonModels);

                _logger.LogInformation("ImportJsonFile: Successfully imported FileId:{Id}, FileName: {Name}", fileData.ItemId, fileData.Name);

                return true;
            }
            catch (Exception ex)
            {
                await ReportImportFailureAsync("ImportJsonFile", fileData, progress, ex).ConfigureAwait(false);
                return false;
            }
        }

        private async Task ProcessJsonFile(List<BlocksLanguageModule> dbApplications, List<LanguageJsonModel> languageJsonModels)
        {
            var uilmApplicationsToBeInserted = new List<BlocksLanguageModule>();
            var uilmApplicationsToBeUpdated = new List<BlocksLanguageModule>();

            var resourceKeysWithoutId = new List<BlocksLanguageKey>();
            var uilmResourceKeys = new List<BlocksLanguageKey>();
            var oldUilmResourceKeys = new List<BlocksLanguageKey>();

            foreach (var languageJsonModel in languageJsonModels)
            {
                var id = languageJsonModel._id;
                var appId = languageJsonModel.ModuleId;
                var isPartiallyTranslated = languageJsonModel.IsPartiallyTranslated;
                var moduleName = languageJsonModel?.Module;
                var keyName = languageJsonModel.KeyName;

                appId = HandleUilmApplication(dbApplications, uilmApplicationsToBeInserted, uilmApplicationsToBeUpdated, appId,
                    isPartiallyTranslated, moduleName);

                var olduilmResourceKey = await GetUilmResourceKey(appId, keyName);

                // Merge resources: combine existing resources with new ones from import
                var mergedResources = MergeResources(olduilmResourceKey?.Resources, languageJsonModel.Resources);

                BlocksLanguageKey uilmResourceKey = new()
                {
                    KeyName = keyName,
                    Resources = mergedResources,
                    ItemId = id,
                    ModuleId = appId,
                    IsPartiallyTranslated = isPartiallyTranslated,
                    CreateDate = olduilmResourceKey?.CreateDate ?? DateTime.UtcNow,
                    LastUpdateDate = DateTime.UtcNow,
                    Value = string.Empty, // Value field is not exported, set to empty
                    Routes = languageJsonModel.Routes ?? olduilmResourceKey?.Routes
                };

                if (olduilmResourceKey == null)
                {
                    // Key doesn't exist - always generate a new ItemId to avoid conflicts with non-GUID ItemIds from import
                    uilmResourceKey.ItemId = Guid.NewGuid().ToString();
                    resourceKeysWithoutId.Add(uilmResourceKey);
                }
                else
                {
                    // Key exists - use the existing ItemId for update to ensure we update the correct record
                    uilmResourceKey.ItemId = olduilmResourceKey.ItemId;
                    oldUilmResourceKeys.Add(olduilmResourceKey);
                    uilmResourceKeys.Add(uilmResourceKey);
                }
            }

            // Save modules before keys so imported keys never reference a module that isn't stored yet.
            // A module whose name another import already took is reused, and its keys move to it.
            var validUilmApplicationsToBeInserted = uilmApplicationsToBeInserted.Where(x => x != null && x.ModuleName != null).DistinctBy(x => x.ModuleName).ToList();
            var validUilmApplicationsToBeUpdated = uilmApplicationsToBeUpdated.Where(x => x != null && x.ModuleName != null).DistinctBy(x => x.ModuleName).ToList();
            var progress = _importProgress.Value;
            progress?.StartWriting(validUilmApplicationsToBeInserted.Concat(validUilmApplicationsToBeUpdated), uilmResourceKeys, resourceKeysWithoutId);
            await InsertNewModulesBeforeKeysAsync(validUilmApplicationsToBeInserted, uilmResourceKeys, resourceKeysWithoutId);
            // A module whose name was taken was swapped for the existing one; count that one too.
            progress?.Touch(validUilmApplicationsToBeInserted, uilmResourceKeys, resourceKeysWithoutId);
            await SaveUilmApplication(validUilmApplicationsToBeInserted, validUilmApplicationsToBeUpdated, newModulesAlreadyInserted: true);

            await SaveUilmResourceKey(uilmResourceKeys, resourceKeysWithoutId, oldUilmResourceKeys);
            await UpdateUilmApplicationKeyCounts(validUilmApplicationsToBeInserted, validUilmApplicationsToBeUpdated);
        }

        private async Task<List<BlocksLanguageModule>> GetLanguageApplications(List<string> appIds = null)
        {
            List<BlocksLanguageModule> applications = null;

            if (appIds != null && appIds.Count > 0)
            {
                applications = await _keyRepository.GetUilmApplications<BlocksLanguageModule>(x => appIds.Contains(x.ItemId));
            }
            else
            {
                applications = await _keyRepository.GetUilmApplications<BlocksLanguageModule>(x => true);
            }

            return applications;
        }

        private static List<LanguageJsonModel> ExtractModelsFromJson(Stream stream)
        {
            List<LanguageJsonModel> languageJsonModels;
            var memoryStream = stream as MemoryStream;
            var dataStream = new MemoryStream();
            dataStream.Write(memoryStream.ToArray(), 0, (memoryStream.ToArray()).Length);
            dataStream.Seek(0, SeekOrigin.Begin);

            using (var file = new StreamReader(dataStream))
            {
                using (var reader = new JsonTextReader(file))
                {
                    var serializer = new JsonSerializer();
                    languageJsonModels = serializer.Deserialize<List<LanguageJsonModel>>(reader);
                }
            }

            return languageJsonModels;
        }

        private async Task<(FileResponse, Stream)> GetFileStream(string fileId, string projectKey)
        {

            var fileData = await _storageDriverService.GetUrlForDownloadFileAsync(new GetFileRequest
            {
                FileId = fileId,
               // ProjectKey = projectKey
            });
            if (fileData is null)
            {
                _logger.LogError("ImportUilmFile: File data is null with the file Id: {Id}", fileId);
                return (null, null);
            }

            var stream = await GetFileStream(fileData);
            if (stream is null)
            {
                _logger.LogError("ImportUilmFile: File stream is null with the file Id: {Id}", fileId);
                return (null, null);
            }

            _logger.LogInformation("ImportUilmFile: Fetched FileContent for FileId={FileId} FileName={FileDataName}.", fileId, fileData.Name);

            return (fileData, stream);
        }

        /// <summary>
        /// Downloads a stored file. Returns null (with a log) when the download fails, so callers report a failed
        /// import or export instead of failing later on an empty stream.
        /// </summary>
        private async Task<Stream?> GetFileStream(FileResponse fileData)
        {
            using var httpClient = _serviceProvider.GetRequiredService<IHttpClientFactory>().CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, fileData.Url);
            request.Headers.Add("X-Blocks-Key", BlocksContext.GetContext()?.TenantId);

            try
            {
                using var response = await httpClient.SendAsync(request).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    LogDownloadFailedStatus(_logger, (int)response.StatusCode, fileData.ItemId);
                    return null;
                }

                var memoryStream = new MemoryStream();
                await response.Content.CopyToAsync(memoryStream);
                memoryStream.Position = 0;
                return memoryStream;
            }
            catch (HttpRequestException ex)
            {
                LogDownloadFailed(_logger, ex, fileData.ItemId);
                return null;
            }
        }

        private async Task<bool> ImportExcelFile(Stream stream, FileResponse fileData)
        {
            var progress = BeginImport();
            try
            {
                using XLWorkbook workbook = new XLWorkbook(stream);
                IXLWorksheet worksheet = workbook.Worksheets.First();
                worksheet.Columns().Unhide();

                // header value, column letter
                Dictionary<string, string> columns = new Dictionary<string, string>();
                Dictionary<string, string> languages = new Dictionary<string, string>();

                List<string> systemColumns = new List<string>() { ItemIdColumn, ModuleIdColumn, ModuleColumn, KeyNameColumn };
                List<BlocksLanguageKey> blocksLanguageKeys = new List<BlocksLanguageKey>();

                foreach (IXLColumn col in worksheet.Columns())
                {
                    string columnLetter = col.ColumnLetter();
                    string header = worksheet.Cell(1, columnLetter).Value.ToString();
                    if (!string.IsNullOrEmpty(header) && !columns.ContainsKey(header))
                    {
                        columns.Add(header.Trim(), columnLetter);
                    }

                    if (!string.IsNullOrEmpty(header) && !systemColumns.Contains(header) && !languages.ContainsKey(header))
                    {
                        languages.Add(header.Trim(), columnLetter);
                    }
                }

                if (columns.Count == 0)
                {
                    _logger.LogError("ImportExcelFile: No column found in the excel FileId: {Id}, FileName: {Name}", fileData.ItemId, fileData.Name);
                    return false;
                }

                _logger.LogInformation("ImportExcelFile: Detected {ColumnsCount} columns={Columns} in FileName={FileDataName}", columns.Count, string.Join(", ", columns.Select(x => x.Key).ToList()), fileData.Name);
                _logger.LogInformation("ImportExcelFile: Detected {LanguagesCount} cultures={Cultures} in FileName={FileDataName}", languages.Count, string.Join(", ", languages.Select(x => x.Key).ToList()), fileData.Name);

                // Validate required columns exist
                var requiredColumns = new[] { ItemIdColumn, ModuleIdColumn, ModuleColumn, KeyNameColumn };
                var missingColumns = requiredColumns.Where(col => !columns.ContainsKey(col)).ToList();
                if (missingColumns.Any())
                {
                    _logger.LogError("ImportExcelFile: Missing required columns {MissingColumns} in FileId: {Id}, FileName: {Name}", string.Join(", ", missingColumns), fileData.ItemId, fileData.Name);
                    return false;
                }

                await ProcessExcelCells(worksheet, columns, languages, blocksLanguageKeys);

                _logger.LogInformation("ImportExcelFile: Successfully imported FileId:{Id}, FileName: {Name}", fileData.ItemId, fileData.Name);

                return true;
            }
            catch (Exception ex)
            {
                await ReportImportFailureAsync("ImportExcelFile", fileData, progress, ex).ConfigureAwait(false);
                return false;
            }
        }

        private async Task<bool> ImportXlfFile(Stream stream, FileResponse fileData)
        {
            var progress = BeginImport();
            try
            {
                // Validate filename pattern - only accept messages.xlf (base) or messages.{lang}.xlf (language files)
                if (!IsValidXlfFileName(fileData.Name, out var extractedLanguageCode, out var isBaseFile))
                {
                    _logger.LogWarning("ImportXlfFile: Ignoring file {FileName} - filename does not match expected pattern (messages.xlf or messages.{{lang}}.xlf)", fileData.Name);
                    return false;
                }

                // Get all languages from the database for mapping
                var dbLanguages = await _languageManagementService.GetLanguagesAsync();

                // Map the extracted language code to the full database language code
                string? mappedLanguageCode = null;
                if (!isBaseFile && !string.IsNullOrEmpty(extractedLanguageCode))
                {
                    mappedLanguageCode = MapToDbLanguageCode(extractedLanguageCode, dbLanguages);
                    if (mappedLanguageCode == null)
                    {
                        _logger.LogWarning("ImportXlfFile: No matching language found in database for language code '{LanguageCode}' from file {FileName}. Ignoring file.",
                            extractedLanguageCode, fileData.Name);
                        return false;
                    }
                    else
                    {
                        _logger.LogInformation("ImportXlfFile: Mapped language code '{OriginalCode}' to '{MappedCode}'",
                            extractedLanguageCode, mappedLanguageCode);
                    }
                }

                _logger.LogInformation("ImportXlfFile: Processing file {FileName}, IsBaseFile: {IsBaseFile}, TargetLanguage: {TargetLanguage}",
                    fileData.Name, isBaseFile, mappedLanguageCode ?? "N/A");

                var languageJsonModels = ExtractModelsFromXlf(stream, mappedLanguageCode, isBaseFile, dbLanguages);
                var dbApplications = await GetLanguageApplications(null);
                await ProcessXlfFile(dbApplications, languageJsonModels);

                _logger.LogInformation("ImportXlfFile: Successfully imported FileId:{Id}, FileName: {Name}", fileData.ItemId, fileData.Name);
                return true;
            }
            catch (Exception ex)
            {
                await ReportImportFailureAsync("ImportXlfFile", fileData, progress, ex).ConfigureAwait(false);
                return false;
            }
        }

        /// <summary>
        /// Maps a language code extracted from filename to the full language code in the database.
        /// Supports matching by:
        /// - Exact match (e.g., "de-DE" matches "de-DE")
        /// - Prefix match (e.g., "de" matches "de-DE")
        /// - Case-insensitive matching
        /// </summary>
        /// <param name="fileLanguageCode">Language code extracted from filename (e.g., "de", "en", "de-DE")</param>
        /// <param name="dbLanguages">List of languages from database</param>
        /// <returns>The matched database language code, or null if no match found</returns>
        private static string? MapToDbLanguageCode(string? fileLanguageCode, List<Language>? dbLanguages)
        {
            if (string.IsNullOrEmpty(fileLanguageCode) || dbLanguages == null || !dbLanguages.Any())
                return null;

            // First, try exact match (case-insensitive)
            var exactMatch = dbLanguages.FirstOrDefault(l =>
                string.Equals(l.LanguageCode, fileLanguageCode, StringComparison.OrdinalIgnoreCase));
            if (exactMatch != null)
                return exactMatch.LanguageCode;

            // Second, try prefix match (e.g., "de" matches "de-DE")
            var prefixMatch = dbLanguages.FirstOrDefault(l =>
                l.LanguageCode != null &&
                l.LanguageCode.StartsWith(fileLanguageCode + "-", StringComparison.OrdinalIgnoreCase));
            if (prefixMatch != null)
                return prefixMatch.LanguageCode;

            return null;
        }

        /// <summary>
        /// Validates if the XLF filename matches the expected pattern.
        /// Base file must be exactly "messages.xlf"
        /// Language files must be exactly "messages.{languageCode}.xlf" (e.g., messages.de.xlf, messages.en.xlf)
        /// </summary>
        /// <param name="fileName">The filename to validate</param>
        /// <param name="languageCode">Output: the extracted language code (null for base file)</param>
        /// <param name="isBaseFile">Output: true if this is the base file (messages.xlf)</param>
        /// <returns>True if the filename matches the expected pattern, false otherwise</returns>
        private static bool IsValidXlfFileName(string fileName, out string? languageCode, out bool isBaseFile)
        {
            languageCode = null;
            isBaseFile = false;

            if (string.IsNullOrEmpty(fileName))
                return false;

            // Check for exact base file name: messages.xlf
            if (fileName.Equals("messages.xlf", StringComparison.OrdinalIgnoreCase))
            {
                isBaseFile = true;
                return true;
            }

            // Check for language file pattern: messages.{lang}.xlf
            if (!fileName.StartsWith("messages.", StringComparison.OrdinalIgnoreCase) ||
                !fileName.EndsWith(".xlf", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            // Extract language code from messages.{lang}.xlf
            var nameWithoutExtension = fileName[..^4]; // Remove .xlf
            var parts = nameWithoutExtension.Split('.');

            // Should be exactly ["messages", "lang"] - no additional parts
            if (parts.Length != 2)
                return false;

            var potentialLanguage = parts[1];

            // Language codes are typically 2-5 characters (e.g., "en", "de", "fr", "en-US", "zh-CN")
            // They should contain only letters and possibly a hyphen
            if (potentialLanguage.Length >= 2 && potentialLanguage.Length <= 10 &&
                potentialLanguage.All(c => char.IsLetter(c) || c == '-'))
            {
                languageCode = potentialLanguage;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Extracts language models from XLF file.
        /// </summary>
        /// <param name="stream">The XLF file stream</param>
        /// <param name="targetLanguageFromFileName">The target language extracted from filename and mapped to DB (null for base files)</param>
        /// <param name="isBaseFile">Whether this is a base file (keys only, no translations)</param>
        /// <param name="dbLanguages">List of languages from database for mapping source language</param>
        /// <returns>List of language models extracted from the file</returns>
        private static List<LanguageJsonModel> ExtractModelsFromXlf(Stream stream, string? targetLanguageFromFileName = null, bool isBaseFile = false, List<Language>? dbLanguages = null)
        {
            var memoryStream = stream as MemoryStream;
            var dataStream = new MemoryStream();
            dataStream.Write(memoryStream.ToArray(), 0, memoryStream.ToArray().Length);
            dataStream.Seek(0, SeekOrigin.Begin);

            XNamespace ns = "urn:oasis:names:tc:xliff:document:1.2";
            var document = XDocument.Load(dataStream);

            var languageJsonModels = new Dictionary<string, LanguageJsonModel>();

            // Parse all <file> elements
            var fileElements = document.Root?.Elements(ns + "file");
            if (fileElements == null)
            {
                return new List<LanguageJsonModel>();
            }

            foreach (var fileElement in fileElements)
            {
                // Use target language from filename if provided (already mapped), otherwise fall back to XML attribute and map it
                var targetLanguage = targetLanguageFromFileName ??
                    MapToDbLanguageCode(fileElement.Attribute("target-language")?.Value, dbLanguages) ??
                    fileElement.Attribute("target-language")?.Value;
                var moduleName = fileElement.Attribute("original")?.Value;

                var body = fileElement.Element(ns + "body");
                if (body == null) continue;

                // Parse all <trans-unit> elements
                var transUnits = body.Elements(ns + "trans-unit");
                foreach (var transUnit in transUnits)
                {
                    var transUnitId = transUnit.Attribute("id")?.Value;
                    // Trim whitespace from keyName to prevent duplicate entries due to leading/trailing spaces
                    var keyName = transUnit.Element(ns + "source")?.Value?.Trim();
                    if (string.IsNullOrEmpty(keyName)) continue;

                    // Extract ItemId from trans-unit id (format: ItemId_Culture)

                    var targetElement = transUnit.Element(ns + "target");
                    var noteElements = transUnit.Elements(ns + "note");

                    var targetValue = targetElement?.Value;
                    var targetState = targetElement?.Attribute("state")?.Value;

                    // Extract metadata from notes
                    var routes = new List<string>();
                    int characterLength = 0;

                    foreach (var note in noteElements)
                    {
                        var noteValue = note.Value;
                        if (noteValue.StartsWith("Module:"))
                        {
                            // Module name is already in fileElement.Attribute("original")
                        }
                        else if (noteValue.StartsWith("Routes:"))
                        {
                            var routesStr = noteValue.Replace("Routes:", "").Trim();
                            routes = routesStr.Split(',').Select(r => r.Trim()).ToList();
                        }
                        else if (noteValue.StartsWith("CharacterLength:"))
                        {
                            var charLengthStr = noteValue.Replace("CharacterLength:", "").Trim();
                            int.TryParse(charLengthStr, out characterLength);
                        }
                    }

                    // Create or update LanguageJsonModel
                    if (!languageJsonModels.ContainsKey(keyName))
                    {
                        languageJsonModels[keyName] = new LanguageJsonModel
                        {
                            _id = transUnitId,
                            Module = moduleName,
                            KeyName = keyName,
                            Resources = new List<Resource>().ToArray(),
                            Routes = routes,
                            IsPartiallyTranslated = targetState == "needs-translation"
                        };
                    }

                    var model = languageJsonModels[keyName];

                    // Add or update resources
                    var resourceList = model.Resources?.ToList() ?? new List<Resource>();

                    // For base files, only import the key without any translations
                    // Do not add any language resources - existing translations should be preserved
                    if (isBaseFile)
                    {
                        // Base file: just import the key, no resources added
                        // The key will be created/updated but existing translations are preserved via MergeResources
                    }
                    else
                    {
                        if (!string.IsNullOrEmpty(targetLanguage))
                        {
                            var targetResource = resourceList.FirstOrDefault(r => r.Culture == targetLanguage);
                            if (targetResource == null)
                            {
                                resourceList.Add(new Resource
                                {
                                    Culture = targetLanguage,
                                    Value = targetValue ?? string.Empty,
                                    CharacterLength = characterLength
                                });
                            }
                            else
                            {
                                // Update existing target resource
                                targetResource.Value = targetValue ?? string.Empty;
                                targetResource.CharacterLength = characterLength;
                            }
                        }
                    }

                    model.Resources = resourceList.ToArray();
                }
            }

            return languageJsonModels.Values.ToList();
        }

        /// <summary>
        /// Processes XLF file data using atomic upsert operations for concurrent import safety.
        /// This is a separate function from ProcessJsonFile to handle XLF-specific requirements.
        /// </summary>
        private async Task ProcessXlfFile(List<BlocksLanguageModule> dbApplications, List<LanguageJsonModel> languageJsonModels)
        {
            var uilmApplicationsToBeInserted = new List<BlocksLanguageModule>();
            var uilmApplicationsToBeUpdated = new List<BlocksLanguageModule>();

            // Collect all keys to be upserted - we don't need to separate insert/update anymore
            // The upsert operation handles both cases atomically with resource merging
            var allResourceKeys = new List<BlocksLanguageKey>();
            var resourceKeysWithoutId = new List<BlocksLanguageKey>();
            var uilmResourceKeys = new List<BlocksLanguageKey>();
            var oldUilmResourceKeys = new List<BlocksLanguageKey>();

            // Batch fetch existing keys to reduce DB round trips
            var keyIdentifiers = languageJsonModels
                .Select(m => new { ModuleId = m.ModuleId, KeyName = m.KeyName })
                .Distinct()
                .ToList();

            // Get all existing keys in one query for timeline tracking
            var existingKeysDict = new Dictionary<string, BlocksLanguageKey>();
            if (keyIdentifiers.Any())
            {
                var moduleIds = keyIdentifiers.Select(k => k.ModuleId).Distinct().ToList();
                var existingKeys = await _keyRepository.GetUilmResourceKeys(
                    x => moduleIds.Contains(x.ModuleId),
                    _blocksBaseCommand?.ClientTenantId);

                foreach (var key in existingKeys)
                {
                    var lookupKey = $"{key.ModuleId}|{key.KeyName}";
                    existingKeysDict.TryAdd(lookupKey, key);
                }
            }

            foreach (var languageJsonModel in languageJsonModels)
            {
                var id = languageJsonModel._id;
                var appId = languageJsonModel.ModuleId;
                var isPartiallyTranslated = languageJsonModel.IsPartiallyTranslated;
                var moduleName = languageJsonModel?.Module;
                var keyName = languageJsonModel.KeyName;

                appId = HandleUilmApplication(dbApplications, uilmApplicationsToBeInserted, uilmApplicationsToBeUpdated, appId, isPartiallyTranslated,
                    moduleName);

                // Look up existing key from pre-fetched dictionary
                var lookupKey = $"{appId}|{keyName}";
                existingKeysDict.TryGetValue(lookupKey, out var olduilmResourceKey);

                // Build the resource key - resources will be merged atomically by the upsert
                // We pass the new resources only; the DB-level merge handles combining with existing
                BlocksLanguageKey uilmResourceKey = new()
                {
                    KeyName = keyName,
                    Resources = languageJsonModel.Resources, // Don't merge here - let upsert handle it atomically
                    ItemId = olduilmResourceKey?.ItemId ?? id ?? Guid.NewGuid().ToString(),
                    ModuleId = appId,
                    IsPartiallyTranslated = isPartiallyTranslated,
                    CreateDate = olduilmResourceKey?.CreateDate ?? DateTime.UtcNow,
                    LastUpdateDate = DateTime.UtcNow,
                    Value = string.Empty,
                    Routes = languageJsonModel.Routes ?? olduilmResourceKey?.Routes,
                    TenantId = CurrentTenantId
                };

                allResourceKeys.Add(uilmResourceKey);

                // Track for timeline - separate into existing vs new for proper logging
                if (olduilmResourceKey == null)
                {
                    resourceKeysWithoutId.Add(uilmResourceKey);
                }
                else
                {
                    oldUilmResourceKeys.Add(olduilmResourceKey);
                    uilmResourceKeys.Add(uilmResourceKey);
                }
            }

            // Save modules before keys so imported keys never reference a module that isn't stored yet.
            // A module whose name another import already took is reused, and its keys move to it.
            var validUilmApplicationsToBeInserted = uilmApplicationsToBeInserted.Where(x => x != null && x.ModuleName != null).DistinctBy(x => x.ModuleName).ToList();
            var validUilmApplicationsToBeUpdated = uilmApplicationsToBeUpdated.Where(x => x != null && x.ModuleName != null).DistinctBy(x => x.ModuleName).ToList();
            var progress = _importProgress.Value;
            progress?.StartWriting(validUilmApplicationsToBeInserted.Concat(validUilmApplicationsToBeUpdated), uilmResourceKeys, resourceKeysWithoutId);
            await InsertNewModulesBeforeKeysAsync(validUilmApplicationsToBeInserted, uilmResourceKeys, resourceKeysWithoutId);
            // A module whose name was taken was swapped for the existing one; count that one too.
            progress?.Touch(validUilmApplicationsToBeInserted, uilmResourceKeys, resourceKeysWithoutId);
            await SaveUilmApplication(validUilmApplicationsToBeInserted, validUilmApplicationsToBeUpdated, newModulesAlreadyInserted: true);

            await SaveXlfResourceKeys(uilmResourceKeys, resourceKeysWithoutId, oldUilmResourceKeys);
            await UpdateUilmApplicationKeyCounts(validUilmApplicationsToBeInserted, validUilmApplicationsToBeUpdated);
        }

        /// <summary>
        /// Saves XLF resource keys using atomic upsert operations for concurrent import safety.
        /// This is a separate function from SaveUilmResourceKey to handle XLF-specific requirements.
        /// </summary>
        private async Task SaveXlfResourceKeys(List<BlocksLanguageKey> uilmResourceKeys, List<BlocksLanguageKey> resourceKeysWithoutId, List<BlocksLanguageKey> oldUilmResourceKeys = null)
        {
            var importOperationId = Guid.NewGuid().ToString();

            // Combine all keys and use upsert with merge to handle concurrent imports safely
            var allKeys = new List<BlocksLanguageKey>();
            allKeys.AddRange(uilmResourceKeys);
            allKeys.AddRange(resourceKeysWithoutId);

            if (allKeys.Any())
            {
                // Use upsert with resource merging - this is atomic and handles concurrent imports
                var (upsertedCount, modifiedCount) = await _keyRepository.UpsertResourceKeysWithMergeAsync(allKeys, _blocksBaseCommand?.ClientTenantId);

                // Create timeline entries for all keys
                foreach (var resourceKey in uilmResourceKeys)
                {
                    try
                    {
                        await CreateKeyTimelineEntryAsync(oldUilmResourceKeys?.FirstOrDefault(x => x.ItemId == resourceKey.ItemId), resourceKey, LogFromConstants.UilmImportUpdate, importOperationId);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to create timeline entry for updated Key {KeyId} during XLF import: {Error}", resourceKey.ItemId, ex.Message);
                    }
                }

                foreach (var resourceKey in resourceKeysWithoutId)
                {
                    try
                    {
                        await CreateKeyTimelineEntryAsync(null, resourceKey, LogFromConstants.UilmImportInsert, importOperationId);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to create timeline entry for new Key {KeyId} during XLF import: {Error}", resourceKey.ItemId, ex.Message);
                    }
                }

                _logger.LogInformation("SaveXlfResourceKeys: Upserted {UpsertedCount} keys, Modified {ModifiedCount} keys", upsertedCount, modifiedCount);
            }
        }

        private async Task ProcessExcelCells(IXLWorksheet worksheet, Dictionary<string, string> columns, Dictionary<string, string> languages,
            List<BlocksLanguageKey> uilmResourceKeys)
        {
            List<BlocksLanguageKey> oldUilmResourceKeys = new List<BlocksLanguageKey>();
            List<BlocksLanguageModule> dbApplications = await _moduleManagementService.GetModulesAsync();

            var uilmApplicationsToBeInserted = new List<BlocksLanguageModule>();
            var uilmApplicationsToBeUpdated = new List<BlocksLanguageModule>();

            var resourceKeysWithoutId = new List<BlocksLanguageKey>();
            var cultures = languages.Where(x => !x.Key.Contains("_CharacterLength")).ToDictionary(x => x.Key, y => y.Value);
            var excelRows = worksheet.RowsUsed().Count();

            _logger.LogInformation("ImportExcelFile: {Excelrows} UilmResourceKeys Found!", excelRows - 1);

            for (int i = 2; i <= excelRows; i++)
            {
                string id = worksheet.Cell(i, columns[ItemIdColumn]).Value.ToString();
                string moduleId = worksheet.Cell(i, columns[ModuleIdColumn]).Value.ToString();
                string moduleName = worksheet.Cell(i, columns[ModuleColumn]).Value.ToString();
                string keyName = worksheet.Cell(i, columns[KeyNameColumn]).Value.ToString();
                // Note: Resources column is not required as resources are populated from language columns
                moduleId = HandleUilmApplication(dbApplications, uilmApplicationsToBeInserted, uilmApplicationsToBeUpdated, moduleId, false, moduleName);

                BlocksLanguageKey uilmResourceKey = new()
                {
                    KeyName = keyName,
                    ItemId = id,
                    ModuleId = moduleId,
                    LastUpdateDate = DateTime.UtcNow,
                    CreateDate = DateTime.UtcNow
                };

                uilmResourceKey.Resources = new Resource[cultures.Count];

                int j = 0;
                foreach (KeyValuePair<string, string> lang in cultures)
                {
                    string resourceValue = worksheet.Cell(i, lang.Value).Value.ToString();
                    int characterLength = 0;
                    
                    uilmResourceKey.Resources[j++] = (new Resource() { Culture = lang.Key, Value = resourceValue, CharacterLength = characterLength });
                }

                var olduilmResourceKey = await GetUilmResourceKey(uilmResourceKey.ModuleId, uilmResourceKey.KeyName);

                if (olduilmResourceKey == null)
                {
                    // Key doesn't exist - always generate a new ItemId to avoid conflicts with non-GUID ItemIds from import
                    uilmResourceKey.ItemId = Guid.NewGuid().ToString();
                    resourceKeysWithoutId.Add(uilmResourceKey);
                }
                else
                {
                    // Key exists - use the existing ItemId for update to ensure we update the correct record
                    uilmResourceKey.ItemId = olduilmResourceKey.ItemId;
                    oldUilmResourceKeys.Add(olduilmResourceKey);
                    uilmResourceKeys.Add(uilmResourceKey);
                }
            }

            // Save modules before keys so imported keys never reference a module that isn't stored yet.
            // A module whose name another import already took is reused, and its keys move to it.
            var distinctUilmApplicationsToBeInserted = uilmApplicationsToBeInserted.DistinctBy(x => x.ModuleName).ToList();
            var distinctUilmApplicationsToBeUpdated = uilmApplicationsToBeUpdated.DistinctBy(x => x.ModuleName).ToList();
            var progress = _importProgress.Value;
            progress?.StartWriting(distinctUilmApplicationsToBeInserted.Concat(distinctUilmApplicationsToBeUpdated), uilmResourceKeys, resourceKeysWithoutId);
            await InsertNewModulesBeforeKeysAsync(distinctUilmApplicationsToBeInserted, uilmResourceKeys, resourceKeysWithoutId);
            // A module whose name was taken was swapped for the existing one; count that one too.
            progress?.Touch(distinctUilmApplicationsToBeInserted, uilmResourceKeys, resourceKeysWithoutId);
            await SaveUilmApplication(distinctUilmApplicationsToBeInserted, distinctUilmApplicationsToBeUpdated, newModulesAlreadyInserted: true);

            await SaveUilmResourceKey(uilmResourceKeys, resourceKeysWithoutId, oldUilmResourceKeys);
            await UpdateUilmApplicationKeyCounts(distinctUilmApplicationsToBeInserted, distinctUilmApplicationsToBeUpdated);
        }

        private static string HandleUilmApplication(List<BlocksLanguageModule> dbApplications, List<BlocksLanguageModule> uilmApplicationsToBeInserted,
            List<BlocksLanguageModule> uilmApplicationsToBeUpdated, string appId, bool isPartiallyTranslated, string moduleName)
        {
            if (string.IsNullOrWhiteSpace(appId))
            {
                appId = HandleApplicationWithoutAppId(dbApplications, uilmApplicationsToBeInserted, uilmApplicationsToBeUpdated, moduleName);
            }
            else
            {
                HandleApplicationWithAppId(dbApplications, uilmApplicationsToBeInserted, uilmApplicationsToBeUpdated, appId, moduleName);
            }

            return appId;
        }

        private static string HandleApplicationWithoutAppId(List<BlocksLanguageModule> dbApplications, List<BlocksLanguageModule> uilmApplicationsToBeInserted,
            List<BlocksLanguageModule> uilmApplicationsToBeUpdated, string moduleName)
        {
            string appId;
            var application = dbApplications?.FirstOrDefault(x => x.ModuleName == moduleName);
            if (application != null)
            {
                appId = application.ItemId;
                application.ModuleName = moduleName;

                var alreadyAddedToUpdateList = uilmApplicationsToBeUpdated.FirstOrDefault(x => x.ModuleName == moduleName);
                if (alreadyAddedToUpdateList is null)
                {
                    uilmApplicationsToBeUpdated.Add(application);
                }
            }
            else
            {
                var alreadyInsertedToApp = uilmApplicationsToBeInserted.FirstOrDefault(x => x.ModuleName == moduleName);
                if (alreadyInsertedToApp is null)
                {
                    var app = CreateImportedModule(Guid.NewGuid().ToString(), moduleName);

                    uilmApplicationsToBeInserted.Add(app);
                    appId = app.ItemId;
                }
                else
                {
                    appId = alreadyInsertedToApp.ItemId;
                }
            }

            return appId;
        }

        private static void HandleApplicationWithAppId(List<BlocksLanguageModule> dbApplications, List<BlocksLanguageModule> uilmApplicationsToBeInserted, List<BlocksLanguageModule> uilmApplicationsToBeUpdated,
            string appId, string moduleName)
        {
            var application = dbApplications?.FirstOrDefault(x => x.ItemId == appId);
            if (application != null)
            {
                application.ModuleName = moduleName;

                var alreadyAddedToUpdateList = uilmApplicationsToBeUpdated.FirstOrDefault(x => x.ItemId == appId);
                if (alreadyAddedToUpdateList is null)
                {
                    uilmApplicationsToBeUpdated.Add(application);
                }
            }
            else
            {
                var alreadyAddedToInsertList = uilmApplicationsToBeInserted.FirstOrDefault(x => x.ItemId == appId);
                if (alreadyAddedToInsertList is null)
                {
                    BlocksLanguageModule uilmApplication = CreateImportedModule(appId, moduleName);

                    uilmApplicationsToBeInserted.Add(uilmApplication);

                }
            }
        }

        private static BlocksLanguageModule CreateImportedModule(string itemId, string moduleName)
        {
            var context = BlocksContext.GetContext();
            var now = DateTime.UtcNow;

            return new BlocksLanguageModule
            {
                ItemId = itemId,
                ModuleName = moduleName,
                CreateDate = now,
                LastUpdateDate = now,
                CreatedBy = context?.UserId,
                LastUpdatedBy = context?.UserId,
                TenantId = context?.TenantId,
            };
        }

        /// <summary>
        /// Merges resources from import with existing resources.
        /// New resources override existing ones for the same culture.
        /// Existing resources for cultures not in the import are preserved.
        /// </summary>
        /// <param name="existingResources">Resources from the existing key in database</param>
        /// <param name="newResources">Resources from the import file</param>
        /// <returns>Merged array of resources</returns>
        private static Resource[] MergeResources(Resource[]? existingResources, Resource[]? newResources)
        {
            if (existingResources == null || existingResources.Length == 0)
            {
                return newResources ?? Array.Empty<Resource>();
            }

            if (newResources == null || newResources.Length == 0)
            {
                return existingResources;
            }

            // Start with existing resources as a dictionary for easy lookup
            var mergedDict = existingResources.ToDictionary(r => r.Culture, r => r);

            // Add or update with new resources
            foreach (var newResource in newResources)
            {
                if (string.IsNullOrEmpty(newResource.Culture))
                    continue;

                // Only update if the new resource has a value (don't overwrite with empty values)
                if (!string.IsNullOrEmpty(newResource.Value))
                {
                    mergedDict[newResource.Culture] = newResource;
                }
                else if (!mergedDict.ContainsKey(newResource.Culture))
                {
                    // Add new culture even if empty (for tracking purposes)
                    mergedDict[newResource.Culture] = newResource;
                }
            }

            return mergedDict.Values.ToArray();
        }

        private async Task<BlocksLanguageKey> GetUilmResourceKey(string appId, string keyName)
        {
            if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(keyName)) return null;

            return await _keyRepository.GetUilmResourceKey(x => x.ModuleId == appId && x.KeyName == keyName, _blocksBaseCommand?.ClientTenantId);
        }

        private async Task SaveUilmResourceKey(List<BlocksLanguageKey> uilmResourceKeys, List<BlocksLanguageKey> resourceKeysWithoutId, List<BlocksLanguageKey> oldUilmResourceKeys = null)
        {
            var importOperationId = Guid.NewGuid().ToString();

            if (uilmResourceKeys.Any())
            {
                long? updateCount = 0;

                updateCount = await _keyRepository.UpdateUilmResourceKeysForChangeAll(uilmResourceKeys);

                // Create timeline entries for updated keys
                foreach (var resourceKey in uilmResourceKeys)
                {
                    try
                    {
                        await CreateKeyTimelineEntryAsync(oldUilmResourceKeys.FirstOrDefault(x => x.ItemId == resourceKey.ItemId), resourceKey, LogFromConstants.UilmImportUpdate, importOperationId);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to create timeline entry for updated Key {KeyId} during UilmImport: {Error}", resourceKey.ItemId, ex.Message);
                    }
                }

                _logger.LogInformation("SaveUilmResourceKey: Updated UilmResourceKeys:{Count}", updateCount);
            }
            if (resourceKeysWithoutId.Any())
            {
                // One row per ModuleId + KeyName even if the file repeats a key; with the unique key index
                // a repeat would otherwise fail the import partway.
                var newKeys = MergeRepeatedNewKeys(resourceKeysWithoutId);
                var mergedIntoExisting = await _keyRepository.InsertOrMergeResourceKeysAsync(newKeys) ?? new List<BlocksLanguageKey>();
                if (mergedIntoExisting.Count > 0)
                {
                    _logger.LogInformation("SaveUilmResourceKey: {Count} new keys were created meanwhile by another writer and were merged into it", mergedIntoExisting.Count);
                }
                var insertedKeys = newKeys.Except(mergedIntoExisting).ToList();

                // Create timeline entries for inserted keys
                foreach (var resourceKey in insertedKeys)
                {
                    try
                    {
                        await CreateKeyTimelineEntryAsync(null, resourceKey, LogFromConstants.UilmImportInsert, importOperationId);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to create timeline entry for new Key {KeyId} during UilmImport: {Error}", resourceKey.ItemId, ex.Message);
                    }
                }

                _logger.LogInformation("SaveUilmResourceKey: Inserted UilmResourceKeys:{Count}", insertedKeys.Count);
            }
        }

        /// <summary>
        /// Folds keys an import repeats (same ModuleId + KeyName) into the first occurrence; later
        /// translations win per culture, as they would have when written one after another.
        /// </summary>
        private static List<BlocksLanguageKey> MergeRepeatedNewKeys(List<BlocksLanguageKey> keys)
        {
            var merged = new List<BlocksLanguageKey>();
            var byKey = new Dictionary<(string ModuleId, string KeyName), BlocksLanguageKey>();
            foreach (var key in keys)
            {
                if (byKey.TryGetValue((key.ModuleId, key.KeyName), out var first))
                {
                    first.Resources = MergeResources(first.Resources, key.Resources);
                    first.Routes = key.Routes ?? first.Routes;
                    continue;
                }

                byKey[(key.ModuleId, key.KeyName)] = key;
                merged.Add(key);
            }

            return merged;
        }

        /// <summary>
        /// Saves an import's new modules before its keys. A module whose name another import took
        /// meanwhile is not created again: the import's keys move to the existing module instead.
        /// </summary>
        private async Task InsertNewModulesBeforeKeysAsync(List<BlocksLanguageModule> modulesToInsert, params List<BlocksLanguageKey>[] keyLists)
        {
            var skipped = await _keyRepository.InsertModulesSkippingTakenNamesAsync(modulesToInsert) ?? new List<BlocksLanguageModule>();
            if (skipped.Count == 0)
            {
                return;
            }

            var names = skipped.Select(m => m.ModuleName).ToList();
            var existing = await _keyRepository.GetUilmApplications<BlocksLanguageModule>(m => names.Contains(m.ModuleName));
            var existingByName = existing.GroupBy(m => m.ModuleName).ToDictionary(g => g.Key, g => g.First());

            foreach (var module in skipped)
            {
                if (!existingByName.TryGetValue(module.ModuleName, out var taken))
                {
                    continue;
                }

                foreach (var key in keyLists.SelectMany(list => list).Where(k => k.ModuleId == module.ItemId))
                {
                    key.ModuleId = taken.ItemId;
                }

                // Keep counting keys for the module that now holds them.
                modulesToInsert[modulesToInsert.IndexOf(module)] = taken;
                _logger.LogInformation("An imported module already exists under the same name (created by another import, or exported from another environment); its keys use the existing module");
            }
        }

        private BlocksLanguageKey GetBlocksLanguageKey(BlocksLanguageKey key)
        {
            return new BlocksLanguageKey
            {
                ModuleId = key.ModuleId,
                KeyName = key.KeyName,
                Resources = key.Resources,
                ItemId = key.ItemId,
                CreateDate = key.CreateDate,
                LastUpdateDate = key.LastUpdateDate,
            };
        }

        private async Task SaveUilmApplication(List<BlocksLanguageModule> uilmApplicationsToBeInserted,
            List<BlocksLanguageModule> uilmApplicationsToBeUpdated, bool newModulesAlreadyInserted = false)
        {
            if (uilmApplicationsToBeUpdated.Any())
            {
                await _keyRepository.UpdateBulkUilmApplications(uilmApplicationsToBeUpdated, _blocksBaseCommand?.OrganizationId, _blocksBaseCommand?.IsExternal ?? false, _blocksBaseCommand?.ClientTenantId);
            }

            if (!newModulesAlreadyInserted && uilmApplicationsToBeInserted.Any())
            {
                await InsertUilmApplications(uilmApplicationsToBeInserted);
            }
        }

        /// <summary>
        /// Recalculates key counts for imported modules. Must run after the keys are saved,
        /// because the count is read from the stored keys.
        /// </summary>
        private async Task UpdateUilmApplicationKeyCounts(List<BlocksLanguageModule> uilmApplicationsToBeInserted,
            List<BlocksLanguageModule> uilmApplicationsToBeUpdated)
        {
            await AddNumberOfKeysInUilmApplications(uilmApplicationsToBeUpdated);
            await AddNumberOfKeysInUilmApplications(uilmApplicationsToBeInserted);
        }

        private async Task AddNumberOfKeysInUilmApplications(List<BlocksLanguageModule> uilmApplications)
        {
            foreach (var application in uilmApplications)
            {
                await _keyRepository.UpdateKeysCountOfAppAsync(application.ItemId, _blocksBaseCommand?.IsExternal ?? false, _blocksBaseCommand?.ClientTenantId, _blocksBaseCommand?.OrganizationId);
            }
        }

        private async Task InsertUilmApplications(List<BlocksLanguageModule> uilmApplicationsToBeInserted)
        {
            await _keyRepository.InsertUilmApplications(uilmApplicationsToBeInserted, _blocksBaseCommand?.ClientTenantId);
        }

        public async Task<bool> ExportUilmFile(UilmExportEvent request)
        {
            var languageSettings = await GetLanguageSetting();
            if (languageSettings == null)
            {
                // Every format needs the default language's code; the consumer reports the failure.
                _logger.LogError("Export {FileId} failed: tenant has no default language", request.FileId);
                return false;
            }

            var languageApplications = await GetLanguageApplications(request.AppIds);
            var languageResourceKeys = await GetLanguageResourceKeys(request.AppIds,request.StartDate,request.EndDate);

            switch (request.OutputType)
            {
                case OutputType.Xlsx:
                    return await GenerateXlsxFile(languageApplications, languageResourceKeys, request.FileId, languageSettings, request.Languages);
                case OutputType.Json:
                    return await GenerateJsonFile(languageApplications, languageResourceKeys, request.FileId, languageSettings, request.Languages);
                case OutputType.Csv:
                    return await GenerateCsvFile(languageApplications, languageResourceKeys, request.FileId, languageSettings, request.Languages);
                case OutputType.Xlf:
                    return await GenerateXlfFile(languageApplications, languageResourceKeys, request.FileId, languageSettings, request.Languages, request.ReferenceFileId, request.ProjectKey);
                default:
                    return false;
            }
        }

        private async Task<BlocksLanguage> GetLanguageSetting()
        {
            BlocksLanguage languageSetting = null;

            languageSetting = await _keyRepository.GetLanguageSettingAsync(_blocksBaseCommand?.ClientTenantId);

            return languageSetting;
        }

        private async Task<bool> GenerateXlsxFile(List<BlocksLanguageModule> applications,
            List<BlocksLanguageKey> resourceKeys, string fileId, BlocksLanguage languageSetting, List<string> requestedLanguages)
        {
            var xlsxOutputGenerator = _serviceProvider.GetService<XlsxOutputGeneratorService>();

            // Get all languages from BlocksLanguage collection
            var allLanguages = await _keyRepository.GetAllLanguagesAsync(string.Empty);

            // Filter languages if specific languages are requested
            if (requestedLanguages != null && requestedLanguages.Any())
            {
                allLanguages = allLanguages.Where(l => requestedLanguages.Contains(l.LanguageCode)).ToList();
            }

            var workBook = await xlsxOutputGenerator.GenerateAsync<XLWorkbook>(allLanguages, applications, resourceKeys, languageSetting.LanguageCode);
            if (workBook == null)
            {
                _logger.LogError("GenerateAndWriteFile: Workbook is null");
                return false;
            }
            var xlsxStream = new MemoryStream();
            workBook.SaveAs(xlsxStream);
            var fileName = "uilm_xlsx_" + DateTime.Now.ToString(DateTimeFormat) + ".xlsx";
            return await SaveUilmFile(fileId, fileName, xlsxStream);
        }

        private async Task<bool> SaveUilmFile(string fileId, string fileName, MemoryStream stream)
        {
            var metaData = new Dictionary<string, object>
            {
                ["FileName"] = new { Type = "String", Value = fileName },
                ["Report"] = new { Type = "String", Value = "UILM Export Data" }
            };

            var result = await _storageHelperService.SaveIntoStorage(stream, fileId, fileName, metaData, "Blocks-Language-Export");
            if (result)
            {
                _logger.LogInformation("SaveUilmFile: Uploaded fileName={FileName}, fileId={NewFileId}", fileName, fileId);

                // Create UilmExportedFile entry in DB after successful storage
                await CreateUilmExportedFileEntryAsync(fileId, fileName);
            }
            else
            {
                _logger.LogError("SaveUilmFile: Error in saving file");
            }

            return result;
        }

        private async Task CreateUilmExportedFileEntryAsync(string fileId, string fileName)
        {
            try
            {
                var exportedFile = new UilmExportedFile
                {
                    FileId = fileId,
                    FileName = fileName,
                    CreateDate = DateTime.UtcNow,
                    CreatedBy = BlocksContext.GetContext()?.UserId ?? SystemUserId
                };

                await _keyRepository.SaveUilmExportedFileAsync(exportedFile);
                _logger.LogInformation("SaveUilmFile: Created UilmExportedFile entry for fileId={FileId}", fileId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SaveUilmFile: Failed to create UilmExportedFile entry for fileId={FileId}, Error: {Error}", fileId, ex.Message);
                // Don't fail the entire operation if just the DB entry creation fails
            }
        }

        private async Task<bool> GenerateJsonFile(List<BlocksLanguageModule> applications,
            List<BlocksLanguageKey> resourceKeys, string fileId, BlocksLanguage languageSetting, List<string> requestedLanguages)
        {
            var jsonOutputGenerator = _serviceProvider.GetService<JsonOutputGeneratorService>();

            // Get all languages from BlocksLanguage collection
            var allLanguages = await _keyRepository.GetAllLanguagesAsync(string.Empty);

            // Filter languages if specific languages are requested
            if (requestedLanguages != null && requestedLanguages.Any())
            {
                allLanguages = allLanguages.Where(l => requestedLanguages.Contains(l.LanguageCode)).ToList();
            }

            var jsonString = await jsonOutputGenerator.GenerateAsync<string>(allLanguages, applications, resourceKeys, languageSetting.LanguageCode);
            if (string.IsNullOrEmpty(jsonString))
            {
                _logger.LogError("GenerateAndWriteFile: Json is null");
                return false;
            }
            var fileBytes = Encoding.UTF8.GetBytes(jsonString);
            var jsonStream = new MemoryStream(fileBytes.ToArray());
            var JsonFileName = "uilm_json_" + DateTime.Now.ToString(DateTimeFormat) + ".json";
            return await SaveUilmFile(fileId, JsonFileName, jsonStream);
        }

        private async Task<bool> GenerateCsvFile(List<BlocksLanguageModule> applications,
            List<BlocksLanguageKey> resourceKeys, string fileId, BlocksLanguage languageSetting, List<string> requestedLanguages)
        {
            var csvOutputGenerator = _serviceProvider.GetService<CsvOutputGeneratorService>();

            // Get all languages from BlocksLanguage collection
            var allLanguages = await _keyRepository.GetAllLanguagesAsync(string.Empty);

            // Filter languages if specific languages are requested
            if (requestedLanguages != null && requestedLanguages.Any())
            {
                allLanguages = allLanguages.Where(l => requestedLanguages.Contains(l.LanguageCode)).ToList();
            }

            var stream = await csvOutputGenerator.GenerateAsync<MemoryStream>(allLanguages, applications, resourceKeys, languageSetting.LanguageCode);
            if (stream is null)
            {
                _logger.LogError("GenerateAndWriteFile: Csv Stream is null");
                return false;
            }
            var csvFileName = "uilm_csv_" + DateTime.Now.ToString(DateTimeFormat) + ".csv";
            return await SaveUilmFile(fileId, csvFileName, stream);
        }

        private async Task<bool> GenerateXlfFile(List<BlocksLanguageModule> applications,
            List<BlocksLanguageKey> resourceKeys, string fileId, BlocksLanguage languageSetting, List<string> requestedLanguages,
            string referenceFileId, string projectKey)
        {
            // Filter languages if specific languages are requested
            var languages = requestedLanguages != null && requestedLanguages.Any()
                ? requestedLanguages
                : (await _keyRepository.GetAllLanguagesAsync(string.Empty)).Select(l => l.LanguageCode).ToList();

            // If reference file is provided, use it as template
            if (!string.IsNullOrWhiteSpace(referenceFileId))
            {
                _logger.LogInformation("GenerateXlfFile: Using reference file as template with ID: {ReferenceFileId}", referenceFileId);

                var (fileData, stream) = await GetFileStream(referenceFileId, projectKey);
                if (fileData is null || stream is null)
                {
                    _logger.LogError("GenerateXlfFile: Failed to load reference file with ID: {ReferenceFileId}", referenceFileId);
                    return false;
                }

                // Generate XLF files for each language using the reference as template
                var exportStreamFileMap = await GetLanguageStreamMapFromTemplate(languages, stream, resourceKeys);

                var zipStream = CreateZipStream(exportStreamFileMap);
                var xlfZipFileName = "uilm_xlf_" + DateTime.Now.ToString(DateTimeFormat) + ".zip";

                return await SaveUilmFile(fileId, xlfZipFileName, zipStream);
            }
            else
            {
                // No reference file - generate from scratch
                var xlfOutputGenerator = _serviceProvider.GetService<XlfOutputGeneratorService>();
                var allLanguages = await _keyRepository.GetAllLanguagesAsync(string.Empty);

                if (requestedLanguages != null && requestedLanguages.Any())
                {
                    allLanguages = allLanguages.Where(l => requestedLanguages.Contains(l.LanguageCode)).ToList();
                }

                var stream = await xlfOutputGenerator.GenerateAsync<MemoryStream>(allLanguages, applications, resourceKeys, languageSetting.LanguageCode, null);
                if (stream is null)
                {
                    _logger.LogError("GenerateAndWriteFile: XLF ZIP Stream is null");
                    return false;
                }

                var xlfZipFileName = "uilm_xlf_" + DateTime.Now.ToString("yyyyMMddHHmmss") + ".zip";
                return await SaveUilmFile(fileId, xlfZipFileName, stream);
            }
        }

        private async Task<Dictionary<string, MemoryStream>> GetLanguageStreamMapFromTemplate(List<string> languages, Stream referenceStream, List<BlocksLanguageKey> resourceKeys)
        {
            var exportStreamFileMap = new Dictionary<string, MemoryStream>();

            foreach (var language in languages)
            {
                _logger.LogInformation("GetLanguageStreamMapFromTemplate: Processing language: {Language}", language);

                // Build resource key-value map for this language from database
                var resourceKeyValueMap = new Dictionary<string, string>();

                foreach (var dbResource in resourceKeys)
                {
                    var resource = dbResource?.Resources?.FirstOrDefault(x => x.Culture == language);
                    if (resource != null && !string.IsNullOrEmpty(dbResource?.KeyName))
                    {
                        resourceKeyValueMap.TryAdd(dbResource.KeyName, resource.Value);
                    }
                }

                // Copy the reference stream for this language
                using (MemoryStream copyStream = new MemoryStream())
                {
                    referenceStream.Position = 0;
                    await referenceStream.CopyToAsync(copyStream);
                    copyStream.Position = 0;

                    // Write database values into the XLF template
                    var exportStream = WriteToXlf(copyStream, resourceKeyValueMap, language);

                    // Use short language code for filename (e.g., "de" instead of "de-DE")
                    var shortLanguageCode = language.Contains('-') ? language.Split('-')[0] : language;
                    var xlfFileName = $"messages.{shortLanguageCode}.xlf";

                    exportStreamFileMap.Add(xlfFileName, exportStream);
                }
            }

            return exportStreamFileMap;
        }

        private MemoryStream WriteToXlf(Stream templateStream, Dictionary<string, string> resourceKeyValueMap, string targetLanguage)
        {
            try
            {
                var document = XDocument.Load(templateStream);

                // Detect the namespace from the document root instead of hardcoding it
                XNamespace ns = document.Root?.GetDefaultNamespace() ?? "urn:oasis:names:tc:xliff:document:1.2";

                var fileElements = document.Root?.Descendants(ns + "file");
                if (fileElements == null || !fileElements.Any())
                {
                    _logger.LogWarning("WriteToXlf: No file elements found in XLF template");
                    return new MemoryStream();
                }

                int matchedCount = 0;

                // Update the target language attribute
                foreach (var fileElement in fileElements)
                {
                    fileElement.SetAttributeValue("target-language", targetLanguage);

                    var body = fileElement.Element(ns + "body");
                    if (body == null) continue;

                    // Use Descendants to find trans-unit elements that may be nested inside <group> elements
                    var transUnits = body.Descendants(ns + "trans-unit");
                    foreach (var transUnit in transUnits)
                    {
                        var keyName = transUnit.Element(ns + "source")?.Value;

                        if (string.IsNullOrEmpty(keyName)) continue;

                        // If we have a value from database, update the target element
                        if (resourceKeyValueMap.TryGetValue(keyName, out var value) && !string.IsNullOrEmpty(value))
                        {
                            var targetElement = transUnit.Element(ns + "target");
                            if (targetElement != null)
                            {
                                targetElement.Value = value;
                            }
                            else
                            {
                                // Create target element if it doesn't exist
                                var sourceElement = transUnit.Element(ns + "source");
                                sourceElement?.AddAfterSelf(new XElement(ns + "target", value));
                            }
                            matchedCount++;
                        }
                    }
                }

                // Write the updated XML to a new stream
                var outputStream = new MemoryStream();
                document.Save(outputStream);
                outputStream.Position = 0;

                _logger.LogInformation("WriteToXlf: Successfully updated XLF for language: {Language} with {Count} matched keys out of {Total} available", targetLanguage, matchedCount, resourceKeyValueMap.Count);

                return outputStream;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "WriteToXlf: Error updating XLF template: {Error}", ex.Message);
                return new MemoryStream();
            }
        }

        private MemoryStream CreateZipStream(Dictionary<string, MemoryStream> fileStreamMap)
        {
            var zipStream = new MemoryStream();

            using (var archive = new System.IO.Compression.ZipArchive(zipStream, System.IO.Compression.ZipArchiveMode.Create, true))
            {
                foreach (var kvp in fileStreamMap)
                {
                    var fileName = kvp.Key;
                    var fileStream = kvp.Value;

                    var zipEntry = archive.CreateEntry(fileName, System.IO.Compression.CompressionLevel.Optimal);

                    using (var entryStream = zipEntry.Open())
                    {
                        fileStream.Position = 0;
                        fileStream.CopyTo(entryStream);
                    }

                    _logger.LogInformation("CreateZipStream: Added {FileName} to ZIP archive", fileName);
                }
            }

            zipStream.Position = 0;
            _logger.LogInformation("CreateZipStream: Created ZIP with {Count} files", fileStreamMap.Count);

            return zipStream;
        }


        private async Task<List<BlocksLanguageKey>> GetLanguageResourceKeys ( List<string> appIds = null, DateTime? startDate = null, DateTime? endDate = null )
            {
            Expression<Func<BlocksLanguageKey, bool>> filter = x =>
                ( appIds == null || appIds.Count == 0 || appIds.Contains(x.ModuleId) ) &&
                ( !startDate.HasValue || x.LastUpdateDate >= startDate.Value ) &&
                ( !endDate.HasValue || x.LastUpdateDate <= endDate.Value );

            return await _keyRepository.GetUilmResourceKeys(filter, _blocksBaseCommand?.ClientTenantId);
            }

        public async Task PublishUilmExportNotification(bool response, string fileId, string? messageCoRelationId, string tenantId)
        {
            var result = await _notificationService.NotifyExportEvent(response, fileId, messageCoRelationId, tenantId);
            if (result)
            {
                _logger.LogInformation("Notification: sent succussfully messageCoRelationId: {MessageCoRelationId}, fileId={FileId}", messageCoRelationId, fileId);
            }
            else
            {
                _logger.LogError("Notification: sending failed messageCoRelationId: {MessageCoRelationId}, fileId={FileId}", messageCoRelationId, fileId);
            }
        }

        public async Task PublishTranslateAllNotification(bool response, string? messageCoRelationId, int skippedCount, int notTranslatedCount)
        {
            var result = await _notificationService.NotifyTranslateAllEvent(response, messageCoRelationId, skippedCount, notTranslatedCount);
            if (result)
            {
                _logger.LogInformation("Notification: sent succussfully for TranslateAllEvent with messageCoRelationId: {MessageCoRelationId}", messageCoRelationId);
            }
            else
            {
                _logger.LogError("Notification: sending failed for TranslateAllEvent with messageCoRelationId: {MessageCoRelationId}", messageCoRelationId);
            }
        }

        public async Task PublishTranslateBlocksLanguageKeyNotification(bool response, string? messageCoRelationId, int skippedCount, int notTranslatedCount)
        {
            var result = await _notificationService.NotifyTranslateBlocksLanguageKeyEvent(response, messageCoRelationId, skippedCount, notTranslatedCount);
            if (result)
            {
                _logger.LogInformation("Notification: sent successfully for TranslateBlocksLanguageKeyEvent with messageCoRelationId: {MessageCoRelationId}", messageCoRelationId);
            }
            else
            {
                _logger.LogError("Notification: sending failed for TranslateBlocksLanguageKeyEvent with messageCoRelationId: {MessageCoRelationId}", messageCoRelationId);
            }
        }

        public async Task PublishEnvironmentDataMigrationNotification(bool response, string? messageCoRelationId, string projectKey, string targetedProjectKey)
        {
            var result = await _notificationService.NotifyEnvironmentDataMigrationEvent(response, messageCoRelationId, projectKey, targetedProjectKey);
            if (result)
            {
                _logger.LogInformation("Notification: sent successfully for EnvironmentDataMigrationEvent with messageCoRelationId: {MessageCoRelationId}, ProjectKey: {ProjectKey}, TargetedProjectKey: {TargetedProjectKey}",
                    messageCoRelationId, projectKey, targetedProjectKey);
            }
            else
            {
                _logger.LogError("Notification: sending failed for EnvironmentDataMigrationEvent with messageCoRelationId: {MessageCoRelationId}, ProjectKey: {ProjectKey}, TargetedProjectKey: {TargetedProjectKey}",
                    messageCoRelationId, projectKey, targetedProjectKey);
            }
        }

        public async Task<BaseMutationResponse> DeleteCollectionsAsync(DeleteCollectionsRequest request)
        {
            _logger.LogInformation("Delete collections operation started");

            if (request.Collections == null || !request.Collections.Any())
            {
                _logger.LogWarning("Delete collections operation ended - No collections specified");
                return new BaseMutationResponse
                {
                    IsSuccess = false,
                    Errors = new Dictionary<string, string>
                    {
                        { "Collections", "At least one collection must be specified" }
                    }
                };
            }

            var validCollections = new List<string> { "BlocksLanguageKeys", "BlocksLanguages", "BlocksLanguageModules", "UilmFiles" };
            var invalidCollections = request.Collections.Where(c => !validCollections.Contains(c)).ToList();

            if (invalidCollections.Any())
            {
                _logger.LogWarning("Delete collections operation ended - Invalid collections specified: {InvalidCollections}", string.Join(", ", invalidCollections));
                return new BaseMutationResponse
                {
                    IsSuccess = false,
                    Errors = new Dictionary<string, string>
                    {
                        { "Collections", $"Invalid collections specified: {string.Join(", ", invalidCollections)}. Valid collections are: {string.Join(", ", validCollections)}" }
                    }
                };
            }

            try
            {
                var deleteResults = await _keyRepository.DeleteCollectionsAsync(request.Collections);

                var totalDeleted = deleteResults.Values.Sum();
                _logger.LogInformation("Delete collections operation completed successfully. Collections: {Collections}, Total records deleted: {TotalDeleted}",
                    string.Join(", ", request.Collections), totalDeleted);

                return new BaseMutationResponse
                {
                    IsSuccess = true
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Delete collections operation failed");
                return new BaseMutationResponse
                {
                    IsSuccess = false,
                    Errors = new Dictionary<string, string>
                    {
                        { "Operation", "Failed to delete collections data. Please try again." }
                    }
                };
            }
        }

        public async Task<BaseMutationResponse> RollbackAsync(RollbackRequest request)
        {
            _logger.LogInformation("Rollback operation started for ItemId: {ItemId}", request.ItemId);

            try
            {
                // Get the timeline entry directly by ItemId
                var timeline = await _keyTimelineRepository.GetTimelineByItemIdAsync(request.ItemId);

                if (timeline == null)
                {
                    _logger.LogWarning("Rollback failed - No timeline found for ItemId: {ItemId}", request.ItemId);
                    return new BaseMutationResponse
                    {
                        IsSuccess = false,
                        Errors = new Dictionary<string, string>
                        {
                            { ItemIdErrorKey, "No timeline found for the specified key" }
                        }
                    };
                }

                if (timeline.LogFrom == LogFromConstants.KeyBulkMove)
                {
                    _logger.LogWarning("Rollback rejected - Move entries cannot be rolled back. ItemId: {ItemId}", request.ItemId);
                    return new BaseMutationResponse
                    {
                        IsSuccess = false,
                        Errors = new Dictionary<string, string>
                        {
                            { ItemIdErrorKey, "A move cannot be reverted. Move the keys back to their previous module instead." }
                        }
                    };
                }

                if (timeline.PreviousData == null || string.IsNullOrEmpty(timeline.PreviousData.ItemId))
                {
                    _logger.LogWarning("Rollback failed - No previous data available for ItemId: {ItemId}", request.ItemId);
                    return new BaseMutationResponse
                    {
                        IsSuccess = false,
                        Errors = new Dictionary<string, string>
                        {
                            { "PreviousData", "No previous data available for rollback" }
                        }
                    };
                }

                // Get the current BlocksLanguageKey by PreviousData.ItemId
                var currentKey = await _keyRepository.GetUilmResourceKey(x => x.ItemId == timeline.PreviousData.ItemId, "");
                if (currentKey == null)
                {
                    _logger.LogWarning("Rollback failed - Key not found with ItemId: {ItemId}", timeline.PreviousData.ItemId);
                    return new BaseMutationResponse
                    {
                        IsSuccess = false,
                        Errors = new Dictionary<string, string>
                        {
                            { "Key", "Key not found in database" }
                        }
                    };
                }

                // Only an entry that itself moved the key is refused; an edit made before a later move is restored in
                // the key's current module. An old entry without CurrentData is compared with the key's module.
                var entryModuleId = timeline.CurrentData?.ModuleId;
                if (string.IsNullOrEmpty(entryModuleId)) entryModuleId = currentKey.ModuleId;
                if (!string.IsNullOrEmpty(timeline.PreviousData.ModuleId) && timeline.PreviousData.ModuleId != entryModuleId)
                {
                    _logger.LogWarning("Rollback rejected - the entry moved the key to another module. ItemId: {ItemId}", request.ItemId);
                    return new BaseMutationResponse
                    {
                        IsSuccess = false,
                        Errors = new Dictionary<string, string>
                        {
                            { ItemIdErrorKey, "A move cannot be reverted. Move the key back to its previous module instead." }
                        }
                    };
                }

                if (timeline.PreviousData.KeyName != currentKey.KeyName)
                {
                    var holder = await _keyRepository.GetKeyByNameAsync(timeline.PreviousData.KeyName, currentKey.ModuleId);
                    if (holder != null && holder.ItemId != currentKey.ItemId)
                    {
                        _logger.LogWarning("Rollback rejected - another key holds the previous name. ItemId: {ItemId}", request.ItemId);
                        return RollbackDuplicateNameFailure();
                    }
                }

                // Store current state for timeline
                var rollbackFromKey = GetBlocksLanguageKey(currentKey);

                // Update the key with previous data
                currentKey.KeyName = timeline.PreviousData.KeyName;
                currentKey.Resources = timeline.PreviousData.Resources;
                currentKey.Routes = timeline.PreviousData.Routes;
                currentKey.IsPartiallyTranslated = timeline.PreviousData.IsPartiallyTranslated;
                currentKey.LastUpdateDate = DateTime.UtcNow;

                // Save the rolled back key by _id: the key was just read, and its name may differ from the stored one.
                try
                {
                    if (!await _keyRepository.ReplaceKeyByIdAsync(currentKey, upsert: false))
                    {
                        _logger.LogWarning("Rollback failed - Key was deleted meanwhile. ItemId: {ItemId}", request.ItemId);
                        return new BaseMutationResponse
                        {
                            IsSuccess = false,
                            Errors = new Dictionary<string, string> { { "Key", "Key not found in database" } }
                        };
                    }
                }
                catch (Exception ex) when (DuplicateKeyRetry.IsDuplicateKey(ex))
                {
                    // A concurrent save took the previous name. The exception repeats that name, so it is not logged.
#pragma warning disable S6667
                    _logger.LogWarning("A key rollback was rejected by the unique key index");
#pragma warning restore S6667
                    return RollbackDuplicateNameFailure();
                }

                // Create timeline entry for the rollback operation
                await CreateKeyTimelineEntryAsync(rollbackFromKey, currentKey, LogFromConstants.Rollback);

                _logger.LogInformation("Rollback operation completed successfully for ItemId: {ItemId}", request.ItemId);

                return new BaseMutationResponse
                {
                    IsSuccess = true
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Rollback operation failed for ItemId: {ItemId}", request.ItemId);
                return new BaseMutationResponse
                {
                    IsSuccess = false,
                    Errors = new Dictionary<string, string>
                    {
                        { "Operation", "Rollback operation failed. Please try again." }
                    }
                };
            }
        }

        private static BaseMutationResponse RollbackDuplicateNameFailure() => new()
        {
            IsSuccess = false,
            Errors = new Dictionary<string, string> { { nameof(Key.KeyName), DuplicateKeyMessage } }
        };

        private async Task CreateKeyTimelineEntryAsync(BlocksLanguageKey? previousKey, BlocksLanguageKey? currentKey, string logFrom, string? operationId = null, string? entityId = null)
        {
            try
            {
                var context = BlocksContext.GetContext();
                var resolvedEntityId = entityId ?? currentKey?.ItemId ?? previousKey?.ItemId ?? "";
                var timeline = new KeyTimeline
                {
                    EntityId = resolvedEntityId,
                    CurrentData = currentKey,
                    PreviousData = previousKey,
                    LogFrom = logFrom,
                    UserId = context?.UserId ?? SystemUserId,
                    CreateDate = DateTime.UtcNow,
                    LastUpdateDate = DateTime.UtcNow,
                    OperationId = operationId ?? Guid.NewGuid().ToString()
                };

                await _keyTimelineRepository.SaveKeyTimelineAsync(timeline);
                _logger.LogInformation("Timeline entry created for Key {KeyId} from {LogFrom}", resolvedEntityId, logFrom);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create timeline entry for Key {KeyId}: {Error}", entityId ?? currentKey?.ItemId ?? previousKey?.ItemId, ex.Message);
                // Don't throw - timeline creation should not break the main operation
            }
        }

        public Task CreateBulkKeyTimelineEntriesAsync(List<BlocksLanguageKey> keys, string logFrom, string targetedProjectKey) =>
            CreateBulkKeyTimelineEntriesAsync(keys, logFrom, targetedProjectKey, Guid.NewGuid().ToString());

        /// <summary>
        /// Writes the entries under the given operation id, so several calls (for example the batches of one
        /// migration) appear as one operation in the key timeline.
        /// </summary>
        public async Task CreateBulkKeyTimelineEntriesAsync(IReadOnlyList<BlocksLanguageKey> keys, string logFrom, string targetedProjectKey, string operationId)
        {
            try
            {
                if (!keys.Any()) return;

                var context = BlocksContext.GetContext();
                var timelines = keys.Select(key => new KeyTimeline
                {
                    EntityId = key.ItemId,
                    CurrentData = key,
                    PreviousData = null,
                    LogFrom = logFrom,
                    UserId = context?.UserId ?? SystemUserId,
                    CreateDate = DateTime.UtcNow,
                    LastUpdateDate = DateTime.UtcNow,
                    OperationId = operationId
                }).ToList();

                await _keyTimelineRepository.BulkSaveKeyTimelinesAsync(timelines, targetedProjectKey);
                _logger.LogInformation("Bulk timeline entries created for {Count} keys from {LogFrom}", keys.Count, logFrom);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create bulk timeline entries for {Count} keys: {Error}", keys.Count, ex.Message);
                // Don't throw - timeline creation should not break the main operation
            }
        }

        public Task CreateBulkKeyTimelineEntriesAsync(List<BlocksLanguageKey> keys, List<BlocksLanguageKey> previousKeys, string logFrom, string targetedProjectKey) =>
            CreateBulkKeyTimelineEntriesAsync(keys, previousKeys, logFrom, targetedProjectKey, Guid.NewGuid().ToString());

        /// <summary>
        /// Writes the entries, with each key's previous data, under the given operation id, so several calls
        /// appear as one operation in the key timeline.
        /// </summary>
        public async Task CreateBulkKeyTimelineEntriesAsync(IReadOnlyList<BlocksLanguageKey> keys, IReadOnlyList<BlocksLanguageKey> previousKeys, string logFrom, string targetedProjectKey, string operationId)
        {
            try
            {
                if (!keys.Any()) return;

                // Create a dictionary for quick lookup of previous keys by ItemId
                var previousKeyDict = previousKeys?.ToDictionary(k => k.ItemId, k => k) ?? new Dictionary<string, BlocksLanguageKey>();

                var context = BlocksContext.GetContext();
                var timelines = keys.Select(key => new KeyTimeline
                {
                    EntityId = key.ItemId,
                    CurrentData = key,
                    PreviousData = previousKeyDict.TryGetValue(key.ItemId, out var previousKey) ? previousKey : null,
                    LogFrom = logFrom,
                    UserId = context?.UserId ?? SystemUserId,
                    CreateDate = DateTime.UtcNow,
                    LastUpdateDate = DateTime.UtcNow,
                    OperationId = operationId
                }).ToList();

                await _keyTimelineRepository.BulkSaveKeyTimelinesAsync(timelines, targetedProjectKey);
                _logger.LogInformation("Bulk timeline entries created for {Count} keys from {LogFrom}", keys.Count, logFrom);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create bulk timeline entries for {Count} keys: {Error}", keys.Count, ex.Message);
                // Don't throw - timeline creation should not break the main operation
            }
        }

        public async Task CreateNoChangePublishTimelineEntryAsync(string logFrom, string targetedProjectKey)
        {
            try
            {
                var context = BlocksContext.GetContext();
                var timeline = new KeyTimeline
                {
                    EntityId = null,
                    CurrentData = null,
                    PreviousData = null,
                    LogFrom = logFrom,
                    UserId = context?.UserId ?? SystemUserId,
                    CreateDate = DateTime.UtcNow,
                    LastUpdateDate = DateTime.UtcNow,
                    OperationId = Guid.NewGuid().ToString()
                };

                await _keyTimelineRepository.BulkSaveKeyTimelinesAsync(new List<KeyTimeline> { timeline }, targetedProjectKey);
                _logger.LogInformation("No-change publish timeline entry created for {LogFrom}", logFrom);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create no-change publish timeline entry: {Error}", ex.Message);
            }
        }

        private static BlocksLanguageKey MapKeyToBlocksLanguageKey(Key key, string projectKey)
        {
            return new BlocksLanguageKey
            {
                ItemId = key.ItemId ?? Guid.NewGuid().ToString(),
                KeyName = key.KeyName,
                ModuleId = key.ModuleId,
                Resources = key.Resources,
                Routes = key.Routes ?? new List<string>(),
                IsPartiallyTranslated = key.IsPartiallyTranslated,
                LastUpdateDate = key.LastUpdateDate,
                CreateDate = key.CreateDate,
                TenantId = projectKey
            };
        }

        public static bool HasResourceChanges(BlocksLanguageKey currentKey, Dictionary<string, KeyTimeline> previousPublishTimelines)
        {
            if (!previousPublishTimelines.TryGetValue(currentKey.ItemId, out var previousTimeline) || previousTimeline.CurrentData == null)
            {
                return true; // No previous publish entry � treat as changed (new key)
            }

            var previousResources = previousTimeline.CurrentData.Resources;
            var currentResources = currentKey.Resources;

            if (previousResources == null && currentResources == null) return false;
            if (previousResources == null || currentResources == null) return true;
            if (previousResources.Length != currentResources.Length) return true;

            var previousDict = previousResources.ToDictionary(r => r.Culture ?? "", r => r.Value ?? "");

            foreach (var resource in currentResources)
            {
                var culture = resource.Culture ?? "";
                var currentValue = resource.Value ?? "";

                if (!previousDict.TryGetValue(culture, out var previousValue) || previousValue != currentValue)
                {
                    return true;
                }
            }

            return false;
        }

        public async Task<GetLanguageFileGenerationHistoryResponse> GetLanguageFileGenerationHistoryAsync(GetLanguageFileGenerationHistoryRequest request)
        {
            return await _languageFileGenerationHistoryRepository.GetPaginatedAsync(request);
        }
    }
}
