using Blocks.Genesis;
using MongoDB.Bson;
using MongoDB.Driver;
using System.Linq.Expressions;
using Configuration.DomainService.Notification.ResponseModel;
using Configuration.DomainService.Notification.RequestModel;
using Configuration.DomainService.Storage.Entities;
using Configuration.DomainService.Mail.RequestModel;
using Blocks.Genesis.Entities.Data;
using Blocks.Genesis.Entities.Os;
using Blocks.DataAccess;
using Configuration.DomainService.Organizations;

namespace Configuration.DomainService.Shared.Services
{
    public class ConfigurationRepository : IConfigurationRepository
    {
        private readonly IDbContextProvider _dbContextProvider;
        private readonly IKeyValueStore _keyValueStore;
        private readonly IBlocksDataAccess _dataAccess;

        private const string NotificationKeyPrefix = "notification-config:";
        private const string _notificatonConfigurationCollectionName = "NotificationConfigurations";
        private const string _mailConfigurationCollectionName = "MailServerConfigurations";

        public ConfigurationRepository(
            IDbContextProvider dbContextProvider,
            IKeyValueStore keyValueStore,
            IBlocksDataAccess dataAccess)
        {
            _dbContextProvider = dbContextProvider;
            _keyValueStore = keyValueStore;
            _dataAccess = dataAccess;
        }

        #region Notification

        // Notification configs now live in Genesis KeyValueStores (same tenant DB, impersonated: true).
        // While the old collection still exists (before the migration `cleanup`), blocks-logic still reads and
        // writes it, so reads run today's code unchanged and writes go to the old collection first, then to KV.
        // After `cleanup` the old collection is gone and KV is the only store.
        private static string NotificationKey(string name) => NotificationKeyPrefix + (name ?? string.Empty).Trim();

        private bool LegacyExists()
        {
            var database = _dbContextProvider.GetDatabase();
            if (database == null)
            {
                return false;
            }

            return database
                .ListCollectionNames(new ListCollectionNamesOptions
                {
                    Filter = new BsonDocument("name", _notificatonConfigurationCollectionName)
                })
                .Any();
        }

        private async Task<List<NotificationConfiguration>> GetAllNotificationsFromKvAsync()
        {
            var all = await _keyValueStore.GetByPrefixAsync<NotificationConfiguration>(NotificationKeyPrefix);
            return all?.Where(c => c != null).ToList() ?? new List<NotificationConfiguration>();
        }

        public async Task SaveNotificationConfigurationAsync(NotificationConfiguration configuration)
        {
            if (LegacyExists())
            {
                var collection = _dbContextProvider.GetCollection<NotificationConfiguration>(_notificatonConfigurationCollectionName);

                var filter = Builders<NotificationConfiguration>.Filter.Eq(mc => mc.ItemId, configuration.ItemId);

                await collection.ReplaceOneAsync(
                    filter,
                    configuration,
                    new ReplaceOptions { IsUpsert = true }
                );
            }

            await _keyValueStore.SetAsync(NotificationKey(configuration.Name), configuration);
        }

        public async Task<NotificationConfiguration> GetNotificationConfigurationByIdAsync(string id)
        {
            if (!LegacyExists())
            {
                return (await GetAllNotificationsFromKvAsync()).FirstOrDefault(c => c.ItemId == id)!;
            }

            var collection = _dbContextProvider.GetCollection<NotificationConfiguration>(_notificatonConfigurationCollectionName);

            var filter = Builders<NotificationConfiguration>.Filter.Eq(mc => mc.ItemId, id);
            return await(await collection.FindAsync(filter)).FirstOrDefaultAsync();
        }

