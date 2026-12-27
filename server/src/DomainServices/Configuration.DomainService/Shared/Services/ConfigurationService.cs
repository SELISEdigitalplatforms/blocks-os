using Blocks.Genesis;
using FluentValidation;
using Configuration.DomainService.Shared.Utilities;
using Configuration.DomainService.Notification.RequestModel;
using Configuration.DomainService.Notification.ResponseModel;
using Blocks.Genesis.Entities.Data;
using Blocks.Genesis.Entities.Os;
using Configuration.DomainService.Notification.Propagation;
using Configuration.DomainService.Notification.Push;
using Configuration.DomainService.Notification.Services;
using Microsoft.Extensions.Logging;
using Configuration.DomainService.Shared.Secrets;

namespace Configuration.DomainService.Shared.Services
{
    public class ConfigurationService : IConfigurationService
    {
        private readonly IConfigurationRepository _configurationRepository;
        private readonly IValidator<SaveNotificationConfigurationRequest> _notificatonConfigurationValidator;
        private readonly IMessageClient _messageClient;
        private readonly ITenants _tenants;
        private readonly INotificationAudienceGrantGuard _grantGuard;
        private readonly INotificationPushOptionsService _pushOptions;
        private readonly IConsoleNotificationConfigReader _consoleNotificationConfigReader;
        private readonly ILogger<ConfigurationService> _logger;


        public ConfigurationService(IConfigurationRepository configurationRepository,
                                    IValidator<SaveNotificationConfigurationRequest> notificatonConfigurationValidator,
                                    IMessageClient messageClient,
                                    ITenants tenants,
                                    INotificationAudienceGrantGuard grantGuard,
                                    INotificationPushOptionsService pushOptions,
                                    IConsoleNotificationConfigReader consoleNotificationConfigReader,
                                    ILogger<ConfigurationService> logger)
        {
            _consoleNotificationConfigReader = consoleNotificationConfigReader;
            _pushOptions = pushOptions;
            _grantGuard = grantGuard;
            _tenants = tenants;
            _logger = logger;
            _configurationRepository = configurationRepository;
            _notificatonConfigurationValidator = notificatonConfigurationValidator;
            _messageClient = messageClient;
        }

        #region Notification

        public async Task<BaseResponse> SaveNotificationConfigurationAsync(SaveNotificationConfigurationRequest configuration)
        {
            var validationResult = await _notificatonConfigurationValidator.ValidateAsync(configuration);

            if (!validationResult.IsValid)
            {
                return new BaseResponse
                {
                    IsSuccess = false,
                    // One message per field: two rules failing on the same field must not break the response.
                    Errors = validationResult.Errors
                        .GroupBy(e => e.PropertyName)
                        .ToDictionary(g => g.Key, g => g.First().ErrorMessage)
                };
            }

            var stored = await _configurationRepository.GetNotificationConfigurationByNameAsync(configuration.Name);
            var storedIsBuiltIn = stored?.IsBuiltIn == true;
            var isRoot = NotificationSaveRules.NeedsRootCheck(stored, configuration) && IsRootCaller();

            var refusal = NotificationSaveRules.FindRefusal(stored, configuration, isRoot)
                ?? await FindGrantRefusalAsync(stored, configuration, isRoot)
                ?? await FindPushOptionsRefusalAsync(stored, configuration, isRoot);
            if (refusal is not null)
            {
                return Refused(refusal.Value.Field, refusal.Value.Key);
            }

            var repoConfig = NotificationSaveRules.Apply(stored, configuration, isRoot);

            refusal = NotificationSaveRules.FindMergedRefusal(repoConfig, configuration);
            if (refusal is not null)
            {
                return Refused(refusal.Value.Field, refusal.Value.Key);
            }

            await _configurationRepository.SaveNotificationConfigurationAsync(repoConfig);

            // After the config: options without a config would be read for nothing. The config save stands if this
            // fails; saving again stores the options (same values, idempotent).
            if (!NotificationSaveRules.IsLocked(stored, configuration, isRoot) && !await _pushOptions.SaveAsync(configuration))
            {
                return Refused(nameof(configuration.PushOptions), Constants.NotificationPushOptionsNotStored);
            }

            // Only a root change to a built-in config reaches the other tenants. Custom configs never travel.
            if (isRoot && (repoConfig.IsBuiltIn || storedIsBuiltIn))
            {
                return await PublishBuiltInChangeAsync(NotificationConfigurationChangeAction.Upsert, repoConfig);
            }

            return new BaseResponse { IsSuccess = true };
        }

