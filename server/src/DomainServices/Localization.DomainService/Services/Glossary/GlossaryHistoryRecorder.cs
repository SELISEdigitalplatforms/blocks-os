using Blocks.Genesis;
using Localization.DomainService.Repositories;
using Localization.DomainService.Shared.Utilities;
using Microsoft.Extensions.Logging;

namespace Localization.DomainService.Services
{
    /// <summary>
    /// Writes glossary history entries after the change they record has succeeded. Every method is best effort: a
    /// failure (building the entry or inserting it) is logged once with the glossary id, action and operation id,
    /// never with term values, and is never thrown, so the recorded change keeps its normal response.
    /// </summary>
    public interface IGlossaryHistoryRecorder
    {
        /// <summary>
        /// Records a create (<paramref name="before"/> null), an update or a restore (<paramref name="restoredFromId"/>
        /// set). Nothing is written when no effective field changed.
        /// </summary>
        Task RecordSaveAsync(BlocksGlossary? before, BlocksGlossary after, GlossaryChangeOrigin origin, string? restoredFromId = null);

        /// <summary>Records a successful delete.</summary>
        Task RecordDeleteAsync(BlocksGlossary before, long affectedKeyCount, string operationId);

        /// <summary>
        /// Records one ModuleAdded or ModuleRemoved entry per glossary whose ModuleIds gained or lost
        /// <paramref name="moduleId"/> between the documents read before and after the update; one shared operation id.
        /// </summary>
        Task RecordModuleChangesAsync(string moduleId, IReadOnlyCollection<BlocksGlossary> before,
                                      IReadOnlyCollection<BlocksGlossary> after, string source, string operationId);
    }

    public partial class GlossaryHistoryRecorder : IGlossaryHistoryRecorder
    {
        private readonly IGlossaryHistoryRepository _repository;
        private readonly ILogger<GlossaryHistoryRecorder> _logger;
        private readonly TimeProvider _clock;

        public GlossaryHistoryRecorder(IGlossaryHistoryRepository repository, ILogger<GlossaryHistoryRecorder> logger, TimeProvider? clock = null)
        {
            _repository = repository;
            _logger = logger;
            _clock = clock ?? TimeProvider.System;
        }

        public Task RecordSaveAsync(BlocksGlossary? before, BlocksGlossary after, GlossaryChangeOrigin origin, string? restoredFromId = null)
        {
            ArgumentNullException.ThrowIfNull(after);
            ArgumentNullException.ThrowIfNull(origin);
            var action = restoredFromId != null ? GlossaryHistoryActions.Restored
                : before == null ? GlossaryHistoryActions.Created
                : GlossaryHistoryActions.Updated;

            return InsertAsync(after.ItemId, action, origin.OperationId, () =>
            {
                var entry = BuildEntry(before, after, action, origin.Source, origin.OperationId);
                if (entry != null) entry.RestoredFromId = restoredFromId;
                return entry;
            });
        }

        public Task RecordDeleteAsync(BlocksGlossary before, long affectedKeyCount, string operationId)
        {
            ArgumentNullException.ThrowIfNull(before);
            return InsertAsync(before.ItemId, GlossaryHistoryActions.Deleted, operationId, () =>
            {
                var entry = BuildEntry(before, null, GlossaryHistoryActions.Deleted, GlossaryHistorySources.Delete, operationId);
                if (entry != null) entry.AffectedKeyCount = affectedKeyCount;
                return entry;
            });
        }

        public async Task RecordModuleChangesAsync(string moduleId, IReadOnlyCollection<BlocksGlossary> before,
                                                   IReadOnlyCollection<BlocksGlossary> after, string source, string operationId)
        {
            ArgumentNullException.ThrowIfNull(before);
            ArgumentNullException.ThrowIfNull(after);
            try
            {
                var entries = ModuleEntries(moduleId, before, after, source, operationId);
                if (entries.Count > 0) await _repository.InsertManyAsync(entries).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // the tags are already changed; a history failure must not change the outcome (C1).
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogModuleHistoryNotRecorded(ex, LogSafe.Value(moduleId), LogSafe.Value(operationId));
            }
        }

        private List<GlossaryHistoryEntry> ModuleEntries(string moduleId, IReadOnlyCollection<BlocksGlossary> before,
                                                         IReadOnlyCollection<BlocksGlossary> after, string source, string operationId)
        {
            var beforeById = before.Where(g => g?.ItemId != null)
                .GroupBy(g => g.ItemId, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

            var entries = new List<GlossaryHistoryEntry>();
            foreach (var current in after.Where(g => g?.ItemId != null))
            {
                if (!beforeById.TryGetValue(current.ItemId, out var old)) continue;
                var had = HasModule(old, moduleId);
                var has = HasModule(current, moduleId);
                if (had == has) continue;

                var action = has ? GlossaryHistoryActions.ModuleAdded : GlossaryHistoryActions.ModuleRemoved;
                var entry = BuildEntry(old, current, action, source, operationId);
                if (entry == null || !entry.ChangedFields.Contains(GlossaryHistoryDiff.Modules)) continue;
                entry.ModuleId = moduleId;
                entries.Add(entry);
            }
            return entries;
        }

        /// <summary>The entry for a change, or null when no effective field changed.</summary>
        private GlossaryHistoryEntry? BuildEntry(BlocksGlossary? before, BlocksGlossary? after, string action, string source, string operationId)
        {
            var changes = GlossaryHistoryDiff.Diff(before, after);
            if (changes.Count == 0) return null;
            var subject = (after ?? before)!;

            return new GlossaryHistoryEntry
            {
                ItemId = Guid.NewGuid().ToString(),
                GlossaryId = subject.ItemId,
                GlossaryName = subject.Name,
                Action = action,
                Source = source,
                OperationId = operationId,
                UserId = BlocksContext.GetContext()?.UserId is { Length: > 0 } userId ? userId : null,
                CreateDate = _clock.GetUtcNow().UtcDateTime,
                VersionBefore = before?.Version,
                VersionAfter = after?.Version,
                Before = before == null ? null : GlossarySnapshot.From(before),
                After = after == null ? null : GlossarySnapshot.From(after),
                ChangedFields = changes.Select(c => c.Field).ToList(),
                StatusBefore = GlossaryHistoryDiff.EffectiveStatus(before),
                StatusAfter = GlossaryHistoryDiff.EffectiveStatus(after)
            };
        }

        /// <summary>Builds and inserts one entry; any failure, building included, is logged and swallowed.</summary>
        private async Task InsertAsync(string? glossaryId, string action, string operationId, Func<GlossaryHistoryEntry?> build)
        {
            try
            {
                var entry = build();
                if (entry != null) await _repository.InsertAsync(entry).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // the change is already written; a history failure must not change the outcome (C1).
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogHistoryNotRecorded(ex, LogSafe.Value(glossaryId), action, LogSafe.Value(operationId));
            }
        }

        private static bool HasModule(BlocksGlossary glossary, string moduleId) =>
            glossary.ModuleIds?.Contains(moduleId, StringComparer.Ordinal) == true;

        [LoggerMessage(Level = LogLevel.Error, Message = "Glossary history not recorded for glossary {GlossaryId}, action {Action}, operation {OperationId}")]
        private partial void LogHistoryNotRecorded(Exception exception, string? glossaryId, string action, string? operationId);

        [LoggerMessage(Level = LogLevel.Error, Message = "Glossary history not recorded for the module tag changes of module {ModuleId}, operation {OperationId}")]
        private partial void LogModuleHistoryNotRecorded(Exception exception, string? moduleId, string? operationId);
    }
}
