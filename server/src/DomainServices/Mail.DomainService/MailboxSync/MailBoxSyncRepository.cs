using Blocks.Genesis;
using Blocks.DataAccess;
using Mail.DomainService.Entities;
using Mail.DomainService.Ses;
using MongoDB.Driver;
using Blocks.Genesis.Entities.Logic;

namespace Mail.DomainService.MailboxSync
{
    public class MailBoxSyncRepository : IMailBoxSyncRepository
    {
        private readonly IDbContextProvider _dbContextProvider;
        private readonly IBlocksSecret _blocksSecret;

        private readonly IBlocksDataAccess _dataAccess;

        public MailBoxSyncRepository(IDbContextProvider dbContextProvider, IBlocksSecret blocksSecret, IBlocksDataAccess dataAccess)
        {
            _dbContextProvider = dbContextProvider;
            _blocksSecret = blocksSecret;
            _dataAccess = dataAccess;
        }

        public async Task<bool> ExistsAsync(string messageId, string configurationId, string tenantId)
        {
            var dbContext = _dbContextProvider.GetDatabase(tenantId);
            var mailCollection = dbContext.GetCollection<MailBoxEntity>($"{nameof(MailBoxEntity)}s");
            // Per mailbox, as the partial unique index (InboundMailIndex) is: the same mail delivered to two of a
            // tenant's mailboxes is stored once for each. (The old service checked the whole tenant.)
            var filter = Builders<MailBoxEntity>.Filter.Eq(x => x.MessageId, messageId)
                         & Builders<MailBoxEntity>.Filter.Eq(x => x.MailServerConfigurationId, configurationId)
                         & Builders<MailBoxEntity>.Filter.Eq(x => x.IsInbound, true);
            // Sync worker: no user context, so the helper takes its no-user-context skip path.
            var scope = await _dataAccess.ReadAsync(LogicSchemas.MailBoxEntity, filter, "MailBoxSync.MailRepository.Exists", tenantId, useProjection: false);
            return scope.Granted && await mailCollection.Find(scope.Filter).AnyAsync();
        }

        public async Task InsertAsync(MailBoxEntity mail, string tenantId)
        {
            var dbContext = _dbContextProvider.GetDatabase(tenantId);
            var mailCollection = dbContext.GetCollection<MailBoxEntity>($"{nameof(MailBoxEntity)}s");
            if (!await _dataAccess.InsertAllowedAsync(LogicSchemas.MailBoxEntity, "MailBoxSync.MailRepository.Insert", tenantId))
                throw new UnauthorizedAccessException("Mailbox mail create is not allowed by the data access policy.");
            await _dataAccess.PrepareWriteAsync(LogicSchemas.MailBoxEntity, mail, isInsert: true, "MailBoxSync.MailRepository.Insert", tenantId);
            await mailCollection.InsertOneAsync(mail);
        }

        public async Task<List<Tenant>> GetTenantsAsync()
        {
            var dbContext = _dbContextProvider.GetDatabase(_blocksSecret.DatabaseConnectionString, _blocksSecret.RootDatabaseName);
            var tenantCollection = dbContext.GetCollection<Tenant>("Tenants");
            var filter = Builders<Tenant>.Filter.Eq(x => x.IsDisabled, false);
            return await (await tenantCollection.FindAsync(filter)).ToListAsync();
        }

        public async Task<List<MailServerConfiguration>> GetImapConfigurationsAsync(Tenant tenant)
        {
            var dbContext = _dbContextProvider.GetDatabase(tenant.TenantId);
            var configCollection = dbContext.GetCollection<MailServerConfiguration>("MailServerConfigurations");
            var filter = Builders<MailServerConfiguration>.Filter.Where(c => c.IsInbound);
            return await (await configCollection.FindAsync(filter)).ToListAsync();
        }

        public async Task<MailBoxSyncCursor?> GetSyncCursorAsync(string configurationId, string tenantId)
        {
            var collection = SyncCursors(tenantId);
            var filter = Builders<MailBoxSyncCursor>.Filter.Eq(x => x.ConfigurationId, configurationId);
            var scope = await _dataAccess.ReadAsync(LogicSchemas.MailBoxSyncCursor, filter, "MailBoxSync.MailRepository.GetSyncCursor", tenantId);
            return scope.Granted ? await scope.Apply(collection).FirstOrDefaultAsync() : null;
        }

        public async Task SaveSyncCursorAsync(MailBoxSyncCursor cursor, string tenantId)
        {
            var collection = SyncCursors(tenantId);
            var filter = Builders<MailBoxSyncCursor>.Filter.Eq(x => x.ConfigurationId, cursor.ConfigurationId);
            // Upsert: the EDIT filter is ANDed on the match; a denied EDIT means no write (insert half not gated separately).
            var edit = await _dataAccess.EditFilterAsync(LogicSchemas.MailBoxSyncCursor, filter, "MailBoxSync.MailRepository.SaveSyncCursor", tenantId);
            if (edit is null) return;
            await collection.ReplaceOneAsync(edit, cursor, new ReplaceOptions { IsUpsert = true });
        }

        private IMongoCollection<MailBoxSyncCursor> SyncCursors(string tenantId) =>
            _dbContextProvider.GetDatabase(tenantId).GetCollection<MailBoxSyncCursor>($"{nameof(MailBoxSyncCursor)}s");
    }

    public interface IMailBoxSyncRepository
    {
        Task<bool> ExistsAsync(string messageId, string configurationId, string tenantId);
        Task InsertAsync(MailBoxEntity mail, string tenantId);
        Task<List<Tenant>> GetTenantsAsync();
        Task<List<MailServerConfiguration>> GetImapConfigurationsAsync(Tenant tenant);
        Task<MailBoxSyncCursor?> GetSyncCursorAsync(string configurationId, string tenantId);
        Task SaveSyncCursorAsync(MailBoxSyncCursor cursor, string tenantId);
    }
}