        public async Task<GetNotificationConfigurationsResponse> GetNotificationConfigurationsAsync(GetNotificationConfigurationsRequest request)
        {
            if (!LegacyExists())
            {
                var all = await GetAllNotificationsFromKvAsync();
                var sorted = all
                    .OrderByDescending(n => n.CreatedDate)
                    .Skip(request.PageSize * request.Page);
                // Mongo Limit = 0 means "no limit" today; keep that answer for PageSize <= 0.
                var page = (request.PageSize > 0 ? sorted.Take(request.PageSize) : sorted).ToList();

                return new GetNotificationConfigurationsResponse
                {
                    Configurations = page,
                    TotalCount = all.Count,
                    IsSuccess = true
                };
            }

            var collection = _dbContextProvider.GetCollection<NotificationConfiguration>(_notificatonConfigurationCollectionName);
            var filter = FilterDefinition<NotificationConfiguration>.Empty;

            var options = new FindOptions<NotificationConfiguration>
            {
                Skip = request.PageSize * request.Page,
                Limit = request.PageSize,
                Sort = Builders<NotificationConfiguration>.Sort.Descending(n => n.CreatedDate)
            };

            var configurations = await(await collection.FindAsync(filter, options)).ToListAsync();
            var totalCount = await collection.CountDocumentsAsync(_ => true);

            return new GetNotificationConfigurationsResponse
            {
                Configurations = configurations,
                TotalCount = totalCount,
                IsSuccess = true
            };
        }

        public async Task<NotificationConfiguration> GetNotificationConfigurationByNameAsync(string name)
        {
            if (!LegacyExists())
            {
                return (await _keyValueStore.GetAsync<NotificationConfiguration>(NotificationKey(name)))!;
            }

            var collection = _dbContextProvider.GetCollection<NotificationConfiguration>(_notificatonConfigurationCollectionName);

            var filter = Builders<NotificationConfiguration>.Filter.Eq(mc => mc.Name, name);
            return await (await collection.FindAsync(filter)).FirstOrDefaultAsync();
        }

        public async Task<BaseResponse> DeleteNotificationConfigurationAsync(DeleteNotificationConfigurationRequest request)
        {
            if (LegacyExists())
            {
                var collection = _dbContextProvider.GetCollection<NotificationConfiguration>(_notificatonConfigurationCollectionName);
                var filter = Builders<NotificationConfiguration>.Filter.Eq(mc => mc.ItemId, request.ItemId);
                await collection.DeleteOneAsync(filter);
            }

            var existing = (await GetAllNotificationsFromKvAsync()).FirstOrDefault(c => c.ItemId == request.ItemId);
            if (existing != null)
            {
                await _keyValueStore.DeleteAsync(NotificationKey(existing.Name));
            }

            return new BaseResponse { IsSuccess = true };
        }

        #endregion

        #region Mail

        public async Task SaveMailConfigurationAsync(MailServerConfiguration configuration)
        {
            var collection = _dbContextProvider.GetCollection<MailServerConfiguration>(_mailConfigurationCollectionName);

            var filter = Builders<MailServerConfiguration>.Filter.Eq(mc => mc.ItemId, configuration.ItemId);

            // Upsert = update or insert: both gates apply. Denied is an error, not a silent no-op.
            var editFilter = await _dataAccess.EditFilterAsync(OsSchemas.MailServerConfiguration, filter, "ConfigurationRepository.SaveMailConfigurationAsync");
            if (editFilter is null || !await _dataAccess.InsertAllowedAsync(OsSchemas.MailServerConfiguration, "ConfigurationRepository.SaveMailConfigurationAsync"))
                throw new UnauthorizedAccessException("Access to the mail configuration was denied by the data access policy.");

            configuration = await _dataAccess.PrepareUpsertAsync(OsSchemas.MailServerConfiguration, configuration, collection, editFilter, "ConfigurationRepository.SaveMailConfigurationAsync");
            await collection.ReplaceOneAsync(editFilter, configuration, new ReplaceOptions { IsUpsert = true });
        }

