using Blocks.Genesis;
using Identifier.DomainService.Dtos;
using Identifier.DomainService.Migration;
using Identifier.DomainService.Migration.Services;
using Identifier.DomainService.People;
using Identifier.DomainService.Shared;
using FluentAssertions;
using FluentValidation;
using FluentValidation.Results;
using Identifier.DomainService.Shared.Dtos;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using System.Text.Json;
using Blocks.TestSupport;
using Blocks.Genesis.Entities.Os;
using Blocks.Genesis.Entities.Iam;

namespace Identifier.DomainService.Tests.Services
{
    public class MigrationServiceTests : IDisposable
    {
        private readonly Mock<ICacheClient> _cacheClient = new();
        private readonly MailPreCheckDb _mailDb = new();
        private readonly Mock<IMessageClient> _messageClient = new();
        private readonly Mock<IValidator<MigrationRequest>> _validator = new();
        private readonly Mock<IMigrationRepository> _migrationRepository = new();
        private readonly Mock<IConfiguration> _configuration = new();
        private readonly Mock<ITenants> _tenants = new();
        private readonly Mock<ICryptoService> _cryptoService = new();
        private readonly Mock<IHttpService> _httpService = new();
        private readonly Mock<ILogger<MigrationService>> _logger = new();

        public MigrationServiceTests()
        {
            TestBlocksContext.Set();
            _validator.Setup(v => v.ValidateAsync(It.IsAny<MigrationRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ValidationResult());
            _configuration.Setup(c => c["RootTenantId"]).Returns("root-tenant");
            _configuration.Setup(c => c["NotificationServiceUrl"]).Returns("https://notify.test/send");
            _cryptoService.Setup(c => c.Hash(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>())).Returns("hashed");
        }

        public void Dispose() => TestBlocksContext.Clear();

        private MigrationService CreateService() => new(
            _cacheClient.Object,
            _messageClient.Object,
            _mailDb.Object,
            _validator.Object,
            _migrationRepository.Object,
            _configuration.Object,
            _tenants.Object,
            _cryptoService.Object,
            _httpService.Object,
            _logger.Object, new Blocks.TestSupport.PassThroughBlocksDataAccess());

        private static MigrationRequest Request(params MigrationServiceNames[] services) => new()
        {
            ProjectKey = "SOURCE-1",
            TargetedProjectKey = "TARGET-1",
            TenantGroupId = "group-1",
            Services = [.. services.Select(s => new ServiceDetails { ServiceName = s, ShouldOverWriteExistingData = true })]
        };

        private static MigrationTracker Tracker() => new()
        {
            ItemId = "tracker-1",
            ProjectKey = "SOURCE-1",
            TargetedProjectKey = "TARGET-1",
            TenantGroupId = "group-1"
        };

        private void SetupNotificationPost(NotificationResponse? response)
        {
            _httpService.Setup(h => h.Post<NotificationResponse>(
                    It.IsAny<object>(), It.IsAny<string>(), It.IsAny<string>(),
                    It.IsAny<Dictionary<string, string>>(), It.IsAny<CancellationToken>(), It.IsAny<int?>()))
                .ReturnsAsync((response!, "raw"));
        }

        #region Migrate

        [Fact]
        public async Task Migrate_InvalidRequest_ReturnsValidationErrors()
        {
            _validator.Setup(v => v.ValidateAsync(It.IsAny<MigrationRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ValidationResult([new ValidationFailure("ProjectKey", "required")]));

            var result = await CreateService().Migrate(Request(MigrationServiceNames.IAM));

            result.IsSuccess.Should().BeFalse();
            result.Errors.Should().ContainKey("ProjectKey");
            _cacheClient.Verify(c => c.AddStringValueAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<long>()), Times.Never);
        }

        [Fact]
        public async Task Migrate_UserNotFound_ReturnsUserDetailsNotFound()
        {
           _migrationRepository.Setup(r => r.GetUserByIdAsync("user-123")).ReturnsAsync((User)null!);

            var result = await CreateService().Migrate(Request(MigrationServiceNames.IAM));

            result.IsSuccess.Should().BeFalse();
            result.Errors!["message"].Should().Be("user_details_not_found");
        }

        [Fact]
        public async Task Migrate_UserWithoutEmail_ReturnsUserDetailsNotFound()
        {
         _migrationRepository.Setup(r => r.GetUserByIdAsync("user-123")).ReturnsAsync(new User { ItemId = "user-123", Email = "" });

            var result = await CreateService().Migrate(Request(MigrationServiceNames.IAM));

            result.Errors!["message"].Should().Be("user_details_not_found");
        }

        [Fact]
        public async Task Migrate_ValidRequest_CachesOtpAndSendsMail()
        {
             _migrationRepository.Setup(r => r.GetUserByIdAsync("user-123"))
                .ReturnsAsync(new User { ItemId = "user-123", Email = "owner@example.com" });

            string? cachedPayload = null;
            _cacheClient.Setup(c => c.AddStringValueAsync(It.IsAny<string>(), It.IsAny<string>(), 600))
                .Callback<string, string, long>((_, value, _) => cachedPayload = value)
                .ReturnsAsync(true);

            var result = await CreateService().Migrate(Request(MigrationServiceNames.IAM));

            result.IsSuccess.Should().BeTrue();
            result.VerificationId.Should().NotBeNullOrWhiteSpace();
            cachedPayload.Should().NotBeNull();

            var cached = JsonSerializer.Deserialize<MigrationOtpData>(cachedPayload!);
            cached!.Code.Should().HaveLength(5);
            cached.Request.ProjectKey.Should().Be("SOURCE-1");

            _messageClient.Verify(m => m.SendToConsumerAsync(It.Is<ConsumerMessage<SendMail>>(
                s => s.ConsumerName == "blocks_email_listener" && s.Payload.Purpose == "MfaViaEmail" && s.Payload.To.Contains("owner@example.com"))), Times.Once);
        }

        private void UserWithEmail() =>
            _migrationRepository.Setup(r => r.GetUserByIdAsync("user-123"))
                .ReturnsAsync(new User { ItemId = "user-123", Email = "owner@example.com" });

        private void AssertNothingQueued() =>
            _messageClient.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<SendMail>>()), Times.Never);

