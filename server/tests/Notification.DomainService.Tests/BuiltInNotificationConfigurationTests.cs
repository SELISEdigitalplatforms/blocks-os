using System.Linq.Expressions;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
using Blocks.Genesis.Entities.Os;
using Blocks.DataAccess;
using DomainService.Notification;
using DomainService.Shared;
using FluentAssertions;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using Moq;
using NotifierConfigurationRepository = DomainService.Configuration.Services.IConfigurationRepository;
using NotifierConfigurationService = DomainService.Configuration.Services.ConfigurationService;
using NotifierDeleteRequest = DomainService.Configuration.DeleteConfigurationRequest;
using NotifierSaveRequest = DomainService.Configuration.SaveConfigurationRequest;

namespace Notification.DomainService.Tests
{
    internal static class BuiltInFixtures
    {
        public const string RootTenantId = "root-tenant";
        public const string ProjectTenantId = "project-tenant";

        public static Mock<ITenants> Tenants()
        {
            var tenants = new Mock<ITenants>();
            tenants.Setup(t => t.GetTenantByID(RootTenantId)).Returns(Tenant(RootTenantId, isRoot: true));
            tenants.Setup(t => t.GetTenantByID(ProjectTenantId)).Returns(Tenant(ProjectTenantId, isRoot: false));
            return tenants;
        }

        private static Tenant Tenant(string id, bool isRoot) => new()
        {
            TenantId = id,
            IsRootTenant = isRoot,
            DbConnectionString = "unused",
            JwtTokenParameters = new JwtTokenParameters
            {
                PublicCertificatePassword = string.Empty,
                PrivateCertificatePassword = string.Empty,
                IssueDate = DateTime.UtcNow,
            },
        };

        public static NotificationConfiguration BuiltIn(NotificationKind kind, bool isDisabled = false, string name = "data-import-failed") => new()
        {
            ItemId = "item-" + name,
            Name = name,
            ChannelToNotify = NotifierTypes.SignalR,
            NotificationType = NotificationReceiverTypes.UserSpecificReceiverType,
            NotifyMethod = "ReceiveNotification",
            EnablePersistence = true,
            IsBuiltIn = true,
            IsDisabled = isDisabled,
            Kind = kind,
            Importance = NotificationImportance.High,
            Description = "Tells the user an import failed.",
            SourceService = "blocks-data",
            ConsumerAppRecommendation = "Show a toast.",
            ConsumerAppNote = "Subscribe to the method.",
            CreatedDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            CreatedBy = "seed",
        };

        public static NotificationConfiguration Custom(bool isDisabled = false, string name = "my-app-event") => new()
        {
            ItemId = "item-" + name,
            Name = name,
            ChannelToNotify = NotifierTypes.SignalR,
            NotificationType = NotificationReceiverTypes.UserSpecificReceiverType,
            NotifyMethod = "ReceiveNotification",
            EnablePersistence = true,
            IsDisabled = isDisabled,
        };
    }

    /// <summary>The shared save/delete rules, without any service around them.</summary>
    public class NotificationConfigurationWriteRulesTests : IDisposable
    {
        public void Dispose()
        {
            TestBlocksContext.Clear();
            GC.SuppressFinalize(this);
        }

        private static NotificationConfigurationWrite Write(NotificationConfiguration from, bool? isBuiltIn = null, bool? isDisabled = null,
            string? notifyMethod = null, NotificationKind? kind = null) => new()
        {
            Name = from.Name,
            ChannelToNotify = from.ChannelToNotify,
            NotificationType = from.NotificationType,
            NotifyMethod = notifyMethod ?? from.NotifyMethod,
            EnablePersistence = from.EnablePersistence,
            IsBuiltIn = isBuiltIn,
            IsDisabled = isDisabled,
            Kind = kind,
        };

        [Fact]
        public void IsCallerRootTenant_IsFalseWithoutAContext()
        {
            TestBlocksContext.Clear();
            NotificationConfigurationWriteRules.IsCallerRootTenant(BuiltInFixtures.Tenants().Object).Should().BeFalse();
        }

        [Fact]
        public void IsCallerRootTenant_IsFalseForAnUnknownTenant()
        {
            TestBlocksContext.Set("tenant-nobody-knows");
            NotificationConfigurationWriteRules.IsCallerRootTenant(BuiltInFixtures.Tenants().Object).Should().BeFalse();
        }

        [Fact]
        public void IsCallerRootTenant_IsTrueOnlyForTheRootTenant()
        {
            var tenants = BuiltInFixtures.Tenants().Object;
            TestBlocksContext.Set(BuiltInFixtures.RootTenantId);
            NotificationConfigurationWriteRules.IsCallerRootTenant(tenants).Should().BeTrue();
            TestBlocksContext.Set(BuiltInFixtures.ProjectTenantId);
            NotificationConfigurationWriteRules.IsCallerRootTenant(tenants).Should().BeFalse();
        }

        [Fact]
        public void Refusal_LeavesTheTargetUnchanged()
        {
            var stored = BuiltInFixtures.BuiltIn(NotificationKind.Alert);
            var before = stored.ToBsonDocument();

            var refusal = NotificationConfigurationWriteRules.Apply(stored, false, Write(stored, notifyMethod: "Other", isDisabled: true), callerIsRoot: false);

            refusal.Should().NotBeNull();
            stored.ToBsonDocument().Should().BeEquivalentTo(before);
        }

        [Fact]
        public void RootMayConvertABuiltInToCustom()
        {
            var stored = BuiltInFixtures.BuiltIn(NotificationKind.Job);

            NotificationConfigurationWriteRules.Apply(stored, false, Write(stored, isBuiltIn: false), callerIsRoot: true).Should().BeNull();
            stored.IsBuiltIn.Should().BeFalse();
        }

