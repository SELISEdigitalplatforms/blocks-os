using Blocks.Genesis;
using Identifier.DomainService.Dtos;
using Identifier.DomainService.Migration.Services;
using Identifier.DomainService.Shared;
using FluentValidation;
using Identifier.DomainService.Shared.Dtos;
using Identifier.DomainService.Shared.Utilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json;
using Blocks.Genesis.Entities.Os;
using Blocks.DataAccess;
using Blocks.DataTransfer.Migration;

namespace Identifier.DomainService.Migration
{
    public class MigrationService : IMigrationService
    {
        private const string ErrorMessageKey = "message";
        private const string InvalidTwoFactorIdError = "invalid_two_factor_id";
        private const string RootTenantIdConfigKey = "RootTenantId";
        private const string MigrationFailedText = "Migration failed";
        private const string NeedsFullAccessError = "migration_needs_full_access";

        private readonly ICacheClient _cacheClient;
        private readonly IMessageClient _messageClient;
        private readonly IDbContextProvider _dbContextProvider;
        private readonly IBlocksDataAccess _dataAccess;
        private readonly IValidator<MigrationRequest> _migrationRequestValidator;
        private readonly IMigrationRepository _migrationRepository;
        private readonly IConfiguration _configuration;
        private readonly ITenants _tenants;
        private readonly ICryptoService _cryptoService;
        private readonly IHttpService _httpService;
        private readonly ILogger<MigrationService> _logger;
        private readonly IServiceScopeFactory? _scopes;
        private readonly IMemberAccess? _memberAccess;

        [SuppressMessage("Major Code Smell", "S107:Methods should not have too many parameters", Justification = "DI constructor: each parameter is an injected dependency.")]
        public MigrationService(
            ICacheClient cacheClient,
            IMessageClient messageClient,
            IDbContextProvider dbContextProvider,
            IValidator<MigrationRequest> migrationRequestValidator,
            IMigrationRepository migrationRepository,
            IConfiguration configuration,
            ITenants tenants,
            ICryptoService cryptoService,
            IHttpService httpService,
            ILogger<MigrationService> logger,
            IBlocksDataAccess dataAccess,
            IServiceScopeFactory? scopes = null,
            IMemberAccess? memberAccess = null)
        {
            _scopes = scopes;
            _memberAccess = memberAccess;
            _dataAccess = dataAccess;
            _cacheClient = cacheClient;
            _messageClient = messageClient;
            _dbContextProvider = dbContextProvider;
            _migrationRequestValidator = migrationRequestValidator;
            _configuration = configuration;
            _migrationRepository = migrationRepository;
            _tenants = tenants;
            _cryptoService = cryptoService;
            _httpService = httpService;
            _logger = logger;
        }

