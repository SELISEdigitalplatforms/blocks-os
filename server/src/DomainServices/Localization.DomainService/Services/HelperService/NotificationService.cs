using Blocks.Genesis;
using Localization.DomainService.Services;
using Localization.DomainService.Shared.DTOs;
using Microsoft.Extensions.Configuration;
using System.Text.Json;

namespace Localization.DomainService.Services.HelperService
{
    public class NotificationService : INotificationService
    {
        private const string RootTenantIdKey = "RootTenantId";
        private const string _notificationServiceUrlKey = "NotificationServiceUrl";
        private const string _blocksKeyHeader = "x-blocks-key";
        private const string _secretHeader = "Secret";

        private readonly ICryptoService _cryptoService;
        private readonly ITenants _tenants;
        private readonly IConfiguration _configuration;
        private readonly IHttpHelperServices _httpHelperServices;
        public NotificationService(
                                   ICryptoService cryptoService,
                                   ITenants tenants,
                                   IConfiguration configuration,
                                   IHttpHelperServices httpHelperServices)
        {
            _cryptoService = cryptoService;
            _tenants = tenants;
            _configuration = configuration;
            _httpHelperServices = httpHelperServices;
        }

        public const string ExportReadyTitle = "Export ready";
        public const string ExportFailedTitle = "Export failed";

        /// <summary>
        /// The <c>DenormalizedPayload</c> of an export result: <c>{"Message": {...}}</c> with the existing
        /// <c>IsSuccess</c>, <c>FileId</c>, <c>title</c> and <c>description</c>, plus the file name, status, reason and key count.
        /// </summary>
        public static string BuildExportPayload(UilmExportOutcome outcome)
        {
            ArgumentNullException.ThrowIfNull(outcome);
            var isSuccess = outcome.IsSuccess;
            return JsonSerializer.Serialize(new
            {
                Message = new
                {
                    IsSuccess = isSuccess,
                    FileId = outcome.FileId,
                    FileName = outcome.FileName,
                    Status = outcome.Status,
                    ErrorCode = isSuccess ? null : outcome.ErrorCode,
                    ErrorMessage = isSuccess ? null : outcome.ErrorMessage,
                    KeyCount = isSuccess ? outcome.KeyCount : null,
                    title = isSuccess ? ExportReadyTitle : ExportFailedTitle,
                    description = isSuccess
                        ? $"{outcome.FileName} is ready to download."
                        : string.IsNullOrEmpty(outcome.FileName) ? outcome.ErrorMessage : $"{outcome.FileName}: {outcome.ErrorMessage}"
                }
            });
        }

        public async Task<bool> NotifyExportEvent(UilmExportOutcome outcome)
        {
            ArgumentNullException.ThrowIfNull(outcome);
            var response = outcome.IsSuccess;
            var requestData = new
            {
                ConnectionId = outcome.MessageCoRelationId,
                Roles = new List<string> { },
                // Only the user who asked for the export.
                UserIds = new List<string> { outcome.CreatedBy ?? BlocksContext.GetContext()?.UserId ?? "" },
                DenormalizedPayload = BuildExportPayload(outcome),
                SaveDenormalizedPayloadAsAnObject = false,
                ConfigurationName = _configuration["BlocksAppNotificationReceiver"],
                ContentAvailable = true,
                ResponseKey = outcome.MessageCoRelationId,
                ResponseValue = response.ToString(),
            };

            var blocksKey = _configuration[RootTenantIdKey];
            var rootTenantId = _configuration[RootTenantIdKey];
            var salt = _tenants.GetTenantByID(rootTenantId)?.TenantSalt;
            var actulalSecret = _cryptoService.Hash(rootTenantId, salt);

            var url = _configuration[_notificationServiceUrlKey];
            var headers = new Dictionary<string, string>
            {
                { _blocksKeyHeader, blocksKey },
                { _secretHeader, actulalSecret}
            };

            var (result1, _) = await _httpHelperServices.MakeHttpPostRequest<NotificationResponse>(
                 requestData, url, headers);
    
            return result1 != null && result1.isSuccess;
        }

        public const string ImportSucceededDescription = "Completed import";
        public const string ImportFailedDescription = "Import failed";

        public async Task<bool> NotifyImportEvent(bool isSuccess, string? messageCoRelationId, string fileId, Import.UilmImportResult result)
        {
            ArgumentNullException.ThrowIfNull(result);
            var requestData = new
            {
                ConnectionId = messageCoRelationId,
                Roles = new List<string>(),
                UserIds = new List<string> { BlocksContext.GetContext()?.UserId ?? "" },
                DenormalizedPayload = JsonSerializer.Serialize(new
                {
                    Message = new
                    {
                        IsSuccess = isSuccess,
                        title = "Uilm Import Completed",
                        description = isSuccess ? ImportSucceededDescription : ImportFailedDescription,
                        FileId = fileId,
                        Result = new
                        {
                            created = result.Created,
                            updated = result.Updated,
                            unchanged = result.Unchanged,
                            skipped = result.Skipped,
                            newModules = result.NewModules,
                            skippedLanguages = result.SkippedLanguages,
                            errorCode = result.ErrorCode,
                        },
                    }
                }),
                SaveDenormalizedPayloadAsAnObject = false,
                ConfigurationName = _configuration["BlocksAppNotificationReceiver"],
                ContentAvailable = true,
                ResponseKey = messageCoRelationId,
                ResponseValue = isSuccess.ToString(),
            };

            return await PostAsync(requestData).ConfigureAwait(false);
        }

