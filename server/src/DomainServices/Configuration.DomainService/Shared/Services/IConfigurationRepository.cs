using Blocks.Genesis;
using Configuration.DomainService.Mail.RequestModel;
using Configuration.DomainService.Notification.RequestModel;
using Configuration.DomainService.Notification.ResponseModel;
using Configuration.DomainService.Storage.Entities;
using MongoDB.Bson;
using System.Linq.Expressions;
using Blocks.Genesis.Entities.Data;
using Blocks.Genesis.Entities.Os;

namespace Configuration.DomainService.Shared.Services
{
    public interface IConfigurationRepository
    {
        #region Notification

        Task SaveNotificationConfigurationAsync(NotificationConfiguration configuration);
        Task<NotificationConfiguration> GetNotificationConfigurationByIdAsync(string id);
        Task<GetNotificationConfigurationsResponse> GetNotificationConfigurationsAsync(GetNotificationConfigurationsRequest request);
        Task<BaseResponse> DeleteNotificationConfigurationAsync(DeleteNotificationConfigurationRequest request);
        Task<NotificationConfiguration> GetNotificationConfigurationByNameAsync(string name);

        #endregion

        #region Mail

        Task SaveMailConfigurationAsync(MailServerConfiguration configuration);

        /// <summary>
        /// Sets the sender name and audit fields of one configuration in place, leaving every other
        /// field of the stored document untouched — including any the entity does not map. Also writes
        /// the Default organization, which the project default record belongs to, so a record stored
        /// before organizations gets the element on its first save.
        /// </summary>
        Task UpdateMailSenderNameAsync(string configurationId, string senderName, DateTime lastUpdatedDate, string lastUpdatedBy);
        Task<MailServerConfiguration> GetMailConfigurationByIdAsync(string configurationId);
        Task<MailServerConfiguration> GetMailConfigurationByNameAsync(string configurationName);
        /// <summary>The configuration as the caller may see it: properties a column rule hides are left out. Never save it back.</summary>
        Task<MailServerConfiguration> GetMailConfigurationByNameForViewAsync(string configurationName);
        /// <summary>
        /// The configurations the API lists, in one query: all of them for a null
        /// <paramref name="organizationId"/>, the Default organization's for <c>"default"</c>, and
        /// that organization's plus the Default organization's for any other id. A document without
        /// an organization counts as the Default organization's.
        /// </summary>
        Task<List<MailServerConfiguration>> GetAllMailConfigurationsAsync(string? organizationId);

        /// <summary>
        /// Clears <see cref="MailServerConfiguration.IsOrganizationDefault"/>, in one update, on the
        /// organization's configurations saved before <paramref name="keepConfigurationId"/> (by
        /// <paramref name="savedAt"/>, then id). Racing saves can still leave several marked; then every
        /// mark ordered before the latest one is cleared, which can include the kept configuration's own.
        /// </summary>
        Task ClearOtherOrganizationDefaultsAsync(string organizationId, string keepConfigurationId, DateTime savedAt);

        /// <summary>
        /// Sets <see cref="MailServerConfiguration.IsProjectFallback"/> and the audit fields of one configuration in
        /// place, leaving every other field of the stored document untouched. Throws
        /// <see cref="UnauthorizedAccessException"/> when the data access policy denies the update. False when
        /// nothing matched: the configuration is gone, or the policy's edit filter leaves it out.
        /// </summary>
        Task<bool> SetMailProjectFallbackAsync(string configurationId, bool isProjectFallback, DateTime lastUpdatedDate, string lastUpdatedBy);

        /// <summary>
        /// Clears <see cref="MailServerConfiguration.IsProjectFallback"/>, in one update, on every configuration saved
        /// before <paramref name="keepConfigurationId"/> (by <paramref name="savedAt"/>, then id), exactly like
        /// <see cref="ClearOtherOrganizationDefaultsAsync"/> but across the whole project.
        /// </summary>
        Task ClearOtherProjectFallbacksAsync(string keepConfigurationId, DateTime savedAt);

        /// <summary>
        /// Removes <paramref name="organizationIds"/> from <see cref="MailServerConfiguration.DefaultForOrganizationIds"/>
        /// of every Default organization configuration except <paramref name="keepConfigurationId"/>, in one update.
        /// Throws <see cref="UnauthorizedAccessException"/> when the data access policy denies the update.
        /// </summary>
        Task PullMailOrganizationDefaultsFromOthersAsync(string keepConfigurationId, IReadOnlyCollection<string> organizationIds);

        /// <summary>
        /// Adds <paramref name="organizationIds"/> to <see cref="MailServerConfiguration.DefaultForOrganizationIds"/> of
        /// one configuration (no duplicates) and sets its audit fields. Throws <see cref="UnauthorizedAccessException"/>
        /// when the data access policy denies the update; false when nothing matched.
        /// </summary>
        Task<bool> AddMailOrganizationDefaultsAsync(string configurationId, IReadOnlyCollection<string> organizationIds, DateTime lastUpdatedDate, string lastUpdatedBy);

        /// <summary>
        /// Removes <paramref name="organizationIds"/> from <see cref="MailServerConfiguration.DefaultForOrganizationIds"/>
        /// of one configuration. Throws <see cref="UnauthorizedAccessException"/> when the data access policy denies the
        /// update.
        /// </summary>
        Task PullMailOrganizationDefaultsAsync(string configurationId, IReadOnlyCollection<string> organizationIds);

        /// <summary>
        /// The configurations whose <see cref="MailServerConfiguration.ClientSecretReference"/> or
        /// <see cref="MailServerConfiguration.AccountPasswordReference"/> equals
        /// <paramref name="secretReference"/>, in the caller's tenant. Used to warn before a secret
        /// is archived or purged; never returns anything for a blank reference.
        /// </summary>
        Task<List<MailServerConfiguration>> GetMailConfigurationsBySecretReferenceAsync(string secretReference);
        Task DeleteMailConfigurationAsync(string configurationId);

        #endregion

        Task UpsertAsync<T>(T data, Expression<Func<T, bool>> filterExpression, string collectionName = "");
    }
}