        [SuppressMessage("Major Code Smell", "S2139:Exceptions should be either logged or rethrown but not both", Justification = "The global exception middleware logs this exception but not the ProjectKey/TargetedProjectKey logged here; wrapping is not possible because the middleware maps the exception type to the HTTP status and returns its message as the problem detail.")]
        public async Task<MigrationOtpGenerationResponse> Migrate(MigrationRequest request)
        {
            try
            {
                var validationResult = await _migrationRequestValidator.ValidateAsync(request);
                if (!validationResult.IsValid)
                {
                    var validationErrors = validationResult.Errors.ToDictionary(e => e.PropertyName, e => e.ErrorMessage);
                    _logger.LogWarning("Migration request validation failed. ProjectKey: {ProjectKey}, Errors: {@ValidationErrors}",
                        LogValue.Clean(request?.ProjectKey), validationErrors);
                    return new MigrationOtpGenerationResponse { IsSuccess = false, Errors = validationErrors };
                }
                _logger.LogDebug("Migration request validation succeeded for ProjectKey: {ProjectKey}", LogValue.Clean(request.ProjectKey));

                // Before a code is created: no code is sent to someone who could not finish the migration.
                if (!await HasFullAccessInBothAsync(request, nameof(Migrate)))
                {
                    return new MigrationOtpGenerationResponse { IsSuccess = false, Errors = new Dictionary<string, string> { { ErrorMessageKey, NeedsFullAccessError } } };
                }

                var bc = BlocksContext.GetContext();

                var userDetails = await _migrationRepository.GetUserByIdAsync(bc.UserId);

                if (userDetails == null || string.IsNullOrEmpty(userDetails.Email))
                {
                    _logger.LogWarning("User details not found or missing email during migration. ProjectKey: {ProjectKey}, UserId: {UserId}",
                        LogValue.Clean(request.ProjectKey), bc.UserId);
                    return new MigrationOtpGenerationResponse { IsSuccess = false, Errors = new Dictionary<string, string> { { ErrorMessageKey, "user_details_not_found" } } };
                }

                var code = GenerateSecureRandomNumber();
                var verificationId = Guid.NewGuid().ToString();

                // IssuedToUserId binds the code to whoever started the migration: Verify
                // asserts against it, so holding a verification id is not on its own enough
                // to finish somebody else's migration.
                var serializedData = JsonSerializer.Serialize(new
                {
                    Code = code,
                    Request = request,
                    IssuedToUserId = BlocksContext.GetContext()?.UserId ?? string.Empty
                });

                await _cacheClient.AddStringValueAsync(verificationId, serializedData, 600);
                _logger.LogInformation("Migration OTP cached successfully. VerificationId: {VerificationId}, ExpirySeconds: {ExpirySeconds}",
                    verificationId, 600);

                var result = await SendMfaCodeAsync(userDetails.Email, code, "en-US", verificationId);
                if (!result)
                {
                    _logger.LogError("Failed to send MFA OTP email. VerificationId: {VerificationId}", verificationId);
                }
                else
                {
                    _logger.LogInformation("Migration OTP email sent successfully. VerificationId: {VerificationId}",
                        verificationId);
                }

                return new MigrationOtpGenerationResponse { VerificationId = verificationId, IsSuccess = result };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error occurred during migration OTP generation. ProjectKey: {ProjectKey}, TargetedProjectKey: {TargetedProjectKey}",
                    LogValue.Clean(request?.ProjectKey), LogValue.Clean(request?.TargetedProjectKey));
                throw;
            }
        }
        public async Task<MigrationReviewResponse> ReviewAsync(MigrationRequest request, CancellationToken ct)
        {
            var validationResult = await _migrationRequestValidator.ValidateAsync(request, ct);
            if (!validationResult.IsValid)
            {
                return new MigrationReviewResponse { IsSuccess = false, Errors = validationResult.Errors.ToDictionary(e => e.PropertyName, e => e.ErrorMessage) };
            }

            if (!await HasFullAccessInBothAsync(request, nameof(ReviewAsync)))
            {
                return new MigrationReviewResponse { IsSuccess = false, Errors = new Dictionary<string, string> { { ErrorMessageKey, NeedsFullAccessError } } };
            }

            await using var scope = TransferScope();
            var reviews = await scope.ServiceProvider.GetRequiredService<ITransferMigrationService>()
                .ReviewAsync(request.ProjectKey, request.TargetedProjectKey, request.Areas, ct);
            return new MigrationReviewResponse { IsSuccess = true, Areas = reviews };
        }

        public async Task<IReadOnlyList<TransferMigrationRecord>> GetMigrationsAsync(string tenantGroupId, CancellationToken ct)
        {
            await using var scope = TransferScope();
            return await scope.ServiceProvider.GetRequiredService<ITransferMigrationService>().ListAsync(tenantGroupId, ct);
        }

        // This service is a singleton and the migration service is scoped: each call gets its own scope.
        private AsyncServiceScope TransferScope() =>
            (_scopes ?? throw new InvalidOperationException("Environment migration by feature is not registered in this host.")).CreateAsyncScope();

        public static string GenerateSecureRandomNumber()
        {
            using var rng = RandomNumberGenerator.Create();
            var bytes = new byte[2];
            rng.GetBytes(bytes);
            int number = BitConverter.ToUInt16(bytes, 0) % 88889 + 11111;
            return number.ToString();
        }