        /// <summary>A non-root editor may add only roles and permissions they hold or manage (IAM grant scope).</summary>
        private async Task<SaveRefusal?> FindGrantRefusalAsync(NotificationConfiguration? stored, SaveNotificationConfigurationRequest request, bool isRoot)
        {
            if (isRoot || !NotificationSaveRules.PicksRolesOrPermissions(request.Audience) || NotificationSaveRules.IsLocked(stored, request, isRoot))
            {
                return null;
            }

            var key = await _grantGuard.FindRefusalAsync(request.Audience!, stored?.Audience);
            return key is null ? null : new SaveRefusal(nameof(request.Audience), key);
        }

        /// <summary>A personal (audience-locked) notice: push platforms and options stay as stored, like the push message.</summary>
        private async Task<SaveRefusal?> FindPushOptionsRefusalAsync(NotificationConfiguration? stored, SaveNotificationConfigurationRequest request, bool isRoot)
        {
            if (!NotificationSaveRules.IsLocked(stored, request, isRoot) || !await _pushOptions.ChangesStoredAsync(request))
            {
                return null;
            }

            return new SaveRefusal(nameof(request.PushOptions), Constants.NotificationAudienceIsLocked);
        }

        public async Task<GetNotificationConfigurationsResponse> GetNotificationConfigurationsAsync(GetNotificationConfigurationsRequest request)
        {
            var response = await _configurationRepository.GetNotificationConfigurationsAsync(request);
            if (!request.IncludeConsoleBuiltIns || request.Page != 0 || response is null)
            {
                return response;
            }

            // After the repository call, so its KV and legacy answers get the same rows. TotalCount stays the own count
            // and PageSize does not cut the appended rows.
            var own = response.Configurations ?? new List<NotificationConfiguration>();
            var appended = await GetConsoleBuiltInsAsync(own);
            if (appended.Count > 0)
            {
                response.Configurations = own.Concat(appended).ToList();
            }

            return response;
        }

        /// <summary>
        /// For a console caller, the root's built-in Console configs not already listed (R10), read and never copied.
        /// Best effort: a failed lookup or read lists nothing more, never fails the request, and logs the error type only.
        /// </summary>
        private async Task<List<NotificationConfiguration>> GetConsoleBuiltInsAsync(List<NotificationConfiguration> own)
        {
            try
            {
                var rootTenant = TryGetConsoleCaller();
                if (rootTenant is null)
                {
                    return new List<NotificationConfiguration>();
                }

                return SelectConsoleBuiltIns(await _consoleNotificationConfigReader.GetAsync(rootTenant), own);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Console notification configs not listed. ErrorType={ErrorType}", ex.GetType().Name);
                return new List<NotificationConfiguration>();
            }
        }

        /// <summary>
        /// The caller's root tenant when the caller is the console (R9): its original tenant (its tenant when no original
        /// tenant is set) is flagged <c>IsRootTenant</c>; otherwise null. Throws when the lookup does.
        /// </summary>
        private Tenant? TryGetConsoleCaller()
        {
            var context = BlocksContext.GetContext();
            var tenantId = context?.OriginalTenantId;
            if (string.IsNullOrWhiteSpace(tenantId))
            {
                tenantId = context?.TenantId;
            }

            if (string.IsNullOrWhiteSpace(tenantId))
            {
                return null;
            }

            var tenant = _tenants.GetTenantByID(tenantId);
            return tenant?.IsRootTenant == true ? tenant : null;
        }

