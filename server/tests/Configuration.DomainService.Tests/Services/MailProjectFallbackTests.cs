using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Blocks.Genesis.Entities.Os;
using Blocks.Secrets;
using Configuration.DomainService.Mail.Providers;
using Configuration.DomainService.Mail.RequestModel;
using Configuration.DomainService.Mail.Services;
using Configuration.DomainService.Mail.Template.Services;
using Configuration.DomainService.Mail.Validators;
using Configuration.DomainService.Organizations;
using Configuration.DomainService.Shared.Services;
using FluentAssertions;
using FluentValidation;
using Microsoft.Extensions.Logging;
using Moq;
using Blocks.TestSupport;

namespace Configuration.DomainService.Tests.Services
{
    /// <summary>
    /// blocks-os-net-react#225: the project default (IsProjectFallback), set through Mail/SetProjectFallback and
    /// Mail/Save, through the real validator and provider definitions with the repositories and secret store faked.
    /// </summary>
    public class MailProjectFallbackTests
    {
        private const string Inbound = "An inbound configuration can't be the project default";
        private const string NotDefaultOrganization = "Only a Default organization configuration can be the project default";
        private const string Platform = "The platform default can't be the project default";

        private readonly Mock<IConfigurationRepository> _repo = new();
        private readonly Mock<ISecretService> _secrets = new();
        private readonly Mock<IOrganizationReader> _organizations = new();
        private readonly Mock<IMailTemplateRepository> _templates = new();
        private readonly Mock<ILogger<MailConfigurationService>> _logger = new();
        private readonly List<MailServerConfiguration> _saved = new();