        // The logs name the mail by its verification id, never by the recipient's address.
        private async Task<bool> SendMfaCodeAsync(string email, string code, string language, string verificationId)
        {
            _logger.LogDebug("Preparing MFA email. VerificationId: {VerificationId}, Purpose: MfaViaEmail, Language: {Language}", verificationId, language ?? "en-US");

            var sendMailCommand = new SendMail
            {
                Cc = Array.Empty<string>(),
                Bcc = Array.Empty<string>(),
                BodyDataContext = new Dictionary<string, string>
                                {
                                   { "TwoFactorCode", code }
                                },

                Purpose = "MfaViaEmail",
                Language = language ?? "en-US",
                To = [email]
            };

            // Same checks the retired mail driver ran in the request; a failure queues nothing.
            var failedCheck = await MailPreCheck.FindFailureAsync(
                _dbContextProvider, _dataAccess, sendMailCommand.Purpose, sendMailCommand.Language, sendMailCommand.To, sendPhoneNumberAsEmail: false, sendMailCommand.BodyDataContext);
            if (failedCheck != null)
            {
                _logger.LogError("MailDriver failed to send MFA email. VerificationId: {VerificationId}, Purpose: {Purpose}, FailedCheck: {FailedCheck}", verificationId, sendMailCommand.Purpose, failedCheck);
                return false;
            }

            try
            {
                await _messageClient.SendToConsumerAsync(
                    new ConsumerMessage<SendMail>
                    {
                        ConsumerName = IdentifierConstants.MailQueue,
                        Payload = sendMailCommand
                    });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to queue MFA email. VerificationId: {VerificationId}, Purpose: {Purpose}", verificationId, sendMailCommand.Purpose);
                return false;
            }

            _logger.LogDebug("MFA email dispatched via MailDriver successfully. VerificationId: {VerificationId}", verificationId);

            return true;
        }

        public async Task<MigrationOtpVerificationResponse> VerifyAsync(MigrationVerifyOtpRequest request)
        {
            var isKeyExist = await _cacheClient.KeyExistsAsync(request.VerificationId);

            if (!isKeyExist)
            {
                return new MigrationOtpVerificationResponse { Errors = new Dictionary<string, string> { { ErrorMessageKey, InvalidTwoFactorIdError } }, IsSuccess = false, IsValid = false };
            }

            var keyValue = await _cacheClient.GetStringValueAsync(request.VerificationId);
            if (string.IsNullOrEmpty(keyValue))
            {
                return new MigrationOtpVerificationResponse { Errors = new Dictionary<string, string> { { ErrorMessageKey, InvalidTwoFactorIdError } }, IsSuccess = false, IsValid = false };
            }

            var data = JsonSerializer.Deserialize<MigrationOtpData>(keyValue);
            if (data == null)
            {
                return new MigrationOtpVerificationResponse { Errors = new Dictionary<string, string> { { ErrorMessageKey, InvalidTwoFactorIdError } }, IsSuccess = false, IsValid = false };
            }

            // The endpoint's ProjectPolicy attribute decides whether this person may migrate this project,
            // and this check decides whether the migration is theirs. Both must pass, not either.
            var callerId = BlocksContext.GetContext()?.UserId ?? string.Empty;
            if (!string.IsNullOrEmpty(data.IssuedToUserId) && data.IssuedToUserId != callerId)
            {
                return new MigrationOtpVerificationResponse { Errors = new Dictionary<string, string> { { ErrorMessageKey, InvalidTwoFactorIdError } }, IsSuccess = false, IsValid = false };
            }

            // Asked again, fresh: the access may have changed while the code was on its way.
            if (!await HasFullAccessInBothAsync(data.Request, nameof(VerifyAsync)))
            {
                return new MigrationOtpVerificationResponse { Errors = new Dictionary<string, string> { { ErrorMessageKey, NeedsFullAccessError } }, IsSuccess = false, IsValid = false };
            }

            if (data.Code == request.VerificationCode)
            {
                await _cacheClient.RemoveKeyAsync(request.VerificationId);
                // Each chosen feature runs as its own import/export, step by step, as this user.
                await using var scope = TransferScope();
                var migrationId = await scope.ServiceProvider.GetRequiredService<ITransferMigrationService>().StartAsync(
                    data.Request.TenantGroupId, data.Request.ProjectKey, data.Request.TargetedProjectKey, data.Request.Areas, CancellationToken.None);
                await NotifyMigrationStarted(data.Request.ProjectKey, data.Request.TargetedProjectKey);
                return new MigrationOtpVerificationResponse { IsSuccess = true, IsValid = true, MigrationId = migrationId };

            }

            return new MigrationOtpVerificationResponse { Errors = new Dictionary<string, string> { { ErrorMessageKey, "invalid_two_factor_code" } }, IsSuccess = false, IsValid = false };
        }