        /// <summary>
        /// R10: built-in Console rows with a hub method, newest first (ties by name), minus a row whose trimmed method an own
        /// or earlier kept row has (case-insensitive: the SignalR JS client lower-cases method names, so genesis-os never
        /// registers one twice). Only the method decides (#113 Q3: A): an own row with the same name but another method
        /// does not hide the root row, or the console would never listen for that method in the project.
        /// </summary>
        private static List<NotificationConfiguration> SelectConsoleBuiltIns(
            IEnumerable<NotificationConfiguration> rootRows,
            IReadOnlyCollection<NotificationConfiguration> own)
        {
            var methods = own
                .Where(c => !string.IsNullOrWhiteSpace(c.NotifyMethod))
                .Select(c => c.NotifyMethod.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var candidates = rootRows
                .Where(r => r is { IsBuiltIn: true, Scope: NotificationScope.Console } && !string.IsNullOrWhiteSpace(r.NotifyMethod))
                .OrderByDescending(r => r.CreatedDate)
                .ThenBy(r => r.Name, StringComparer.Ordinal);

            var kept = new List<NotificationConfiguration>();
            foreach (var row in candidates)
            {
                if (methods.Add(row.NotifyMethod.Trim()))
                {
                    kept.Add(row);
                }
            }

            return kept;
        }

        public async Task<NotificationConfigurationDetail?> GetNotificationConfigurationAsync(GetNotificationConfigurationRequest request)
        {
            var configuration = await _configurationRepository.GetNotificationConfigurationByIdAsync(request.ItemId);
            if (configuration is null)
            {
                return null;
            }

            return NotificationConfigurationDetail.From(configuration, await _pushOptions.GetAsync(configuration.Name));
        }

        public async Task<BaseResponse> DeleteNotificationConfigurationAsync(DeleteNotificationConfigurationRequest request)
        {
            var stored = string.IsNullOrWhiteSpace(request?.ItemId)
                ? null
                : await _configurationRepository.GetNotificationConfigurationByIdAsync(request.ItemId);

            if (stored?.IsBuiltIn != true)
            {
                var deleted = await _configurationRepository.DeleteNotificationConfigurationAsync(request!);
                await DeletePushOptionsAsync(stored, deleted);
                return deleted;
            }

            if (!IsRootCaller())
            {
                return Refused(nameof(request.ItemId), Constants.OnlyRootTenantCanManageBuiltInNotificationConfiguration);
            }

            var response = await _configurationRepository.DeleteNotificationConfigurationAsync(request!);
            await DeletePushOptionsAsync(stored, response);
            if (!response.IsSuccess)
            {
                return response;
            }

            return await PublishBuiltInChangeAsync(NotificationConfigurationChangeAction.Delete, stored);
        }

        private async Task DeletePushOptionsAsync(NotificationConfiguration? stored, BaseResponse deleteResponse)
        {
            if (stored is not null && deleteResponse.IsSuccess)
            {
                await _pushOptions.DeleteAsync(stored.Name);
            }
        }

        private static BaseResponse Refused(string field, string errorKey) => new()
        {
            IsSuccess = false,
            Errors = new Dictionary<string, string> { { field, errorKey } }
        };

        /// <summary>
        /// Root = the caller's tenant is flagged <c>IsRootTenant</c>. Same signal as blocks-iam
        /// <c>IsRoot()</c> and <c>SecretAuthorizationService.IsRootTenant</c>. A lookup failure is never read as root.
        /// </summary>
        private bool IsRootCaller()
        {
            var tenantId = BlocksContext.GetContext()?.TenantId;
            if (string.IsNullOrWhiteSpace(tenantId))
            {
                return false;
            }

            try
            {
                return _tenants.GetTenantByID(tenantId)?.IsRootTenant == true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Tenant lookup failed while checking the root tenant. ErrorType={ErrorType}", ex.GetType().Name);
                return false;
            }
        }

        /// <summary>
        /// The change is already saved for the root tenant. If queuing fails, the save stands and the response says
        /// that the copy to other tenants was not queued; saving the config again queues it again (the copy is idempotent).
        /// </summary>
        private async Task<BaseResponse> PublishBuiltInChangeAsync(NotificationConfigurationChangeAction action, NotificationConfiguration configuration)
        {
            try
            {
                await _messageClient.SendToConsumerAsync(new ConsumerMessage<BuiltInNotificationConfigurationChangedEvent>
                {
                    ConsumerName = Constants.NotificationConfigurationQueue,
                    Payload = new BuiltInNotificationConfigurationChangedEvent
                    {
                        Action = action,
                        Name = configuration.Name,
                        SourceTenantId = BlocksContext.GetContext()?.TenantId ?? string.Empty,
                        Snapshot = configuration
                    }
                });

                return new BaseResponse { IsSuccess = true };
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Built-in notification config saved but its copy to other tenants was not queued. Name={Name} Action={Action} ErrorType={ErrorType}",
                    LogSafe.Value(configuration.Name), action, ex.GetType().Name);

                return new BaseResponse
                {
                    IsSuccess = true,
                    Errors = new Dictionary<string, string> { { "Propagation", Constants.NotificationConfigurationPropagationNotQueued } }
                };
            }
        }

        #endregion

    }
}