        public async Task UpdateMailSenderNameAsync(string configurationId, string senderName, DateTime lastUpdatedDate, string lastUpdatedBy)
        {
            var collection = _dbContextProvider.GetCollection<MailServerConfiguration>(_mailConfigurationCollectionName);

            var filter = Builders<MailServerConfiguration>.Filter.Eq(mc => mc.ItemId, configurationId);
            var update = Builders<MailServerConfiguration>.Update
                .Set(mc => mc.SenderName, senderName)
                .Set(mc => mc.LastUpdatedDate, lastUpdatedDate)
                .Set(mc => mc.LastUpdatedBy, lastUpdatedBy)
                // The project default belongs to the Default organization; a document stored before
                // organizations has no element, and saving it writes one.
                .Set(mc => mc.OrganizationId, OrganizationIds.Default);

            var editFilter = await _dataAccess.EditFilterAsync(OsSchemas.MailServerConfiguration, filter, "ConfigurationRepository.UpdateMailSenderNameAsync");
            if (editFilter is null)
            {
                return;
            }

            await _dataAccess.CheckUpdateAsync(OsSchemas.MailServerConfiguration, update, "ConfigurationRepository.UpdateMailSenderNameAsync");
            await collection.UpdateOneAsync(editFilter, update);
        }

        public async Task<MailServerConfiguration> GetMailConfigurationByIdAsync(string configurationId)
        {
            var collection = _dbContextProvider.GetCollection<MailServerConfiguration>(_mailConfigurationCollectionName);
            var filter = Builders<MailServerConfiguration>.Filter.Eq(mc => mc.ItemId, configurationId);

            // No projection: the result can be saved back as a whole document.
            var scope = await _dataAccess.ReadAsync(OsSchemas.MailServerConfiguration, filter, "ConfigurationRepository.GetMailConfigurationByIdAsync", useProjection: false);
            return scope.Granted ? await scope.Apply(collection).FirstOrDefaultAsync() : default!;
        }

        /// <summary>
        /// Looks a configuration up by the name it is stored under.
        /// </summary>
        /// <remarks>
        /// Typed to the entity and filtered on <c>Name</c>. It previously typed the collection as
        /// the request model and filtered on <c>ConfigurationName</c> — a field no document in
        /// this collection has — so it matched nothing: name uniqueness silently passed for every
        /// name, and a lookup by name never found anything.
        /// </remarks>
        public async Task<MailServerConfiguration> GetMailConfigurationByNameAsync(string configurationName)
        {
            var collection = _dbContextProvider.GetCollection<MailServerConfiguration>(_mailConfigurationCollectionName);
            var filter = Builders<MailServerConfiguration>.Filter.Eq(mc => mc.Name, configurationName);

            var scope = await _dataAccess.ReadAsync(OsSchemas.MailServerConfiguration, filter, "ConfigurationRepository.GetMailConfigurationByNameAsync", useProjection: false);
            return scope.Granted ? await scope.Apply(collection).FirstOrDefaultAsync() : default!;
        }

        public async Task<MailServerConfiguration> GetMailConfigurationByNameForViewAsync(string configurationName)
        {
            var collection = _dbContextProvider.GetCollection<MailServerConfiguration>(_mailConfigurationCollectionName);
            var filter = Builders<MailServerConfiguration>.Filter.Eq(mc => mc.Name, configurationName);

            // Masked: View column (property) rules clear what the caller may not see.
            var scope = await _dataAccess.ReadAsync(OsSchemas.MailServerConfiguration, filter, "ConfigurationRepository.GetMailConfigurationByNameForViewAsync");
            return scope.Granted ? scope.ForView(await scope.Apply(collection).FirstOrDefaultAsync()) : default!;
        }

        public async Task ClearOtherOrganizationDefaultsAsync(string organizationId, string keepConfigurationId, DateTime savedAt)
        {
            var builder = Builders<MailServerConfiguration>.Filter;
            await ClearOtherMarksAsync(
                builder.And(OfOrganization(organizationId), builder.Eq(mc => mc.IsOrganizationDefault, true)),
                Builders<MailServerConfiguration>.Update.Set(mc => mc.IsOrganizationDefault, false),
                keepConfigurationId,
                savedAt,
                "ConfigurationRepository.ClearOtherOrganizationDefaultsAsync");
        }