        /// <summary>The caller needs full access in both environments; refused also when the access cannot be read.</summary>
        private async Task<bool> HasFullAccessInBothAsync(MigrationRequest request, string step)
        {
            var userId = BlocksContext.GetContext()?.UserId ?? string.Empty;
            try
            {
                if (_memberAccess is not null && await TransferMigrationAccess.HasFullAccessAsync(
                        _memberAccess, userId, request.ProjectKey, request.TargetedProjectKey, CancellationToken.None))
                {
                    return true;
                }

                _logger.LogWarning("Migration {Step} refused: user {UserId} lacks full access in {Source} or {Target}",
                    step, userId, LogValue.Clean(request.ProjectKey), LogValue.Clean(request.TargetedProjectKey));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Migration {Step}: the member access of user {UserId} could not be read", step, userId);
            }

            return false;
        }

        public async Task<bool> NotifyDataMigrationProgress(bool response, string projectKey, string targetedProjectKey)
        {
            var requestData = new
            {
                ConnectionId = projectKey,
                Roles = new List<string> { },
                UserIds = new List<string> { BlocksContext.GetContext()?.UserId ?? "" },
                DenormalizedPayload = JsonSerializer.Serialize(new
                {
                    IsSuccess = response,
                    title = response ? "Migration Completed": MigrationFailedText,
                    projectKey = projectKey,
                    targetedProjectKey = targetedProjectKey
                }),
                SaveDenormalizedPayloadAsAnObject = false,
                ConfigurationName = "DataMigrationProgress",
                ContentAvailable = true,
                ResponseKey = "Environment Data Migration",
                ResponseValue = response ? "Migration completed" : MigrationFailedText
            };

            var blocksKey = _configuration[RootTenantIdConfigKey];
            var rootTenantId = _configuration[RootTenantIdConfigKey];
            var salt = _tenants.GetTenantByID(rootTenantId)?.TenantSalt;
            var actulalSecret = _cryptoService.Hash(rootTenantId, salt);

            var url = _configuration["NotificationServiceUrl"];
            var headers = new Dictionary<string, string>
            {
                { "x-blocks-key", blocksKey },
                { "Secret", actulalSecret}
            };

            var (data, _) = await _httpService.Post<NotificationResponse>(requestData, url, "application/json", headers);
            return data != null && data.isSuccess;
        }

        public async Task<bool> NotifyEnvironmentDataMigration(bool response, string projectKey, string targetedProjectKey)
        {
            var requestData = new
            {
                ConnectionId = projectKey,
                Roles = new List<string> { },
                UserIds = new List<string> { BlocksContext.GetContext()?.UserId ?? "" },
                DenormalizedPayload = JsonSerializer.Serialize(new
                {
                    IsSuccess = response,
                    title = response ? "Migration Completed" : MigrationFailedText,
                    description = $"Migration {(response ? "completed successfully" : "failed")}",
                    projectKey = projectKey,
                    targetedProjectKey = targetedProjectKey
                }),
                SaveDenormalizedPayloadAsAnObject = false,
                ConfigurationName = "EnvironmentDataMigration",
                ContentAvailable = true,
                ResponseKey = "Environment Data Migration",
                ResponseValue = response ? "Migration completed" : MigrationFailedText
            };

            var blocksKey = _configuration[RootTenantIdConfigKey];
            var rootTenantId = _configuration[RootTenantIdConfigKey];
            var salt = _tenants.GetTenantByID(rootTenantId)?.TenantSalt;
            var actulalSecret = _cryptoService.Hash(rootTenantId, salt);

            var url = _configuration["NotificationServiceUrl"];
            var headers = new Dictionary<string, string>
            {
                { "x-blocks-key", blocksKey },
                { "Secret", actulalSecret}
            };

            var (data, _) = await _httpService.Post<NotificationResponse>(requestData, url, "application/json", headers);
            return data != null && data.isSuccess;
        }