        /// <summary>Posts a notification as the root tenant; true when the notification service accepted it.</summary>
        private async Task<bool> PostAsync(object requestData)
        {
            var rootTenantId = _configuration[RootTenantIdKey] ?? string.Empty;
            var salt = _tenants.GetTenantByID(rootTenantId)?.TenantSalt;
            var actualSecret = _cryptoService.Hash(rootTenantId, salt) ?? string.Empty;

            var url = _configuration[_notificationServiceUrlKey] ?? string.Empty;
            var headers = new Dictionary<string, string>
            {
                { _blocksKeyHeader, rootTenantId },
                { _secretHeader, actualSecret }
            };

            var (response, _) = await _httpHelperServices.MakeHttpPostRequest<NotificationResponse>(requestData, url, headers).ConfigureAwait(false);
            return response != null && response.isSuccess;
        }

        public const string ImportReviewTitle = "Uilm Import Review";
        public const string ImportReviewReadyDescription = "Your import file is ready to review";
        public const string ImportReviewFailedDescription = "Your import file could not be analysed";

        /// <summary>The <c>DenormalizedPayload</c> of a review's analysis result.</summary>
        public static string BuildImportReviewPayload(string reviewId, string fileId, bool isReady, string? errorCode) => JsonSerializer.Serialize(new
        {
            Message = new
            {
                Kind = "review",
                IsSuccess = isReady,
                title = ImportReviewTitle,
                description = isReady ? ImportReviewReadyDescription : ImportReviewFailedDescription,
                ReviewId = reviewId,
                FileId = fileId,
                ErrorCode = isReady ? null : errorCode,
            }
        });

        public async Task<bool> NotifyImportReviewEvent(string reviewId, string fileId, string createdBy, bool isReady, string? errorCode)
        {
            var requestData = new
            {
                ConnectionId = reviewId,
                Roles = new List<string>(),
                // Only the user who started the review.
                UserIds = new List<string> { createdBy },
                DenormalizedPayload = BuildImportReviewPayload(reviewId, fileId, isReady, errorCode),
                SaveDenormalizedPayloadAsAnObject = false,
                ConfigurationName = _configuration["BlocksAppNotificationReceiver"],
                ContentAvailable = true,
                ResponseKey = reviewId,
                ResponseValue = isReady.ToString(),
            };

            return await PostAsync(requestData).ConfigureAwait(false);
        }

        public const string TranslateAllDescription = "Completed translation for all keys";
        public const string TranslateKeyDescription = "Completed translation for specific language key";

        /// <summary>
        /// The completion description: <paramref name="baseText"/>, then the skipped keys and the keys that could not
        /// be fully translated when there are any. With neither, the text is unchanged.
        /// </summary>
        public static string BuildTranslationDescription(string baseText, int skippedCount, int notTranslatedCount)
        {
            var description = baseText;
            if (skippedCount > 0)
            {
                description += $"; {skippedCount} keys were skipped because they changed during translation";
            }
            if (notTranslatedCount > 0)
            {
                description += $"; {notTranslatedCount} keys could not be fully translated and can be translated again";
            }
            return description;
        }

        public async Task<bool> NotifyTranslateAllEvent(bool response, string? messageCoRelationId, int skippedCount, int notTranslatedCount)
        {
            var requestData = new
            {
                ConnectionId = messageCoRelationId,
                Roles = new List<string> { },
                UserIds = new List<string> { BlocksContext.GetContext()?.UserId ?? "" },
                DenormalizedPayload = JsonSerializer.Serialize(new
                {
                    IsSuccess = response,
                    SkippedCount = Math.Max(skippedCount, 0),
                    NotTranslatedCount = Math.Max(notTranslatedCount, 0),
                    title = "Translation Completed",
                    description = BuildTranslationDescription(TranslateAllDescription, skippedCount, notTranslatedCount)
                }),
                SaveDenormalizedPayloadAsAnObject = false,
                ConfigurationName = "translate-all",
                ContentAvailable = true,
                ResponseKey = "Translate All",
                ResponseValue = "Successfully translated all keys"
            };

            var blocksKey = _configuration[RootTenantIdKey];
            var rootTenantId = _configuration[RootTenantIdKey];
            var salt = _tenants.GetTenantByID(rootTenantId)?.TenantSalt;
            var actulalSecret = _cryptoService.Hash(rootTenantId, salt);

            var url = _configuration[_notificationServiceUrlKey];
            var headers = new Dictionary<string, string>
            {
                { _blocksKeyHeader, blocksKey },
                { _secretHeader, actulalSecret}
            };

            var (result1, _) = await _httpHelperServices.MakeHttpPostRequest<NotificationResponse>(
                 requestData, url, headers);

            return result1 != null && result1.isSuccess;
        }

