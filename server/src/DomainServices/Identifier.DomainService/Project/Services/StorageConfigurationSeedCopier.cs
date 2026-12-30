using Blocks.Genesis.Entities.Data;
using DomainService.Configuration;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;

namespace Identifier.DomainService.Projects
{
    /// <summary>
    /// Gives a new project the storage configurations of the seed DB (<c>BlocksConfiguration</c>) as settings only: each
    /// <c>storage-config:*</c> row (or an old seed document without a row) becomes a project row with no secret, marked
    /// <see cref="StorageSettings.IsPlatformManaged"/>. Its provider, address and credentials are those of the root
    /// tenant's row of the same name, read in the root tenant at use; nothing of the platform account is written to the
    /// project's database or secret store. Never overwrites a row the project already has, so a retry after a crash
    /// makes no duplicate.
    /// </summary>
    public interface IStorageConfigurationSeedCopier
    {
        Task CopyAsync(IMongoDatabase seedDb, IMongoDatabase projectDb, string projectTenantId);
    }

    public sealed class StorageConfigurationSeedCopier : IStorageConfigurationSeedCopier
    {
        private readonly IStorageConfigurationStore _store;
        private readonly ILogger<StorageConfigurationSeedCopier> _logger;

        public StorageConfigurationSeedCopier(IStorageConfigurationStore store, ILogger<StorageConfigurationSeedCopier> logger)
        {
            _store = store;
            _logger = logger;
        }

        public async Task CopyAsync(IMongoDatabase seedDb, IMongoDatabase projectDb, string projectTenantId)
        {
            ArgumentNullException.ThrowIfNull(seedDb);
            var target = StorageConfigScope.ForDatabase(projectTenantId, projectDb);
            // Rows only are read from the seed; no secret of any tenant is read or written.
            var seedRows = await _store.GetAllSettingsAsync(StorageConfigScope.ForDatabase(projectTenantId, seedDb)).ConfigureAwait(false);

            var copied = new List<string>();
            var skipped = new List<string>();
            var seedRowNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in seedRows)
            {
                var name = StorageConfigurationKeys.NormalizeName(row.Name);
                if (name.Length == 0)
                    continue;
                seedRowNames.Add(name);
                await CreateAsync(PlatformManagedCopy(row), target, name, copied, skipped).ConfigureAwait(false);
            }

            foreach (var document in await ReadLegacySeedDocumentsAsync(seedDb).ConfigureAwait(false))
            {
                var name = StorageConfigurationKeys.NormalizeName(document.Name);
                if (name.Length == 0 || seedRowNames.Contains(name))
                    continue;
                await CreateAsync(PlatformManagedCopy(StorageSettings.FromConfiguration(document)), target, name, copied, skipped).ConfigureAwait(false);
            }

            _logger.LogInformation(
                "[storage-config] seed-copy tenant={TenantId} copied={Copied} skipped={Skipped} (settings only; credentials are the root tenant's)",
                projectTenantId, string.Join(",", copied), string.Join(",", skipped));
        }

        private async Task CreateAsync(StorageSettings settings, StorageConfigScope target, string name, List<string> copied, List<string> skipped)
        {
            var created = await _store.CreateIfAbsentAsync(settings, secrets: null, target).ConfigureAwait(false);
            (created.Created ? copied : skipped).Add(name);
        }

        /// <summary>
        /// The project's row: the seed's settings with no secret id, a new id and dates, and the platform mark. The
        /// provider and address are kept for display only; at use they are taken from the root tenant's row.
        /// </summary>
        public static StorageSettings PlatformManagedCopy(StorageSettings seed)
        {
            ArgumentNullException.ThrowIfNull(seed);
            var now = DateTime.UtcNow;
            var settings = seed.WithoutSecretIds();
            settings.ItemId = Guid.NewGuid().ToString();
            settings.CreatedDate = now;
            settings.LastUpdatedDate = now;
            settings.CreatedBy = null;
            settings.LastUpdatedBy = null;
            settings.IsPlatformManaged = true;
            return settings;
        }

        private static async Task<List<StorageConfiguration>> ReadLegacySeedDocumentsAsync(IMongoDatabase seedDb) =>
            await seedDb.GetCollection<StorageConfiguration>(StorageConfigurationKeys.LegacyCollectionName)
                .Find(Builders<StorageConfiguration>.Filter.Empty)
                .ToListAsync().ConfigureAwait(false);
    }
}