        public async Task<bool> SetMailProjectFallbackAsync(string configurationId, bool isProjectFallback, DateTime lastUpdatedDate, string lastUpdatedBy)
        {
            var collection = _dbContextProvider.GetCollection<MailServerConfiguration>(_mailConfigurationCollectionName);

            var filter = Builders<MailServerConfiguration>.Filter.Eq(mc => mc.ItemId, configurationId);
            var update = Builders<MailServerConfiguration>.Update
                .Set(mc => mc.IsProjectFallback, isProjectFallback)
                .Set(mc => mc.LastUpdatedDate, lastUpdatedDate)
                .Set(mc => mc.LastUpdatedBy, lastUpdatedBy);

            // Denied is an error, as for a whole-document save, so the caller is never told a mark was set
            // that wasn't.
            var editFilter = await _dataAccess.EditFilterAsync(OsSchemas.MailServerConfiguration, filter, "ConfigurationRepository.SetMailProjectFallbackAsync");
            if (editFilter is null)
                throw new UnauthorizedAccessException("Access to the mail configuration was denied by the data access policy.");

            await _dataAccess.CheckUpdateAsync(OsSchemas.MailServerConfiguration, update, "ConfigurationRepository.SetMailProjectFallbackAsync");
            var result = await collection.UpdateOneAsync(editFilter, update);
            return result.MatchedCount > 0;
        }

        public async Task ClearOtherProjectFallbacksAsync(string keepConfigurationId, DateTime savedAt)
        {
            await ClearOtherMarksAsync(
                Builders<MailServerConfiguration>.Filter.Eq(mc => mc.IsProjectFallback, true),
                Builders<MailServerConfiguration>.Update.Set(mc => mc.IsProjectFallback, false),
                keepConfigurationId,
                savedAt,
                "ConfigurationRepository.ClearOtherProjectFallbacksAsync");
        }

        public async Task PullMailOrganizationDefaultsFromOthersAsync(string keepConfigurationId, IReadOnlyCollection<string> organizationIds)
        {
            var builder = Builders<MailServerConfiguration>.Filter;
            var filter = builder.And(
                OfOrganization(OrganizationIds.Default),
                builder.Ne(mc => mc.ItemId, keepConfigurationId),
                builder.AnyIn(mc => mc.DefaultForOrganizationIds, organizationIds));

            await UpdateOrganizationDefaultsAsync(
                filter,
                Builders<MailServerConfiguration>.Update.PullAll(mc => mc.DefaultForOrganizationIds, organizationIds),
                many: true,
                "ConfigurationRepository.PullMailOrganizationDefaultsFromOthersAsync");
        }

        public async Task<bool> AddMailOrganizationDefaultsAsync(string configurationId, IReadOnlyCollection<string> organizationIds, DateTime lastUpdatedDate, string lastUpdatedBy)
        {
            // $addToSet with $each: a retry, or an organization already listed, adds nothing twice. An empty $each still
            // stamps the audit fields (and stores an empty list), so a remove-only request records who changed it.
            var update = Builders<MailServerConfiguration>.Update
                .AddToSetEach(mc => mc.DefaultForOrganizationIds, organizationIds)
                .Set(mc => mc.LastUpdatedDate, lastUpdatedDate)
                .Set(mc => mc.LastUpdatedBy, lastUpdatedBy);

            var matched = await UpdateOrganizationDefaultsAsync(
                Builders<MailServerConfiguration>.Filter.Eq(mc => mc.ItemId, configurationId),
                update,
                many: false,
                "ConfigurationRepository.AddMailOrganizationDefaultsAsync");
            return matched > 0;
        }

        public async Task PullMailOrganizationDefaultsAsync(string configurationId, IReadOnlyCollection<string> organizationIds)
        {
            await UpdateOrganizationDefaultsAsync(
                Builders<MailServerConfiguration>.Filter.Eq(mc => mc.ItemId, configurationId),
                Builders<MailServerConfiguration>.Update.PullAll(mc => mc.DefaultForOrganizationIds, organizationIds),
                many: false,
                "ConfigurationRepository.PullMailOrganizationDefaultsAsync");
        }