        [Fact]
        public async Task Migrate_EnqueueThrows_ReturnsUnsuccessfulResponse()
        {
            UserWithEmail();
            _messageClient.Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<SendMail>>()))
                .ThrowsAsync(new InvalidOperationException("queue down"));

            var result = await CreateService().Migrate(Request(MigrationServiceNames.IAM));

            result.IsSuccess.Should().BeFalse();
            result.VerificationId.Should().NotBeNullOrWhiteSpace();
        }

        [Theory]
        [InlineData("sent")]
        [InlineData("template missing")]
        [InlineData("queue down")]
        public async Task Migrate_LogsTheVerificationIdAndNeverTheAddress(string outcome)
        {
            UserWithEmail();
            _mailDb.TemplateExists = outcome != "template missing";
            if (outcome == "queue down")
            {
                _messageClient.Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<SendMail>>()))
                    .ThrowsAsync(new InvalidOperationException("queue down"));
            }

            var result = await CreateService().Migrate(Request(MigrationServiceNames.IAM));

            var lines = _logger.Invocations.Where(i => i.Method.Name == "Log").Select(i => i.Arguments[2].ToString()!).ToList();
            lines.Should().Contain(l => l.Contains(result.VerificationId!));
            lines.Should().NotContain(l => l.Contains("owner@example.com"));
        }

        [Fact]
        public async Task Migrate_TemplateMissing_ReturnsUnsuccessfulAndQueuesNothing()
        {
            UserWithEmail();
            _mailDb.TemplateExists = false;

            var result = await CreateService().Migrate(Request(MigrationServiceNames.IAM));

            result.IsSuccess.Should().BeFalse();
            result.VerificationId.Should().NotBeNullOrWhiteSpace();
            AssertNothingQueued();
        }

        [Fact]
        public async Task Migrate_MailServerConfigMissing_ReturnsUnsuccessfulAndQueuesNothing()
        {
            UserWithEmail();
            _mailDb.ConfigExists = false;

            var result = await CreateService().Migrate(Request(MigrationServiceNames.IAM));

            result.IsSuccess.Should().BeFalse();
            AssertNothingQueued();
        }

        [Fact]
        public async Task Migrate_RecipientNotARegisteredUser_ReturnsUnsuccessfulAndQueuesNothing()
        {
            UserWithEmail();
            _mailDb.UserExists = false;

            var result = await CreateService().Migrate(Request(MigrationServiceNames.IAM));

            result.IsSuccess.Should().BeFalse();
            AssertNothingQueued();
        }

        [Fact]
        public async Task Migrate_TemplateNeedsAnUnsentPlaceholder_ReturnsUnsuccessfulAndQueuesNothing()
        {
            UserWithEmail();
            _mailDb.TemplateBody = "{{TwoFactorCode}} {{ExtraKey}}";

            var result = await CreateService().Migrate(Request(MigrationServiceNames.IAM));

            result.IsSuccess.Should().BeFalse();
            AssertNothingQueued();
        }

        [Fact]
        public async Task Migrate_NoTenantContext_ReturnsUnsuccessfulAndQueuesNothing()
        {
            UserWithEmail();
            TestBlocksContext.Set(tenantId: "");

            var result = await CreateService().Migrate(Request(MigrationServiceNames.IAM));

            result.IsSuccess.Should().BeFalse();
            AssertNothingQueued();
        }

        [Fact]
        public async Task Migrate_RepositoryThrows_Rethrows()
        {
            _migrationRepository.Setup(r => r.GetUserByIdAsync("user-123")).ThrowsAsync(new InvalidOperationException("boom"));

            var act = async () => await CreateService().Migrate(Request(MigrationServiceNames.IAM));

            await act.Should().ThrowAsync<InvalidOperationException>();
        }

        [Fact]
        public void GenerateSecureRandomNumber_ReturnsFiveDigitNumberInRange()
        {
            for (var i = 0; i < 50; i++)
            {
                var value = MigrationService.GenerateSecureRandomNumber();
                value.Should().HaveLength(5);
                int.Parse(value).Should().BeInRange(11111, 99999);
            }
        }

        #endregion

        #region VerifyAsync

        [Fact]
        public async Task VerifyAsync_UnknownVerificationId_ReturnsInvalidTwoFactorId()
        {
            _cacheClient.Setup(c => c.KeyExistsAsync("vid")).ReturnsAsync(false);

            var result = await CreateService().VerifyAsync(new MigrationVerifyOtpRequest { VerificationId = "vid" });

            result.IsValid.Should().BeFalse();
            result.Errors!["message"].Should().Be("invalid_two_factor_id");
        }

        [Fact]
        public async Task VerifyAsync_EmptyCachedValue_ReturnsInvalidTwoFactorId()
        {
            _cacheClient.Setup(c => c.KeyExistsAsync("vid")).ReturnsAsync(true);
            _cacheClient.Setup(c => c.GetStringValueAsync("vid")).ReturnsAsync(string.Empty);

            var result = await CreateService().VerifyAsync(new MigrationVerifyOtpRequest { VerificationId = "vid" });

            result.Errors!["message"].Should().Be("invalid_two_factor_id");
        }

        [Fact]
        public async Task VerifyAsync_NullDeserializedData_ReturnsInvalidTwoFactorId()
        {
            _cacheClient.Setup(c => c.KeyExistsAsync("vid")).ReturnsAsync(true);
            _cacheClient.Setup(c => c.GetStringValueAsync("vid")).ReturnsAsync("null");

            var result = await CreateService().VerifyAsync(new MigrationVerifyOtpRequest { VerificationId = "vid" });

            result.Errors!["message"].Should().Be("invalid_two_factor_id");
        }

        [Fact]
        public async Task VerifyAsync_WrongCode_ReturnsInvalidTwoFactorCode()
        {
            _cacheClient.Setup(c => c.KeyExistsAsync("vid")).ReturnsAsync(true);
            _cacheClient.Setup(c => c.GetStringValueAsync("vid"))
                .ReturnsAsync(JsonSerializer.Serialize(new MigrationOtpData
                {
                    Code = "11111",
                    Request = Request(MigrationServiceNames.IAM)
                }));

            var result = await CreateService().VerifyAsync(new MigrationVerifyOtpRequest
            {
                VerificationId = "vid",
                VerificationCode = "22222"
            });

            result.IsValid.Should().BeFalse();
            result.Errors!["message"].Should().Be("invalid_two_factor_code");
            _migrationRepository.Verify(r => r.CreateMigrationTrackerAsync(It.IsAny<MigrationTracker>()), Times.Never);
        }

        [Fact]
        public async Task VerifyAsync_CorrectCode_CreatesTrackerAndDispatchesQueuedServices()
        {
            _cacheClient.Setup(c => c.KeyExistsAsync("vid")).ReturnsAsync(true);
            _cacheClient.Setup(c => c.GetStringValueAsync("vid"))
                .ReturnsAsync(JsonSerializer.Serialize(new MigrationOtpData
                {
                    Code = "11111",
                    Request = Request(MigrationServiceNames.IAM, MigrationServiceNames.Language,
                        MigrationServiceNames.Email, MigrationServiceNames.DataGateway, MigrationServiceNames.MFA)
                }));

            MigrationTracker? tracker = null;
            _migrationRepository.Setup(r => r.CreateMigrationTrackerAsync(It.IsAny<MigrationTracker>()))
                .Callback<MigrationTracker>(t => tracker = t)
                .ReturnsAsync("tracker-1");
            SetupNotificationPost(new NotificationResponse { isSuccess = true });

            var result = await CreateService().VerifyAsync(new MigrationVerifyOtpRequest
            {
                VerificationId = "vid",
                VerificationCode = "11111"
            });

            result.IsSuccess.Should().BeTrue();
            result.IsValid.Should().BeTrue();
            _cacheClient.Verify(c => c.RemoveKeyAsync("vid"), Times.Once);

            tracker.Should().NotBeNull();
            tracker!.IAM!.QueueName.Should().Be(IdentifierConstants.IamQueue);
            tracker.LanguageService!.QueueName.Should().Be(IdentifierConstants.LanguageDataMigrationQueue);
            tracker.Email!.QueueName.Should().Be(IdentifierConstants.GenericMigrationQueue);
            tracker.DataGateway!.QueueName.Should().Be(IdentifierConstants.GenericMigrationQueue);
            tracker.MFA!.QueueName.Should().BeEmpty();

            // MFA has no queue, so only the four routable services get an event.
            _messageClient.Verify(m => m.SendToConsumerAsync(
                It.IsAny<ConsumerMessage<EnvironmentDataMigrationEvent>>()), Times.Exactly(4));
        }

        [Fact]
        public async Task VerifyAsync_CorrectCode_MapsEveryTrackedService()
        {
            _cacheClient.Setup(c => c.KeyExistsAsync("vid")).ReturnsAsync(true);
            _cacheClient.Setup(c => c.GetStringValueAsync("vid"))
                .ReturnsAsync(JsonSerializer.Serialize(new MigrationOtpData
                {
                    Code = "11111",
                    Request = Request(MigrationServiceNames.Authentication, MigrationServiceNames.CAPTCHA,
                        MigrationServiceNames.Notifications, MigrationServiceNames.Storage)
                }));

            MigrationTracker? tracker = null;
            _migrationRepository.Setup(r => r.CreateMigrationTrackerAsync(It.IsAny<MigrationTracker>()))
                .Callback<MigrationTracker>(t => tracker = t)
                .ReturnsAsync("tracker-1");
            SetupNotificationPost(new NotificationResponse { isSuccess = true });

            await CreateService().VerifyAsync(new MigrationVerifyOtpRequest
            {
                VerificationId = "vid",
                VerificationCode = "11111"
            });

            tracker!.Authentication.Should().NotBeNull();
            tracker.CAPTCHA.Should().NotBeNull();
            tracker.Notifications.Should().NotBeNull();
            tracker.Storage.Should().NotBeNull();
            tracker.CreatedBy.Should().Be("user-123");
            _messageClient.Verify(m => m.SendToConsumerAsync(
                It.IsAny<ConsumerMessage<EnvironmentDataMigrationEvent>>()), Times.Never);
        }

        #endregion

        #region Notifications

        [Fact]
        public async Task NotifyDataMigrationProgress_PostsWithBlocksHeaders()
        {
            _tenants.Setup(t => t.GetTenantByID("root-tenant")).Returns(new Tenant
            {
                TenantId = "root-tenant",
                TenantSalt = "salty",
                DbConnectionString = "mongodb://localhost",
                JwtTokenParameters = new JwtTokenParameters { PrivateCertificatePassword = "pw", IssueDate = DateTime.UtcNow }
            });
            Dictionary<string, string>? headers = null;
            _httpService.Setup(h => h.Post<NotificationResponse>(
                    It.IsAny<object>(), "https://notify.test/send", "application/json",
                    It.IsAny<Dictionary<string, string>>(), It.IsAny<CancellationToken>(), It.IsAny<int?>()))
                .Callback((object _, string _, string _, Dictionary<string, string>? h, CancellationToken _, int? _) => headers = h)
                .ReturnsAsync((new NotificationResponse { isSuccess = true }, "raw"));

            var result = await CreateService().NotifyDataMigrationProgress(true, "SOURCE-1", "TARGET-1");

            result.Should().BeTrue();
            headers.Should().NotBeNull();
            headers!["x-blocks-key"].Should().Be("root-tenant");
            headers["Secret"].Should().Be("hashed");
            _cryptoService.Verify(c => c.Hash("root-tenant", "salty", false), Times.Once);
        }

        [Fact]
        public async Task NotifyDataMigrationProgress_NullResponse_ReturnsFalse()
        {
            SetupNotificationPost(null);

            var result = await CreateService().NotifyDataMigrationProgress(false, "SOURCE-1", "TARGET-1");

            result.Should().BeFalse();
        }

        [Fact]
        public async Task NotifyEnvironmentDataMigration_ReturnsResponseFlag()
        {
            SetupNotificationPost(new NotificationResponse { isSuccess = true });

            var result = await CreateService().NotifyEnvironmentDataMigration(false, "SOURCE-1", "TARGET-1");

            result.Should().BeTrue();
        }

        [Fact]
        public async Task NotifyEnvironmentDataMigration_NullResponse_ReturnsFalse()
        {
            SetupNotificationPost(null);

            var result = await CreateService().NotifyEnvironmentDataMigration(true, "SOURCE-1", "TARGET-1");

            result.Should().BeFalse();
        }

        [Fact]
        public async Task NotifyServiceDataMigrationProgress_DelegatesToDataMigrationProgress()
        {
            SetupNotificationPost(new NotificationResponse { isSuccess = true });

            var result = await CreateService().NotifyServiceDataMigrationProgress(true, "SOURCE-1", "TARGET-1");

            result.Should().BeTrue();
            _httpService.Verify(h => h.Post<NotificationResponse>(
                It.IsAny<object>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<Dictionary<string, string>>(), It.IsAny<CancellationToken>(), It.IsAny<int?>()), Times.Once);
        }

        [Fact]
        public async Task NotifyDataMigrationEvent_DelegatesToEnvironmentDataMigration()
        {
            SetupNotificationPost(new NotificationResponse { isSuccess = false });

            var result = await CreateService().NotifyDataMigrationEvent(true, "SOURCE-1", "TARGET-1");

            result.Should().BeFalse();
        }

        [Fact]
        public async Task NotifyMigrationStarted_NullResponse_ReturnsFalse()
        {
            SetupNotificationPost(null);

            var result = await CreateService().NotifyMigrationStarted("SOURCE-1", "TARGET-1");

            result.Should().BeFalse();
        }

        #endregion

        #region AreAllServicesCompleted

        [Fact]
        public void AreAllServicesCompleted_NoTrackedServices_ReturnsFalse()
        {
            CreateService().AreAllServicesCompleted(Tracker()).Should().BeFalse();
        }

        [Fact]
        public void AreAllServicesCompleted_OneIncomplete_ReturnsFalse()
        {
            var tracker = Tracker();
            tracker.IAM = new ServiceMigrationStatus { IsCompleted = true };
            tracker.Email = new ServiceMigrationStatus { IsCompleted = false };

            CreateService().AreAllServicesCompleted(tracker).Should().BeFalse();
        }

        [Fact]
        public void AreAllServicesCompleted_AllComplete_ReturnsTrue()
        {
            var tracker = Tracker();
            tracker.IAM = new ServiceMigrationStatus { IsCompleted = true };
            tracker.LanguageService = new ServiceMigrationStatus { IsCompleted = true };

            CreateService().AreAllServicesCompleted(tracker).Should().BeTrue();
        }

        #endregion

        #region MigrateEnvironmentDataAsync

        [Fact]
        public async Task MigrateEnvironmentDataAsync_TrackerNotFound_DoesNothing()
        {
            _migrationRepository.Setup(r => r.GetMigrationTrackerAsync("tracker-1")).ReturnsAsync((MigrationTracker)null!);

            await CreateService().MigrateEnvironmentDataAsync("SOURCE-1", "TARGET-1", true, "tracker-1");

            _migrationRepository.Verify(r => r.MigrateCollectionAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>()), Times.Never);
        }

        [Fact]
        public async Task MigrateEnvironmentDataAsync_NoGenericQueueServices_DoesNothing()
        {
            var tracker = Tracker();
            tracker.IAM = new ServiceMigrationStatus { IsCompleted = false };
            tracker.DataGateway = new ServiceMigrationStatus { IsCompleted = true };
            _migrationRepository.Setup(r => r.GetMigrationTrackerAsync("tracker-1")).ReturnsAsync(tracker);

            await CreateService().MigrateEnvironmentDataAsync("SOURCE-1", "TARGET-1", true, "tracker-1");

            _migrationRepository.Verify(r => r.MigrateCollectionAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>()), Times.Never);
        }

        [Fact]
        public async Task MigrateEnvironmentDataAsync_IncompleteGenericServices_MigratesEachCollection()
        {
            var tracker = Tracker();
            tracker.DataGateway = new ServiceMigrationStatus { IsCompleted = false };
            tracker.Email = new ServiceMigrationStatus { IsCompleted = false };
            _migrationRepository.Setup(r => r.GetMigrationTrackerAsync("tracker-1")).ReturnsAsync(tracker);
            _migrationRepository.Setup(r => r.MigrateCollectionAsync(
                    "SOURCE-1", "TARGET-1", It.IsAny<string>(), true))
                .ReturnsAsync((10, 10));

            await CreateService().MigrateEnvironmentDataAsync("SOURCE-1", "TARGET-1", true, "tracker-1");

            // DataGateway needs three collections, Email one.
            _migrationRepository.Verify(r => r.MigrateCollectionAsync(
                "SOURCE-1", "TARGET-1", It.IsAny<string>(), true), Times.Exactly(4));
            _messageClient.Verify(m => m.SendToConsumerAsync(
                It.Is<ConsumerMessage<MigrationCompletionEvent>>(c => c.Payload.IsSuccess)), Times.Exactly(2));
        }

        [Fact]
        public async Task MigrateEnvironmentDataAsync_CollectionMigrationFails_SendsFailureCompletionEvent()
        {
            var tracker = Tracker();
            tracker.Email = new ServiceMigrationStatus { IsCompleted = false };
            _migrationRepository.Setup(r => r.GetMigrationTrackerAsync("tracker-1")).ReturnsAsync(tracker);
            _migrationRepository.Setup(r => r.MigrateCollectionAsync(
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>()))
                .ThrowsAsync(new InvalidOperationException("copy failed"));

            await CreateService().MigrateEnvironmentDataAsync("SOURCE-1", "TARGET-1", false, "tracker-1");

            // One failure event from the inner handler, one from the outer catch.
            _messageClient.Verify(m => m.SendToConsumerAsync(
                It.Is<ConsumerMessage<MigrationCompletionEvent>>(
                    c => !c.Payload.IsSuccess && c.Payload.ErrorMessage == "copy failed")), Times.Exactly(2));
        }

        #endregion

        #region DataCleanupAsync

        [Fact]
        public async Task DataCleanupAsync_NullRequest_ReturnsFalse()
        {
            var result = await CreateService().DataCleanupAsync(null!);

            result.Should().BeFalse();
        }

        [Fact]
        public async Task DataCleanupAsync_BlankProjectKey_ReturnsFalse()
        {
            var result = await CreateService().DataCleanupAsync(new DataCleanupRequest { ProjectKey = "  " });

            result.Should().BeFalse();
            _migrationRepository.Verify(r => r.CleanupCollectionAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task DataCleanupAsync_ValidRequest_CleansAndMigratesLocalizationCollections()
        {
            _migrationRepository.Setup(r => r.CleanupCollectionAsync("TARGET-1", It.IsAny<string>())).ReturnsAsync(true);
            _migrationRepository.Setup(r => r.MigrateDocumentsAsync("TARGET-1", It.IsAny<string>())).ReturnsAsync(true);

            var result = await CreateService().DataCleanupAsync(new DataCleanupRequest { ProjectKey = "TARGET-1" });

            result.Should().BeTrue();
            _migrationRepository.Verify(r => r.CleanupCollectionAsync("TARGET-1", It.IsAny<string>()), Times.Exactly(4));
            _migrationRepository.Verify(r => r.MigrateDocumentsAsync("TARGET-1", It.IsAny<string>()), Times.Exactly(4));
        }

        [Fact]
        public async Task DataCleanupAsync_RepositoryThrows_ReturnsFalse()
        {
            _migrationRepository.Setup(r => r.CleanupCollectionAsync(It.IsAny<string>(), It.IsAny<string>()))
                .ThrowsAsync(new InvalidOperationException("cleanup failed"));

            var result = await CreateService().DataCleanupAsync(new DataCleanupRequest { ProjectKey = "TARGET-1" });

            result.Should().BeFalse();
        }

        #endregion

        #region Member access (SPEC36 §6.7)

        private readonly Mock<IMemberAccess> _memberAccess = new();

        private MigrationService CreateService(MemberAccessMode mode) => new(
            _cacheClient.Object,
            _messageClient.Object,
            _mailDb.Object,
            _validator.Object,
            _migrationRepository.Object,
            _configuration.Object,
            _tenants.Object,
            _cryptoService.Object,
            _httpService.Object,
            _logger.Object, new Blocks.TestSupport.PassThroughBlocksDataAccess(),
            _memberAccess.Object,
            new MemberAccessSettings(mode, "test"));

        private void Holds(string tenantId, MemberAccess access) =>
            _memberAccess.Setup(m => m.GetAsync(tenantId, "user-123", true, It.IsAny<CancellationToken>())).ReturnsAsync(access);

        private static MemberAccess Full() => new(isMember: true, isOwner: false, ["*"]);

        private static MemberAccess Limited() => new(isMember: true, isOwner: false, ["secrets::view", "environments::migrate"]);

        private void ValidUser()
        {
            _migrationRepository.Setup(r => r.GetUserByIdAsync("user-123"))
                .ReturnsAsync(new User { ItemId = "user-123", Email = "owner@example.com" });
            _cacheClient.Setup(c => c.AddStringValueAsync(It.IsAny<string>(), It.IsAny<string>(), 600)).ReturnsAsync(true);
        }

        private void CachedCode(string code = "11111")
        {
            _cacheClient.Setup(c => c.KeyExistsAsync("vid")).ReturnsAsync(true);
            _cacheClient.Setup(c => c.GetStringValueAsync("vid"))
                .ReturnsAsync(JsonSerializer.Serialize(new MigrationOtpData { Code = code, Request = Request(MigrationServiceNames.IAM), IssuedToUserId = "user-123" }));
            _migrationRepository.Setup(r => r.CreateMigrationTrackerAsync(It.IsAny<MigrationTracker>())).ReturnsAsync("tracker-1");
            SetupNotificationPost(new NotificationResponse { isSuccess = true });
        }

        [Theory]
        [InlineData("SOURCE-1")]
        [InlineData("TARGET-1")]
        public async Task Migrate_WithoutFullAccessInOneEnvironment_IsRefusedInEnforce_AndSendsNoCode_C12(string limitedIn)
        {
            // Example 8: both directions.
            ValidUser();
            Holds("SOURCE-1", limitedIn == "SOURCE-1" ? Limited() : Full());
            Holds("TARGET-1", limitedIn == "TARGET-1" ? Limited() : Full());

            var result = await CreateService(MemberAccessMode.Enforce).Migrate(Request(MigrationServiceNames.IAM));

            result.IsSuccess.Should().BeFalse();
            result.Errors!["message"].Should().Be("migration_needs_full_access");
            _cacheClient.Verify(c => c.AddStringValueAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<long>()), Times.Never);
            _messageClient.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<SendMail>>()), Times.Never);
        }

        [Fact]
        public async Task Migrate_WithFullAccessInBoth_RunsAsToday_AndAsksFresh_H12()
        {
            ValidUser();
            Holds("SOURCE-1", Full());
            Holds("TARGET-1", new MemberAccess(isMember: true, isOwner: true, null));

            var result = await CreateService(MemberAccessMode.Enforce).Migrate(Request(MigrationServiceNames.IAM));

            result.IsSuccess.Should().BeTrue();
            result.VerificationId.Should().NotBeNullOrWhiteSpace();
            _memberAccess.Verify(m => m.GetAsync("SOURCE-1", "user-123", true, It.IsAny<CancellationToken>()), Times.Once);
            _memberAccess.Verify(m => m.GetAsync("TARGET-1", "user-123", true, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task Migrate_InAudit_LetsTheCallThrough_AndLogsAWarning_H14()
        {
            ValidUser();
            Holds("SOURCE-1", Limited());
            Holds("TARGET-1", Full());

            var result = await CreateService(MemberAccessMode.Audit).Migrate(Request(MigrationServiceNames.IAM));

            result.IsSuccess.Should().BeTrue();
            _logger.Verify(l => l.Log(LogLevel.Warning, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
        }

        [Fact]
        public async Task Migrate_WhenTheCheckIsOff_ReadsNothing()
        {
            ValidUser();

            var result = await CreateService(MemberAccessMode.Off).Migrate(Request(MigrationServiceNames.IAM));

            result.IsSuccess.Should().BeTrue();
            _memberAccess.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task Migrate_WhenTheAccessCannotBeRead_IsRefusedInEnforce_AndPassesInAudit()
        {
            ValidUser();
            _memberAccess.Setup(m => m.GetAsync(It.IsAny<string>(), It.IsAny<string>(), true, It.IsAny<CancellationToken>()))
                .ThrowsAsync(new TimeoutException());

            (await CreateService(MemberAccessMode.Enforce).Migrate(Request(MigrationServiceNames.IAM)))
                .Errors!["message"].Should().Be("migration_needs_full_access");
            (await CreateService(MemberAccessMode.Audit).Migrate(Request(MigrationServiceNames.IAM)))
                .IsSuccess.Should().BeTrue();
        }

        [Fact]
        public async Task Verify_AfterLosingFullAccess_IsRefusedInEnforce_AndStartsNoMigration_C13()
        {
            // Example 9: the correct code, but the access changed while it was on its way.
            CachedCode();
            Holds("SOURCE-1", Full());
            Holds("TARGET-1", Limited());

            var result = await CreateService(MemberAccessMode.Enforce).VerifyAsync(new MigrationVerifyOtpRequest { VerificationId = "vid", VerificationCode = "11111" });

            result.IsSuccess.Should().BeFalse();
            result.IsValid.Should().BeFalse();
            result.Errors!["message"].Should().Be("migration_needs_full_access");
            _migrationRepository.Verify(r => r.CreateMigrationTrackerAsync(It.IsAny<MigrationTracker>()), Times.Never);
            _messageClient.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<EnvironmentDataMigrationEvent>>()), Times.Never);
        }

        [Fact]
        public async Task Verify_WithFullAccessInBoth_StartsTheMigration_H12()
        {
            CachedCode();
            Holds("SOURCE-1", Full());
            Holds("TARGET-1", Full());

            var result = await CreateService(MemberAccessMode.Enforce).VerifyAsync(new MigrationVerifyOtpRequest { VerificationId = "vid", VerificationCode = "11111" });

            result.IsSuccess.Should().BeTrue();
            _migrationRepository.Verify(r => r.CreateMigrationTrackerAsync(It.IsAny<MigrationTracker>()), Times.Once);
        }

        [Fact]
        public async Task Verify_ChecksTheCaller_BeforeTheAccess()
        {
            CachedCode();
            _cacheClient.Setup(c => c.GetStringValueAsync("vid"))
                .ReturnsAsync(JsonSerializer.Serialize(new MigrationOtpData { Code = "11111", Request = Request(MigrationServiceNames.IAM), IssuedToUserId = "someone-else" }));

            var result = await CreateService(MemberAccessMode.Enforce).VerifyAsync(new MigrationVerifyOtpRequest { VerificationId = "vid", VerificationCode = "11111" });

            result.Errors!["message"].Should().Be("invalid_two_factor_id");
            _memberAccess.VerifyNoOtherCalls();
        }

        #endregion

    }
}