        public async Task<bool> NotifyTranslateBlocksLanguageKeyEvent(bool response, string? messageCoRelationId, int skippedCount, int notTranslatedCount)
        {
            var requestData = new
            {
                ConnectionId = messageCoRelationId,
                Roles = new List<string> { },
                UserIds = new List<string> { BlocksContext.GetContext()?.UserId ?? "" },
                DenormalizedPayload = JsonSerializer.Serialize(new
                {
                    IsSuccess = response,
                    SkippedCount = Math.Max(skippedCount, 0),
                    NotTranslatedCount = Math.Max(notTranslatedCount, 0),
                    title = "Key Translation Completed",
                    description = BuildTranslationDescription(TranslateKeyDescription, skippedCount, notTranslatedCount)
                }),
                SaveDenormalizedPayloadAsAnObject = false,
                ConfigurationName = "translate-all",
                ContentAvailable = true,
                ResponseKey = "Translate Key",
                ResponseValue = "Successfully translated language key"
            };

            var blocksKey = _configuration[RootTenantIdKey];
            var rootTenantId = _configuration[RootTenantIdKey];
            var salt = _tenants.GetTenantByID(rootTenantId)?.TenantSalt;
            var actulalSecret = _cryptoService.Hash(rootTenantId, salt);

            var url = _configuration[_notificationServiceUrlKey];
            var headers = new Dictionary<string, string>
            {
                { _blocksKeyHeader, blocksKey },
                { _secretHeader, actulalSecret}
            };

            var (result1, _) = await _httpHelperServices.MakeHttpPostRequest<NotificationResponse>(
                 requestData, url, headers);

            return result1 != null && result1.isSuccess;
        }

        public async Task<bool> NotifyEnvironmentDataMigrationEvent(bool response, string? messageCoRelationId, string projectKey, string targetedProjectKey)
        {
            var requestData = new
            {
                ConnectionId = messageCoRelationId,
                Roles = new List<string> { },
                UserIds = new List<string> { BlocksContext.GetContext()?.UserId ?? "" },
                DenormalizedPayload = JsonSerializer.Serialize(new
                {
                    IsSuccess = response,
                    title = response ? "Language Migration Completed": "Language Migration Failed",
                    description = $"Language Migration {(response ? "completed successfully" : "failed")}",
                    projectKey = projectKey,
                    targetedProjectKey = targetedProjectKey
                }),
                SaveDenormalizedPayloadAsAnObject = false,
                ConfigurationName = "EnvironmentDataMigration",
                ContentAvailable = true,
                ResponseKey = "Language Migration",
                ResponseValue = response ? "Migration completed" : "Migration failed"
            };

            var blocksKey = _configuration[RootTenantIdKey];
            var rootTenantId = _configuration[RootTenantIdKey];
            var salt = _tenants.GetTenantByID(rootTenantId)?.TenantSalt;
            var actulalSecret = _cryptoService.Hash(rootTenantId, salt);

            var url = _configuration[_notificationServiceUrlKey];
            var headers = new Dictionary<string, string>
            {
                { _blocksKeyHeader, blocksKey },
                { _secretHeader, actulalSecret}
            };

            var (result1, _) = await _httpHelperServices.MakeHttpPostRequest<NotificationResponse>(
                 requestData, url, headers);

            return result1 != null && result1.isSuccess;
        }

        public async Task<bool> NotifyExtensionEvent(bool response, string projectKey) {
            var requestData = new
            {
                ConnectionId = "",
                Roles = new List<string> { },
                UserIds = new List<string> { BlocksContext.GetContext()?.UserId ?? "" },
                DenormalizedPayload = JsonSerializer.Serialize(new
                {
                    IsSuccess = response,
                    title = response ? "Keys Published" : "Key Publish Failed",
                    description = response ? "Language keys have been published successfully" : "Failed to publish language keys",
                    projectKey = projectKey
                }),
                SaveDenormalizedPayloadAsAnObject = false,
                ConfigurationName = "ExtensionGoLiveEvent",
                ContentAvailable = true,
                ResponseKey = "Extension Sync",
                ResponseValue = response ? "Extension sync completed" : "Extension sync failed"
            };

            var blocksKey = _configuration[RootTenantIdKey];
            var rootTenantId = _configuration[RootTenantIdKey];
            var salt = _tenants.GetTenantByID(rootTenantId)?.TenantSalt;
            var actulalSecret = _cryptoService.Hash(rootTenantId, salt);

            var url = _configuration[_notificationServiceUrlKey];
            var headers = new Dictionary<string, string>
            {
                { _blocksKeyHeader, blocksKey },
                { _secretHeader, actulalSecret}
            };

            var (result1, _) = await _httpHelperServices.MakeHttpPostRequest<NotificationResponse>(
                 requestData, url, headers);

            return result1 != null && result1.isSuccess;
        }
    }
}