        /// <summary>
        /// One targeted update of <see cref="MailServerConfiguration.DefaultForOrganizationIds"/> through the data access
        /// gates. Denied is an error, as for a whole-document save, so the caller is never told a list changed that
        /// didn't. Returns how many configurations matched.
        /// </summary>
        private async Task<long> UpdateOrganizationDefaultsAsync(
            FilterDefinition<MailServerConfiguration> filter,
            UpdateDefinition<MailServerConfiguration> update,
            bool many,
            string caller)
        {
            var collection = _dbContextProvider.GetCollection<MailServerConfiguration>(_mailConfigurationCollectionName);

            var editFilter = await _dataAccess.EditFilterAsync(OsSchemas.MailServerConfiguration, filter, caller);
            if (editFilter is null)
                throw new UnauthorizedAccessException("Access to the mail configuration was denied by the data access policy.");

            await _dataAccess.CheckUpdateAsync(OsSchemas.MailServerConfiguration, update, caller);
            var result = many
                ? await collection.UpdateManyAsync(editFilter, update)
                : await collection.UpdateOneAsync(editFilter, update);
            return result.MatchedCount;
        }

        /// <summary>
        /// Clears a mark (organization default, project default) on the <paramref name="marked"/> configurations
        /// saved before <paramref name="keepConfigurationId"/>, then settles a race that left several marked.
        /// </summary>
        private async Task ClearOtherMarksAsync(
            FilterDefinition<MailServerConfiguration> marked,
            UpdateDefinition<MailServerConfiguration> update,
            string keepConfigurationId,
            DateTime savedAt,
            string caller)
        {
            var collection = _dbContextProvider.GetCollection<MailServerConfiguration>(_mailConfigurationCollectionName);
            var builder = Builders<MailServerConfiguration>.Filter;

            // MongoDB keeps milliseconds, so compare at that precision or a tie never matches.
            savedAt = new DateTime(savedAt.Ticks - (savedAt.Ticks % TimeSpan.TicksPerMillisecond), savedAt.Kind);

            // One update for every marked configuration. Saves are ordered by (LastUpdatedDate, ItemId), so of
            // two saves racing for the mark the later one wins, and a tie still has a winner.
            if (!await ClearMarksAsync(collection, builder.And(marked, OrderedBefore(keepConfigurationId, savedAt)), update, caller))
            {
                return;
            }

            // A slower save stamped earlier can land after this one's clear. Whoever finishes last
            // sees both marks here and clears every mark ordered before the latest one; a save landing
            // meanwhile that is later still is left alone and settles the marks itself.
            var scope = await _dataAccess.ReadAsync(OsSchemas.MailServerConfiguration, marked, caller, useProjection: false);
            if (!scope.Granted)
            {
                return;
            }

            var holders = await scope.Apply(collection).ToListAsync();
            if (holders.Count > 1)
            {
                var latest = holders
                    .OrderByDescending(mc => mc.LastUpdatedDate)
                    .ThenByDescending(mc => mc.ItemId, StringComparer.Ordinal)
                    .First();
                await ClearMarksAsync(collection, builder.And(marked, OrderedBefore(latest.ItemId, latest.LastUpdatedDate)), update, caller);
            }
        }

        /// <summary>Configurations saved before the given one: earlier, or at the same millisecond with a smaller id.</summary>
        private static FilterDefinition<MailServerConfiguration> OrderedBefore(string itemId, DateTime savedAt)
        {
            var builder = Builders<MailServerConfiguration>.Filter;
            return builder.And(
                builder.Ne(mc => mc.ItemId, itemId),
                builder.Or(
                    builder.Lt(mc => mc.LastUpdatedDate, savedAt),
                    builder.And(builder.Eq(mc => mc.LastUpdatedDate, savedAt), builder.Lt(mc => mc.ItemId, itemId))));
        }

        private async Task<bool> ClearMarksAsync(
            IMongoCollection<MailServerConfiguration> collection,
            FilterDefinition<MailServerConfiguration> filter,
            UpdateDefinition<MailServerConfiguration> update,
            string caller)
        {
            var editFilter = await _dataAccess.EditFilterAsync(OsSchemas.MailServerConfiguration, filter, caller);
            if (editFilter is null)
            {
                return false;
            }

            await _dataAccess.CheckUpdateAsync(OsSchemas.MailServerConfiguration, update, caller);
            await collection.UpdateManyAsync(editFilter, update);
            return true;
        }