        public async Task<bool> NotifyServiceDataMigrationProgress(bool response, string projectKey, string targetedProjectKey)
        {
            return await NotifyDataMigrationProgress(response, projectKey, targetedProjectKey);
        }

        public async Task<bool> NotifyDataMigrationEvent(bool response, string projectKey, string targetedProjectKey)
        {
            return await NotifyEnvironmentDataMigration(response, projectKey, targetedProjectKey);
        }

        public async Task<bool> NotifyMigrationStarted(string projectKey, string targetedProjectKey)
        {
            var requestData = new
            {
                ConnectionId = projectKey,
                Roles = new List<string> { },
                UserIds = new List<string> { BlocksContext.GetContext()?.UserId ?? "" },
                DenormalizedPayload = JsonSerializer.Serialize(new
                {
                    IsSuccess = true,
                    title = "Migration Started",
                    description = "Environment data migration has been initiated successfully",
                    projectKey = projectKey,
                    targetedProjectKey = targetedProjectKey
                }),
                SaveDenormalizedPayloadAsAnObject = false,
                ConfigurationName = "EnvironmentDataMigration",
                ContentAvailable = true,
                ResponseKey = "Environment Data Migration",
                ResponseValue = "Migration started"
            };

            var blocksKey = _configuration[RootTenantIdConfigKey];
            var rootTenantId = _configuration[RootTenantIdConfigKey];
            var salt = _tenants.GetTenantByID(rootTenantId)?.TenantSalt;
            var actulalSecret = _cryptoService.Hash(rootTenantId, salt);

            var url = _configuration["NotificationServiceUrl"];
            var headers = new Dictionary<string, string>
            {
                { "x-blocks-key", blocksKey },
                { "Secret", actulalSecret}
            };

            var (data, _) = await _httpService.Post<NotificationResponse>(requestData, url, "application/json", headers);
            return data != null && data.isSuccess;
        }

        public bool AreAllServicesCompleted(MigrationTracker tracker)
        {
            var services = new List<ServiceMigrationStatus?>
            {
                tracker.Authentication,
                tracker.IAM,
                tracker.MFA,
                tracker.CAPTCHA,
                tracker.Email,
                tracker.DataGateway,
                tracker.Notifications,
                tracker.Storage,
                tracker.LanguageService
            };

            var activeServices = services.Where(s => s != null).ToList();
            return activeServices.Any() && activeServices.All(s => s!.IsCompleted);
        }

        public async Task<bool> DataCleanupAsync(DataCleanupRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.ProjectKey))
            {
                _logger.LogWarning("DataCleanupAsync called with invalid request");
                return false;
            }

            try
            {
                var collectionsToClean = new List<string>
                {
                    "UilmFiles",
                    "BlocksLanguageModules",
                    "BlocksLanguageKeys",
                    "BlocksLanguages"
                };

                var cleanupTasks = collectionsToClean.Select(async collection =>
                {
                    await _migrationRepository.CleanupCollectionAsync(request.ProjectKey, collection);
                    _logger.LogInformation("Cleaned up collection {Collection} in project {ProjectKey}", collection, request.ProjectKey);
                });

                await Task.WhenAll(cleanupTasks);

                var migrationTasks = collectionsToClean.Select(async collection =>
                {
                    await _migrationRepository.MigrateDocumentsAsync(request.ProjectKey, collection);
                    _logger.LogInformation("Migrated documents for collection {Collection} in project {ProjectKey}", collection, request.ProjectKey);
                });

                await Task.WhenAll(migrationTasks);

                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during data cleanup for project {ProjectKey}", request.ProjectKey);
                return false;
            }
        }
    }
}