        public MailProjectFallbackTests()
        {
            _repo.Setup(r => r.GetMailConfigurationByNameAsync(It.IsAny<string>()))
                 .ReturnsAsync((MailServerConfiguration?)null);
            _repo.Setup(r => r.SaveMailConfigurationAsync(It.IsAny<MailServerConfiguration>()))
                 .Callback<MailServerConfiguration>(_saved.Add)
                 .Returns(Task.CompletedTask);
            _repo.Setup(r => r.ClearOtherOrganizationDefaultsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>()))
                 .Returns(Task.CompletedTask);
            _repo.Setup(r => r.ClearOtherProjectFallbacksAsync(It.IsAny<string>(), It.IsAny<DateTime>()))
                 .Returns(Task.CompletedTask);
            _repo.Setup(r => r.SetMailProjectFallbackAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<DateTime>(), It.IsAny<string>()))
                 .ReturnsAsync(true);
            _repo.Setup(r => r.UpdateMailSenderNameAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<string>()))
                 .Returns(Task.CompletedTask);
            _secrets.Setup(s => s.SetAsync(It.IsAny<SetSecretRequest>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync("secret-1");
            _secrets.Setup(s => s.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((string id, CancellationToken _) => new SecretResult { SecretId = id, Name = "mail-password", Status = SecretStatuses.Active });
            _secrets.Setup(s => s.GetValueAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync("password1");
            _organizations.Setup(o => o.ExistsEnabledAsync("acme", It.IsAny<CancellationToken>())).ReturnsAsync(true);
            _logger.Setup(l => l.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        }

        private MailConfigurationService Service()
        {
            IValidator<MailConfiguration> validator = new MailConfigurationValidator(_repo.Object);
            var registry = new MailConfigurationProviderRegistry(new IMailConfigurationProvider[]
            {
                new AmazonSesMailConfigurationProvider(_secrets.Object, Microsoft.Extensions.Logging.Abstractions.NullLogger<AmazonSesMailConfigurationProvider>.Instance),
                new ZohoMailConfigurationProvider(_secrets.Object, Microsoft.Extensions.Logging.Abstractions.NullLogger<ZohoMailConfigurationProvider>.Instance),
                new GmailMailConfigurationProvider(_secrets.Object, Microsoft.Extensions.Logging.Abstractions.NullLogger<GmailMailConfigurationProvider>.Instance),
                new Office365SmtpMailConfigurationProvider(_secrets.Object, Microsoft.Extensions.Logging.Abstractions.NullLogger<Office365SmtpMailConfigurationProvider>.Instance)
            });

            return new MailConfigurationService(
                _repo.Object, registry, validator, _logger.Object, _organizations.Object, _templates.Object);
        }

        private static MailServerConfiguration Stored(
            string itemId,
            string? organizationId = "default",
            bool isProjectFallback = false,
            bool isInbound = false,
            bool isDefault = false) => new()
            {
                ItemId = itemId,
                Name = "Gmail Test",
                Provider = MailServiceProvider.Zoho,
                Host = "smtp.zoho.com",
                Port = 465,
                EnableSSL = true,
                SenderName = "Acme Orders",
                SenderAddress = "orders@acme.example",
                SenderUserName = "acme-user",
                AccountPasswordReference = "secret-0",
                OrganizationId = organizationId!,
                IsProjectFallback = isProjectFallback,
                IsInbound = isInbound,
                IsDefault = isDefault
            };

        private static MailConfiguration ZohoRequest(string id = "", string? organizationId = null, bool? isProjectFallback = null) => new()
        {
            ConfigurationId = id,
            ConfigurationName = "Gmail Test",
            Provider = MailServiceProvider.Zoho,
            Host = "smtp.zoho.com",
            Port = 465,
            EnableSSL = true,
            SenderName = "Acme Orders",
            SenderAddress = "orders@acme.example",
            SenderUserName = "acme-user",
            AccountPassword = "password1",
            OrganizationId = organizationId,
            IsProjectFallback = isProjectFallback
        };

        private static MailConfiguration InboundRequest(bool? isProjectFallback) => new()
        {
            ConfigurationId = "",
            ConfigurationName = "Acme Inbox",
            Provider = MailServiceProvider.Office365Smtp,
            IsInbound = true,
            TenantId = "contoso-tenant",
            ClientId = "mailer-app",
            ClientSecret = "secret-value",
            MailboxAddress = "inbox@contoso.com",
            IsProjectFallback = isProjectFallback
        };

        private void GivenStored(MailServerConfiguration stored) =>
            _repo.Setup(r => r.GetMailConfigurationByIdAsync(stored.ItemId)).ReturnsAsync(stored);

        private static SetProjectFallbackRequest Set(string? id, bool? value) => new() { ConfigurationId = id, IsProjectFallback = value };

        private void VerifyNoWrite()
        {
            _repo.Verify(r => r.SetMailProjectFallbackAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<DateTime>(), It.IsAny<string>()), Times.Never);
            _repo.Verify(r => r.ClearOtherProjectFallbacksAsync(It.IsAny<string>(), It.IsAny<DateTime>()), Times.Never);
        }

        // ---------- H1, H2: set ----------

        [Fact]
        public async Task Set_MarksTheConfigurationThenClearsEveryOtherMarkAtTheSameTime()
        {
            using var _ = new BlocksTestContext(userId: "admin-1");
            GivenStored(Stored("g1"));
            DateTime written = default;
            _repo.Setup(r => r.SetMailProjectFallbackAsync("g1", true, It.IsAny<DateTime>(), "admin-1"))
                 .Callback<string, bool, DateTime, string>((_, _, at, _) => written = at)
                 .ReturnsAsync(true);

            var result = await Service().SetProjectFallbackAsync(Set("g1", true));

            result.Outcome.Should().Be(MailConfigurationOutcome.Success);
            result.Response.IsSuccess.Should().BeTrue();
            result.Response.ItemId.Should().Be("g1");
            result.Response.Errors.Should().BeNull();
            written.Should().NotBe(default);
            _repo.Verify(r => r.ClearOtherProjectFallbacksAsync("g1", written), Times.Once);
            _saved.Should().BeEmpty("the mark is a targeted update, never a whole-document save");
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public async Task Set_OnAConfigurationStoredWithoutAnOrganization_IsAllowed(string? organizationId)
        {
            using var _ = new BlocksTestContext();
            GivenStored(Stored("old", organizationId));

            var result = await Service().SetProjectFallbackAsync(Set("old", true));

            result.Outcome.Should().Be(MailConfigurationOutcome.Success);
            _repo.Verify(r => r.SetMailProjectFallbackAsync("old", true, It.IsAny<DateTime>(), It.IsAny<string>()), Times.Once);
        }

        // ---------- H3: remove ----------

        [Fact]
        public async Task Remove_ClearsTheMarkAndClearsNothingElse()
        {
            using var _ = new BlocksTestContext();
            GivenStored(Stored("g1", isProjectFallback: true));

            var result = await Service().SetProjectFallbackAsync(Set("g1", false));

            result.Outcome.Should().Be(MailConfigurationOutcome.Success);
            result.Response.ItemId.Should().Be("g1");
            _repo.Verify(r => r.SetMailProjectFallbackAsync("g1", false, It.IsAny<DateTime>(), It.IsAny<string>()), Times.Once);
            _repo.Verify(r => r.ClearOtherProjectFallbacksAsync(It.IsAny<string>(), It.IsAny<DateTime>()), Times.Never);
        }

        [Fact]
        public async Task Remove_IsAllowedOnAnyConfigurationThatCarriesTheMark()
        {
            // The refusals guard setting only: a stray mark (e.g. written by hand) can always be removed.
            using var _ = new BlocksTestContext();
            GivenStored(Stored("in1", "acme", isProjectFallback: true, isInbound: true));

            var result = await Service().SetProjectFallbackAsync(Set("in1", false));

            result.Outcome.Should().Be(MailConfigurationOutcome.Success);
            _repo.Verify(r => r.SetMailProjectFallbackAsync("in1", false, It.IsAny<DateTime>(), It.IsAny<string>()), Times.Once);
        }

        // ---------- C6: no-op ----------

        [Fact]
        public async Task Remove_WhenNotTheProjectDefault_AnswersSuccessWithoutAWrite()
        {
            using var _ = new BlocksTestContext();
            GivenStored(Stored("g1"));

            var result = await Service().SetProjectFallbackAsync(Set("g1", false));

            result.Outcome.Should().Be(MailConfigurationOutcome.Success);
            result.Response.ItemId.Should().Be("g1");
            result.Response.Errors.Should().BeNull();
            VerifyNoWrite();
        }

        [Fact]
        public async Task Set_WhenAlreadyTheProjectDefault_DoesNotWriteItButSettlesStrayMarks()
        {
            // C6 and C9: no write to the configuration; marks a failed clear left on earlier ones are cleared.
            using var _ = new BlocksTestContext();
            var stored = Stored("g1", isProjectFallback: true);
            stored.LastUpdatedDate = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
            GivenStored(stored);

            var result = await Service().SetProjectFallbackAsync(Set("g1", true));

            result.Outcome.Should().Be(MailConfigurationOutcome.Success);
            result.Response.Errors.Should().BeNull();
            _repo.Verify(r => r.SetMailProjectFallbackAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<DateTime>(), It.IsAny<string>()), Times.Never);
            _repo.Verify(r => r.ClearOtherProjectFallbacksAsync("g1", stored.LastUpdatedDate), Times.Once);
        }

        [Fact]
        public async Task Set_WhenTheUpdateMatchesNothing_IsConfigurationNotFoundAndClearsNothing()
        {
            // Deleted after the lookup, or readable but outside the policy's edit filter.
            using var _ = new BlocksTestContext();
            GivenStored(Stored("g1"));
            _repo.Setup(r => r.SetMailProjectFallbackAsync("g1", true, It.IsAny<DateTime>(), It.IsAny<string>()))
                 .ReturnsAsync(false);

            var result = await Service().SetProjectFallbackAsync(Set("g1", true));

            result.Outcome.Should().Be(MailConfigurationOutcome.Invalid);
            result.Response.Errors.Should().Equal(new Dictionary<string, string> { ["ConfigurationId"] = "Configuration not found" });
            _repo.Verify(r => r.ClearOtherProjectFallbacksAsync(It.IsAny<string>(), It.IsAny<DateTime>()), Times.Never);
        }

        // ---------- C2, C3, C4 ----------

        [Theory]
        [InlineData("in1", "default", true, false, Inbound)]
        [InlineData("acme1", "acme", false, false, NotDefaultOrganization)]
        [InlineData("platform", "default", false, true, Platform)]
        [InlineData("both", "acme", true, false, Inbound)]
        public async Task Set_OnAConfigurationThatCannotBeIt_IsRejectedAndChangesNothing(
            string id, string organizationId, bool isInbound, bool isDefault, string message)
        {
            using var _ = new BlocksTestContext();
            GivenStored(Stored(id, organizationId, isInbound: isInbound, isDefault: isDefault));

            var result = await Service().SetProjectFallbackAsync(Set(id, true));

            result.Outcome.Should().Be(MailConfigurationOutcome.Invalid);
            result.Response.IsSuccess.Should().BeFalse();
            result.Response.Errors.Should().Equal(new Dictionary<string, string> { ["ConfigurationId"] = message });
            VerifyNoWrite();
        }

        // ---------- C5 ----------

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public async Task Set_WithoutAConfigurationId_IsRejected(string? id)
        {
            using var _ = new BlocksTestContext();

            var result = await Service().SetProjectFallbackAsync(Set(id, true));

            result.Outcome.Should().Be(MailConfigurationOutcome.Invalid);
            result.Response.Errors.Should().Equal(new Dictionary<string, string> { ["ConfigurationId"] = "Invalid or missing ConfigurationId" });
            _repo.Verify(r => r.GetMailConfigurationByIdAsync(It.IsAny<string>()), Times.Never);
            VerifyNoWrite();
        }

        [Fact]
        public async Task Set_WithoutTheValue_IsRejected()
        {
            using var _ = new BlocksTestContext();

            var result = await Service().SetProjectFallbackAsync(Set("g1", null));

            result.Outcome.Should().Be(MailConfigurationOutcome.Invalid);
            result.Response.Errors.Should().Equal(new Dictionary<string, string> { ["IsProjectFallback"] = "Invalid or missing IsProjectFallback" });
            _repo.Verify(r => r.GetMailConfigurationByIdAsync(It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task Set_WithNeitherField_ReportsBoth()
        {
            using var _ = new BlocksTestContext();

            var result = await Service().SetProjectFallbackAsync(new SetProjectFallbackRequest());

            result.Response.Errors.Should().BeEquivalentTo(new Dictionary<string, string>
            {
                ["ConfigurationId"] = "Invalid or missing ConfigurationId",
                ["IsProjectFallback"] = "Invalid or missing IsProjectFallback"
            });
        }

        [Fact]
        public async Task Set_OnAnUnknownConfiguration_IsConfigurationNotFound()
        {
            using var _ = new BlocksTestContext();

            var result = await Service().SetProjectFallbackAsync(Set("missing", false));

            result.Outcome.Should().Be(MailConfigurationOutcome.Invalid);
            result.Response.Errors.Should().Equal(new Dictionary<string, string> { ["ConfigurationId"] = "Configuration not found" });
            VerifyNoWrite();
        }

        // ---------- C1 ----------

        [Fact]
        public async Task Set_ByACallerConfinedToAnOrganization_IsRefusedBeforeAnyRead()
        {
            using var _ = new BlocksTestContext(organizationId: "acme");
            GivenStored(Stored("g1"));

            await FluentActions.Awaiting(() => Service().SetProjectFallbackAsync(Set("g1", true)))
                .Should().ThrowAsync<OrganizationAccessDeniedException>();

            // Before the field checks too: a confined caller learns nothing about the request.
            await FluentActions.Awaiting(() => Service().SetProjectFallbackAsync(new SetProjectFallbackRequest()))
                .Should().ThrowAsync<OrganizationAccessDeniedException>();
            _repo.Verify(r => r.GetMailConfigurationByIdAsync(It.IsAny<string>()), Times.Never);
            VerifyNoWrite();
        }

        [Fact]
        public async Task Set_ByAnUnconfinedCallerWithoutAnOrganization_IsAllowed()
        {
            using var _ = new BlocksTestContext(organizationId: "");
            GivenStored(Stored("g1"));

            var result = await Service().SetProjectFallbackAsync(Set("g1", true));

            result.Outcome.Should().Be(MailConfigurationOutcome.Success);
        }

        [Fact]
        public async Task Set_WhenTheDataAccessPolicyDeniesTheUpdate_PropagatesTheDenial()
        {
            using var _ = new BlocksTestContext();
            GivenStored(Stored("g1"));
            _repo.Setup(r => r.SetMailProjectFallbackAsync("g1", true, It.IsAny<DateTime>(), It.IsAny<string>()))
                 .ThrowsAsync(new UnauthorizedAccessException("denied"));

            await FluentActions.Awaiting(() => Service().SetProjectFallbackAsync(Set("g1", true)))
                .Should().ThrowAsync<UnauthorizedAccessException>();
            _repo.Verify(r => r.ClearOtherProjectFallbacksAsync(It.IsAny<string>(), It.IsAny<DateTime>()), Times.Never);
        }

        // ---------- C9 ----------

        [Fact]
        public async Task Set_WhenClearingTheOtherMarksFails_StillSucceedsAndWarnsWithTheIdOnly()
        {
            using var _ = new BlocksTestContext();
            GivenStored(Stored("g1"));
            _repo.Setup(r => r.ClearOtherProjectFallbacksAsync("g1", It.IsAny<DateTime>()))
                 .ThrowsAsync(new TimeoutException("server orders@acme.example timed out"));

            var result = await Service().SetProjectFallbackAsync(Set("g1", true));

            result.Outcome.Should().Be(MailConfigurationOutcome.Success);
            result.Response.ItemId.Should().Be("g1");
            _logger.Verify(l => l.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) =>
                    state.ToString()!.Contains("g1") && state.ToString()!.Contains(nameof(TimeoutException)) && !state.ToString()!.Contains("orders@")),
                null,
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
        }

        // ---------- H4, C7: Mail/Save ----------

        [Fact]
        public async Task Save_CreateWithTheMark_StoresItAndClearsTheOthers()
        {
            using var _ = new BlocksTestContext();

            var result = await Service().SaveAsync(ZohoRequest(isProjectFallback: true));

            result.Outcome.Should().Be(MailConfigurationOutcome.Success);
            var saved = _saved.Single();
            saved.IsProjectFallback.Should().BeTrue();
            _repo.Verify(r => r.ClearOtherProjectFallbacksAsync(saved.ItemId, saved.LastUpdatedDate), Times.Once);
        }

        [Theory]
        [InlineData(null)]
        [InlineData(false)]
        public async Task Save_CreateWithoutTheMark_StoresFalse(bool? value)
        {
            using var _ = new BlocksTestContext();

            await Service().SaveAsync(ZohoRequest(isProjectFallback: value));

            _saved.Single().IsProjectFallback.Should().BeFalse();
            _repo.Verify(r => r.ClearOtherProjectFallbacksAsync(It.IsAny<string>(), It.IsAny<DateTime>()), Times.Never);
        }

        [Fact]
        public async Task Save_EditWithoutTheField_KeepsTheStoredMark()
        {
            // Example 4: a blocks-cli style update that only changes the sender name.
            using var _ = new BlocksTestContext();
            GivenStored(Stored("g1", isProjectFallback: true));
            var request = ZohoRequest("g1");
            request.SenderName = "Renamed Sender";

            var result = await Service().SaveAsync(request);

            result.Outcome.Should().Be(MailConfigurationOutcome.Success);
            _saved.Single().IsProjectFallback.Should().BeTrue();
            _saved.Single().SenderName.Should().Be("Renamed Sender");
            _repo.Verify(r => r.ClearOtherProjectFallbacksAsync(It.IsAny<string>(), It.IsAny<DateTime>()), Times.Never);
        }

        [Fact]
        public async Task Save_EditWithFalse_RemovesTheMark()
        {
            using var _ = new BlocksTestContext();
            GivenStored(Stored("g1", isProjectFallback: true));

            await Service().SaveAsync(ZohoRequest("g1", isProjectFallback: false));

            _saved.Single().IsProjectFallback.Should().BeFalse();
        }

        [Fact]
        public async Task Save_EditWithTrue_MarksItAndClearsTheOthers()
        {
            using var _ = new BlocksTestContext();
            GivenStored(Stored("g1"));

            await Service().SaveAsync(ZohoRequest("g1", isProjectFallback: true));

            _saved.Single().IsProjectFallback.Should().BeTrue();
            _repo.Verify(r => r.ClearOtherProjectFallbacksAsync("g1", It.IsAny<DateTime>()), Times.Once);
        }

        [Fact]
        public async Task Save_WhenClearingTheOtherMarksFails_StillSucceeds()
        {
            using var _ = new BlocksTestContext();
            _repo.Setup(r => r.ClearOtherProjectFallbacksAsync(It.IsAny<string>(), It.IsAny<DateTime>()))
                 .ThrowsAsync(new TimeoutException());

            var result = await Service().SaveAsync(ZohoRequest(isProjectFallback: true));

            result.Outcome.Should().Be(MailConfigurationOutcome.Success);
            _saved.Single().IsProjectFallback.Should().BeTrue();
        }

        [Fact]
        public async Task Save_InboundWithTheMark_IsRejectedUnderIsProjectFallback()
        {
            using var _ = new BlocksTestContext();

            var result = await Service().SaveAsync(InboundRequest(true));

            result.Outcome.Should().Be(MailConfigurationOutcome.Invalid);
            result.Response.Errors.Should().Contain(new KeyValuePair<string, string>("IsProjectFallback", Inbound));
            _saved.Should().BeEmpty();
        }

        [Fact]
        public async Task Save_InboundWithoutTheMark_StoresFalse()
        {
            using var _ = new BlocksTestContext();

            var result = await Service().SaveAsync(InboundRequest(false));

            result.Outcome.Should().Be(MailConfigurationOutcome.Success);
            _saved.Single().IsProjectFallback.Should().BeFalse();
        }

        [Fact]
        public async Task Save_CreateForAnotherOrganizationWithTheMark_IsRejected()
        {
            using var _ = new BlocksTestContext();

            var result = await Service().SaveAsync(ZohoRequest(organizationId: "acme", isProjectFallback: true));

            result.Outcome.Should().Be(MailConfigurationOutcome.Invalid);
            result.Response.Errors.Should().Contain(new KeyValuePair<string, string>("IsProjectFallback", NotDefaultOrganization));
            _saved.Should().BeEmpty();
        }

        [Fact]
        public async Task Save_EditOfAnotherOrganizationsConfigurationWithTheMark_IsJudgedByTheStoredOrganization()
        {
            using var _ = new BlocksTestContext();
            GivenStored(Stored("acme1", "acme"));

            var result = await Service().SaveAsync(ZohoRequest("acme1", isProjectFallback: true));

            result.Outcome.Should().Be(MailConfigurationOutcome.Invalid);
            result.Response.Errors.Should().Contain(new KeyValuePair<string, string>("IsProjectFallback", NotDefaultOrganization));
            _saved.Should().BeEmpty();
        }

        [Fact]
        public async Task Save_OfThePlatformRecord_IgnoresTheMark()
        {
            using var _ = new BlocksTestContext();
            GivenStored(Stored("platform", isDefault: true));

            var result = await Service().SaveAsync(new MailConfiguration { ConfigurationId = "platform", SenderName = "Contoso Mailer", IsProjectFallback = true });

            result.Outcome.Should().Be(MailConfigurationOutcome.Success);
            _repo.Verify(r => r.UpdateMailSenderNameAsync("platform", "Contoso Mailer", It.IsAny<DateTime>(), It.IsAny<string>()), Times.Once);
            _saved.Should().BeEmpty();
            VerifyNoWrite();
        }

        [Fact]
        public async Task Save_ByAConfinedCallerThatChangesTheMark_IsRefused()
        {
            using var _ = new BlocksTestContext(organizationId: "acme");
            GivenStored(Stored("g1", isProjectFallback: true));

            await FluentActions.Awaiting(() => Service().SaveAsync(ZohoRequest("g1", isProjectFallback: false)))
                .Should().ThrowAsync<OrganizationAccessDeniedException>();
            await FluentActions.Awaiting(() => Service().SaveAsync(ZohoRequest(isProjectFallback: true)))
                .Should().ThrowAsync<OrganizationAccessDeniedException>();
            _saved.Should().BeEmpty();
        }

        [Theory]
        [InlineData(null)]
        [InlineData(true)]
        public async Task Save_ByAConfinedCallerThatKeepsTheMark_IsNotRefusedForIt(bool? value)
        {
            using var _ = new BlocksTestContext(organizationId: "acme");
            GivenStored(Stored("g1", isProjectFallback: true));

            var result = await Service().SaveAsync(ZohoRequest("g1", isProjectFallback: value));

            result.Outcome.Should().Be(MailConfigurationOutcome.Success);
            _saved.Single().IsProjectFallback.Should().BeTrue();
        }

        // ---------- H15 ----------

        [Fact]
        public async Task Duplicate_OfTheProjectDefault_CopiesWithoutTheMark()
        {
            using var _ = new BlocksTestContext();
            GivenStored(Stored("g1", isProjectFallback: true));

            var result = await Service().DuplicateAsync(new DuplicateMailConfigurationRequest { ConfigurationId = "g1" });

            result.Outcome.Should().Be(MailConfigurationOutcome.Success);
            _saved.Single().IsProjectFallback.Should().BeFalse();
            _saved.Single().ItemId.Should().NotBe("g1");
            VerifyNoWrite();
        }

        // ---------- H11, C15 ----------

        [Fact]
        public async Task GetAll_ReturnsEachConfigurationsMark()
        {
            _repo.Setup(r => r.GetAllMailConfigurationsAsync(null)).ReturnsAsync(new List<MailServerConfiguration>
            {
                Stored("g1", isProjectFallback: true),
                Stored("g2"),
                new() { ItemId = "old", Name = "Old", Provider = MailServiceProvider.Zoho }
            });

            var responses = await Service().GetAllAsync(new GetAllMailConfigurationsRequest());

            responses.Select(r => (r.ItemId, r.IsProjectFallback)).Should().Equal(("g1", true), ("g2", false), ("old", false));
        }

        [Fact]
        public async Task Get_ReturnsTheMark()
        {
            _repo.Setup(r => r.GetMailConfigurationByNameForViewAsync("Gmail Test")).ReturnsAsync(Stored("g1", isProjectFallback: true));

            var response = await Service().GetAsync(new GetMailConfigurationRequest { ConfigurationName = "Gmail Test" });

            response!.IsProjectFallback.Should().BeTrue();
        }
    }
}