        [Fact]
        public void DisablingWhenTheRootAlsoChangesKindToJob_IsRefused()
        {
            var stored = BuiltInFixtures.BuiltIn(NotificationKind.Alert);

            NotificationConfigurationWriteRules.Apply(stored, false, Write(stored, isDisabled: true, kind: NotificationKind.Job), callerIsRoot: true)
                .Should().Be((nameof(NotificationConfiguration.IsDisabled), NotificationConfigurationWriteRules.CannotBeDisabled));
        }

        [Fact]
        public void EnablingAJobBuiltIn_IsAllowedForEveryTenant()
        {
            var stored = BuiltInFixtures.BuiltIn(NotificationKind.Job, isDisabled: true);

            NotificationConfigurationWriteRules.Apply(stored, false, Write(stored, isDisabled: false), callerIsRoot: false).Should().BeNull();
            stored.IsDisabled.Should().BeFalse();
        }

        [Fact]
        public void CheckDelete_UnknownIdPassesThrough() =>
            NotificationConfigurationWriteRules.CheckDelete(null, callerIsRoot: false).Should().BeNull();
    }

    /// <summary>The Notification-side configuration service applies the same rules (one shared rule class).</summary>
    public class NotifierConfigurationBuiltInRulesTests : IDisposable
    {
        private readonly Mock<NotifierConfigurationRepository> _repository = new();
        private readonly NotifierConfigurationService _sut;

        public NotifierConfigurationBuiltInRulesTests()
        {
            var validator = new Mock<IValidator<NotifierSaveRequest>>();
            validator.Setup(v => v.ValidateAsync(It.IsAny<NotifierSaveRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(new ValidationResult());
            _repository.Setup(r => r.DeleteConfigurationAsync(It.IsAny<NotifierDeleteRequest>())).ReturnsAsync(new BaseResponse { IsSuccess = true });
            _sut = new NotifierConfigurationService(_repository.Object, validator.Object, BuiltInFixtures.Tenants().Object);
        }

        public void Dispose()
        {
            TestBlocksContext.Clear();
            GC.SuppressFinalize(this);
        }

        private void Stored(NotificationConfiguration configuration)
        {
            _repository.Setup(r => r.GetByNameAsync(configuration.Name)).ReturnsAsync(configuration);
            _repository.Setup(r => r.GetByIdAsync(configuration.ItemId)).ReturnsAsync(configuration);
        }

        private static NotifierSaveRequest Request(NotificationConfiguration stored, string? notifyMethod = null, bool? isDisabled = null) => new()
        {
            Name = stored.Name,
            ChannelToNotify = stored.ChannelToNotify,
            NotificationType = stored.NotificationType,
            NotifyMethod = notifyMethod ?? stored.NotifyMethod,
            EnablePersistence = stored.EnablePersistence,
            IsUpdateRequest = true,
            IsDisabled = isDisabled,
        };

        [Fact]
        public async Task ProjectChangesABuiltInField_IsRefused()
        {
            TestBlocksContext.Set(BuiltInFixtures.ProjectTenantId);
            var stored = BuiltInFixtures.BuiltIn(NotificationKind.Alert);
            Stored(stored);

            var response = await _sut.SaveConfigurationAsync(Request(stored, notifyMethod: "Other"));

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey("NotifyMethod").WhoseValue.Should().Be(NotificationConfigurationWriteRules.BuiltInIsReadOnly);
            _repository.Verify(r => r.SaveAsync(It.IsAny<NotificationConfiguration>()), Times.Never);
        }

        [Fact]
        public async Task ProjectDisablesABuiltInAlert_IsSaved()
        {
            TestBlocksContext.Set(BuiltInFixtures.ProjectTenantId);
            var stored = BuiltInFixtures.BuiltIn(NotificationKind.Alert);
            Stored(stored);

            (await _sut.SaveConfigurationAsync(Request(stored, isDisabled: true))).IsSuccess.Should().BeTrue();
            _repository.Verify(r => r.SaveAsync(It.Is<NotificationConfiguration>(c => c.IsDisabled && c.IsBuiltIn)), Times.Once);
        }

        [Fact]
        public async Task ProjectDisablesABuiltInProgress_IsRefused()
        {
            TestBlocksContext.Set(BuiltInFixtures.ProjectTenantId);
            var stored = BuiltInFixtures.BuiltIn(NotificationKind.Progress);
            Stored(stored);

            var response = await _sut.SaveConfigurationAsync(Request(stored, isDisabled: true));

            response.Errors.Should().ContainKey("IsDisabled").WhoseValue.Should().Be(NotificationConfigurationWriteRules.CannotBeDisabled);
        }

        [Fact]
        public async Task ProjectDeletesABuiltIn_IsRefused_RootIsAllowed()
        {
            var stored = BuiltInFixtures.BuiltIn(NotificationKind.Alert);
            Stored(stored);

            TestBlocksContext.Set(BuiltInFixtures.ProjectTenantId);
            (await _sut.DeleteAsync(new NotifierDeleteRequest { ItemId = stored.ItemId })).IsSuccess.Should().BeFalse();
            _repository.Verify(r => r.DeleteConfigurationAsync(It.IsAny<NotifierDeleteRequest>()), Times.Never);

            TestBlocksContext.Set(BuiltInFixtures.RootTenantId);
            (await _sut.DeleteAsync(new NotifierDeleteRequest { ItemId = stored.ItemId })).IsSuccess.Should().BeTrue();
            _repository.Verify(r => r.DeleteConfigurationAsync(It.IsAny<NotifierDeleteRequest>()), Times.Once);
        }
    }
}
