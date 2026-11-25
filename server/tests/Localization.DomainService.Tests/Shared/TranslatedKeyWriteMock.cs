using Localization.DomainService.Repositories;
using Moq;

namespace Localization.DomainService.Tests.Shared
{
    /// <summary>Mock set-ups for the guarded translation write-back (<see cref="IKeyRepository.UpdateTranslatedKeysAsync"/>).</summary>
    public static class TranslatedKeyWriteMock
    {
        /// <summary>The write time the set-ups below report.</summary>
        public static readonly DateTime WriteTime = new(2026, 11, 25, 8, 0, 0, 123, DateTimeKind.Utc);

        /// <summary>
        /// Every write lands except the keys in <paramref name="skippedIds"/> (as if changed or deleted since read).
        /// Each call's writes are added to <paramref name="calls"/> and the written keys to <paramref name="written"/>.
        /// </summary>
        public static Mock<IKeyRepository> SetupTranslatedWrites(this Mock<IKeyRepository> repository,
            List<BlocksLanguageKey>? written = null, List<List<TranslatedKeyWrite>>? calls = null, params string[] skippedIds)
        {
            repository.Setup(r => r.UpdateTranslatedKeysAsync(It.IsAny<IReadOnlyList<TranslatedKeyWrite>>()))
                .ReturnsAsync((IReadOnlyList<TranslatedKeyWrite> writes) =>
                {
                    var ids = writes.Select(w => w.Key.ItemId).Distinct(StringComparer.Ordinal).ToList();
                    var writtenIds = ids.Where(id => !skippedIds.Contains(id)).ToList();
                    lock (repository)
                    {
                        calls?.Add(writes.ToList());
                        written?.AddRange(writes.Where(w => writtenIds.Contains(w.Key.ItemId)).Select(w => w.Key));
                    }
                    return new TranslatedKeysWriteResult(writtenIds, ids.Where(skippedIds.Contains).ToList(), WriteTime);
                });
            return repository;
        }
    }
}