        /// <summary>
        /// The organization's configurations. For the Default organization that includes documents
        /// stored without an organization: a missing element matches <c>null</c>.
        /// </summary>
        private static FilterDefinition<MailServerConfiguration> OfOrganization(string organizationId) =>
            OrganizationIds.Normalize(organizationId) == OrganizationIds.Default
                ? Builders<MailServerConfiguration>.Filter.In(mc => mc.OrganizationId, OrganizationIds.StoredDefaultValues)
                : Builders<MailServerConfiguration>.Filter.Eq(mc => mc.OrganizationId, organizationId);

        public async Task<List<MailServerConfiguration>> GetAllMailConfigurationsAsync(string? organizationId)
        {
            var collection = _dbContextProvider.GetCollection<MailServerConfiguration>(_mailConfigurationCollectionName);

            // One query for the organization and the Default organization together, which every
            // organization shares.
            FilterDefinition<MailServerConfiguration> filter;
            if (organizationId is null)
            {
                filter = FilterDefinition<MailServerConfiguration>.Empty;
            }
            else if (OrganizationIds.Normalize(organizationId) == OrganizationIds.Default)
            {
                filter = OfOrganization(OrganizationIds.Default);
            }
            else
            {
                filter = Builders<MailServerConfiguration>.Filter.Or(OfOrganization(organizationId), OfOrganization(OrganizationIds.Default));
            }

            // Unprojected: the projection lists the fields of the project's stored schema document,
            // and documents created before IsOrganizationDefault existed don't list it, which would
            // load every configuration as not the default. ForView below still clears what a column
            // rule hides from the caller.
            var scope = await _dataAccess.ReadAsync(OsSchemas.MailServerConfiguration, filter, "ConfigurationRepository.GetAllMailConfigurationsAsync", useProjection: false);
            if (!scope.Granted)
            {
                return new List<MailServerConfiguration>();
            }

            // Only the API lists these: View column (property) rules clear what the caller may not see.
            return scope.ForView(await scope.Apply(collection).SortByDescending(doc => doc.IsDefault).ToListAsync());
        }

        public async Task<List<MailServerConfiguration>> GetMailConfigurationsBySecretReferenceAsync(string secretReference)
        {
            if (string.IsNullOrWhiteSpace(secretReference))
            {
                // An empty reference is what every configuration without a secret carries, so
                // matching on it would report unrelated configurations as dependents.
                return new List<MailServerConfiguration>();
            }

            var collection = _dbContextProvider.GetCollection<MailServerConfiguration>(_mailConfigurationCollectionName);
            // Either reference field: an Office 365 OAuth client secret or a mailbox password.
            var filter = Builders<MailServerConfiguration>.Filter.Or(
                Builders<MailServerConfiguration>.Filter.Eq(mc => mc.ClientSecretReference, secretReference),
                Builders<MailServerConfiguration>.Filter.Eq(mc => mc.AccountPasswordReference, secretReference));

            var scope = await _dataAccess.ReadAsync(OsSchemas.MailServerConfiguration, filter, "ConfigurationRepository.GetMailConfigurationsBySecretReferenceAsync");
            return scope.Granted ? await scope.Apply(collection).ToListAsync() : new List<MailServerConfiguration>();
        }

        public async Task DeleteMailConfigurationAsync(string configurationId)
        {
            var collection = _dbContextProvider.GetCollection<MailServerConfiguration>(_mailConfigurationCollectionName);
            var filter = Builders<MailServerConfiguration>.Filter.Eq(mc => mc.ItemId, configurationId);

            var deleteFilter = await _dataAccess.DeleteFilterAsync(OsSchemas.MailServerConfiguration, filter, "ConfigurationRepository.DeleteMailConfigurationAsync");
            if (deleteFilter is null)
            {
                return;
            }

            await collection.DeleteOneAsync(deleteFilter);
        }

        #endregion

        public async Task UpsertAsync<T>(T data, Expression<Func<T, bool>> filterExpression, string collectionName = "")
        {
            IMongoCollection<T> collection = _dbContextProvider.GetCollection<T>(string.IsNullOrWhiteSpace(collectionName) ? (typeof(T).Name + "s") : collectionName);

            var options = new ReplaceOptions { IsUpsert = true };
            await collection.ReplaceOneAsync(filterExpression, data, options);
        }
    }
}

