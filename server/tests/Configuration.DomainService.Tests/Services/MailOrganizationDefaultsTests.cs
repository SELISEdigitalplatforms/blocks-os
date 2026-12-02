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
    /// blocks-os-net-react#226: the shared organization default (DefaultForOrganizationIds), set through
    /// Mail/SetOrganizationDefaults and shown by Mail/Gets and Mail/Get, through the real validator and provider
    /// definitions with the repositories, the organization reader and the secret store faked.
    /// </summary>
    public class MailOrganizationDefaultsTests
    {
        private readonly Mock<IConfigurationRepository> _repo = new();
        private readonly Mock<ISecretService> _secrets = new();
        private readonly Mock<IOrganizationReader> _organizations = new();
        private readonly Mock<IMailTemplateRepository> _templates = new();
        private readonly Mock<ILogger<MailConfigurationService>> _logger = new();
        private readonly List<MailServerConfiguration> _saved = new();
        private readonly List<string> _writes = new();
        private readonly HashSet<string> _enabled = new(StringComparer.Ordinal) { "acme", "globex", "initech" };

        public MailOrganizationDefaultsTests()
        {
            _repo.Setup(r => r.GetMailConfigurationByNameAsync(It.IsAny<string>()))
                 .ReturnsAsync((MailServerConfiguration?)null);
            _repo.Setup(r => r.SaveMailConfigurationAsync(It.IsAny<MailServerConfiguration>()))
                 .Callback<MailServerConfiguration>(_saved.Add)
                 .Returns(Task.CompletedTask);
            _repo.Setup(r => r.ClearOtherOrganizationDefaultsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>()))
                 .Returns(Task.CompletedTask);
            _repo.Setup(r => r.PullMailOrganizationDefaultsFromOthersAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>()))
                 .Callback(() => _writes.Add("pull-others"))
                 .Returns(Task.CompletedTask);
            _repo.Setup(r => r.AddMailOrganizationDefaultsAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<DateTime>(), It.IsAny<string>()))
                 .Callback(() => _writes.Add("add"))
                 .ReturnsAsync(true);
            _repo.Setup(r => r.PullMailOrganizationDefaultsAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>()))
                 .Callback(() => _writes.Add("pull-target"))
                 .Returns(Task.CompletedTask);
            _secrets.Setup(s => s.SetAsync(It.IsAny<SetSecretRequest>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync("secret-1");
            _secrets.Setup(s => s.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((string id, CancellationToken _) => new SecretResult { SecretId = id, Name = "mail-password", Status = SecretStatuses.Active });
            _secrets.Setup(s => s.GetValueAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync("password1");
            _organizations.Setup(o => o.GetEnabledAmongAsync(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
                          .ReturnsAsync((IReadOnlyCollection<string> ids, CancellationToken _) =>
                              (IReadOnlySet<string>)ids.Where(_enabled.Contains).ToHashSet(StringComparer.Ordinal));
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
            List<string>? defaultFor = null,
            bool isProjectFallback = false,
            bool isInbound = false,
            bool isDefault = false) => new()
            {
                ItemId = itemId,
                Name = "Gamil Test 2",
                Provider = MailServiceProvider.Zoho,
                Host = "smtp.zoho.com",
                Port = 465,
                EnableSSL = true,
                SenderName = "Acme Orders",
                SenderAddress = "orders@acme.example",
                SenderUserName = "acme-user",
                AccountPasswordReference = "secret-0",
                OrganizationId = organizationId!,
                DefaultForOrganizationIds = defaultFor,
                IsProjectFallback = isProjectFallback,
                IsInbound = isInbound,
                IsDefault = isDefault
            };

        private void GivenStored(MailServerConfiguration stored) =>
            _repo.Setup(r => r.GetMailConfigurationByIdAsync(stored.ItemId)).ReturnsAsync(stored);

        private static SetOrganizationDefaultsRequest Request(string? id, List<string>? add = null, List<string>? remove = null) =>
            new() { ConfigurationId = id, Add = add, Remove = remove };

        private static IReadOnlyCollection<string> Ids(params string[] ids) =>
            It.Is<IReadOnlyCollection<string>>(actual => actual.OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(ids.OrderBy(x => x, StringComparer.Ordinal)));

        private void VerifyNoWrite() => _writes.Should().BeEmpty();

        private static void ShouldBeInvalid(MailConfigurationMutationResult result, string field, string message)
        {
            result.Outcome.Should().Be(MailConfigurationOutcome.Invalid);
            result.Response.IsSuccess.Should().BeFalse();
            result.Response.Errors.Should().Equal(new Dictionary<string, string> { [field] = message });
        }

        // ---------- H2, H3 (example 1, 3) ----------

        [Fact]
        public async Task Set_AddsTheOrganizations_AfterPullingThemFromEveryOtherList()
        {
            GivenStored(Stored("g2"));

            var result = await Service().SetOrganizationDefaultsAsync(Request("g2", ["acme", "globex", "initech"]));

            result.Outcome.Should().Be(MailConfigurationOutcome.Success);
            result.Response.Should().BeEquivalentTo(new { IsSuccess = true, ItemId = "g2", Errors = (object?)null });
            // D13: pull from the others, then add; nothing stored, nothing stale, so no pull from the target.
            _writes.Should().Equal("pull-others", "add");
            _repo.Verify(r => r.PullMailOrganizationDefaultsFromOthersAsync("g2", Ids("acme", "globex", "initech")), Times.Once);
            _repo.Verify(r => r.AddMailOrganizationDefaultsAsync("g2", Ids("acme", "globex", "initech"), It.IsAny<DateTime>(), It.IsAny<string>()), Times.Once);
        }

        [Fact]
        public async Task Set_StampsWhoChangedIt()
        {
            using var _ = new BlocksTestContext(organizationId: "", userId: "admin-1");
            GivenStored(Stored("g2"));

            await Service().SetOrganizationDefaultsAsync(Request("g2", ["acme"]));

            _repo.Verify(r => r.AddMailOrganizationDefaultsAsync("g2", Ids("acme"), It.Is<DateTime>(d => d > DateTime.UtcNow.AddMinutes(-1)), "admin-1"), Times.Once);
        }

        // ---------- H4 ----------

        [Fact]
        public async Task Set_RemoveOnly_PullsFromTheTargetOnlyAndStillStampsIt()
        {
            GivenStored(Stored("g2", defaultFor: ["acme", "globex"]));

            var result = await Service().SetOrganizationDefaultsAsync(Request("g2", remove: ["globex"]));

            result.Outcome.Should().Be(MailConfigurationOutcome.Success);
            _writes.Should().Equal("add", "pull-target");
            _repo.Verify(r => r.AddMailOrganizationDefaultsAsync("g2", Ids(), It.IsAny<DateTime>(), It.IsAny<string>()), Times.Once);
            _repo.Verify(r => r.PullMailOrganizationDefaultsAsync("g2", Ids("globex")), Times.Once);
        }

        // ---------- C9, D4 (example 6) ----------

        [Fact]
        public async Task Set_SweepsStoredIdsOfOrganizationsNoLongerEnabled_InTheSameRead()
        {
            GivenStored(Stored("g2", defaultFor: ["acme", "old-org"]));

            var result = await Service().SetOrganizationDefaultsAsync(Request("g2", ["globex"]));

            result.Outcome.Should().Be(MailConfigurationOutcome.Success);
            _writes.Should().Equal("pull-others", "add", "pull-target");
            _repo.Verify(r => r.PullMailOrganizationDefaultsAsync("g2", Ids("old-org")), Times.Once);
            // One organization read for add ∪ stored (§5).
            _organizations.Verify(o => o.GetEnabledAmongAsync(Ids("globex", "acme", "old-org"), It.IsAny<CancellationToken>()), Times.Once);
            _organizations.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task Set_RemovingAStaleId_IsAllowedWithoutValidatingIt()
        {
            GivenStored(Stored("g2", defaultFor: ["old-org"]));

            var result = await Service().SetOrganizationDefaultsAsync(Request("g2", remove: ["old-org", "never-listed"]));

            result.Outcome.Should().Be(MailConfigurationOutcome.Success);
            _repo.Verify(r => r.PullMailOrganizationDefaultsAsync("g2", Ids("old-org", "never-listed")), Times.Once);
        }

        // ---------- normalization, C5 ----------

        [Fact]
        public async Task Set_TrimsDropsBlankAndDefaultAndDeduplicates()
        {
            GivenStored(Stored("g2"));

            var result = await Service().SetOrganizationDefaultsAsync(Request("g2", [" acme ", "acme", "", "  ", "default", null!]));

            result.Outcome.Should().Be(MailConfigurationOutcome.Success);
            _repo.Verify(r => r.AddMailOrganizationDefaultsAsync("g2", Ids("acme"), It.IsAny<DateTime>(), It.IsAny<string>()), Times.Once);
        }

        [Fact]
        public async Task Set_NothingLeftAfterNormalization_IsRefused()
        {
            GivenStored(Stored("g2"));

            var result = await Service().SetOrganizationDefaultsAsync(Request("g2", ["default", " "], ["", "default"]));

            ShouldBeInvalid(result, "Organizations", "Select at least one organization");
            VerifyNoWrite();
        }

        [Fact]
        public async Task Set_MissingArrays_AreReadAsEmpty()
        {
            GivenStored(Stored("g2"));

            var result = await Service().SetOrganizationDefaultsAsync(Request("g2"));

            ShouldBeInvalid(result, "Organizations", "Select at least one organization");
            VerifyNoWrite();
        }

        // ---------- C6 ----------

        [Theory]
        [InlineData(1001, 0)]
        [InlineData(0, 1001)]
        public async Task Set_MoreThanAThousandDistinctIds_IsRefused(int adds, int removes)
        {
            GivenStored(Stored("g2"));
            var add = Enumerable.Range(0, adds).Select(i => $"org-{i}").ToList();
            var remove = Enumerable.Range(0, removes).Select(i => $"gone-{i}").ToList();

            var result = await Service().SetOrganizationDefaultsAsync(Request("g2", add, remove));

            ShouldBeInvalid(result, "Organizations", "No more than 1000 organizations per request");
            VerifyNoWrite();
            _organizations.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task Set_AThousandIdsCountedAfterDeduplication_IsAllowed()
        {
            GivenStored(Stored("g2"));
            var add = Enumerable.Range(0, 1000).Select(i => $"org-{i}").Concat(["org-0", " org-1 "]).ToList();
            _organizations.Setup(o => o.GetEnabledAmongAsync(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
                          .ReturnsAsync((IReadOnlyCollection<string> ids, CancellationToken _) => (IReadOnlySet<string>)ids.ToHashSet(StringComparer.Ordinal));

            var result = await Service().SetOrganizationDefaultsAsync(Request("g2", add));

            result.Outcome.Should().Be(MailConfigurationOutcome.Success);
        }

        // ---------- C7 ----------

        [Fact]
        public async Task Set_AnIdInBothAddAndRemove_IsRefused()
        {
            GivenStored(Stored("g2"));

            var result = await Service().SetOrganizationDefaultsAsync(Request("g2", ["acme", "globex"], [" globex"]));

            ShouldBeInvalid(result, "Organizations", "An organization can't be added and removed at once");
            VerifyNoWrite();
        }

        // ---------- C8 (example 4) ----------

        [Fact]
        public async Task Set_AnAddedOrganizationThatIsDisabledOrUnknown_IsRefused()
        {
            GivenStored(Stored("g2"));

            var result = await Service().SetOrganizationDefaultsAsync(Request("g2", ["acme", "umbrella"]));

            ShouldBeInvalid(result, "Add", "Some organizations were not found or are disabled");
            VerifyNoWrite();
        }

        // ---------- C2 ----------

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public async Task Set_WithoutAConfigurationId_IsRefusedBeforeAnyRead(string? id)
        {
            var result = await Service().SetOrganizationDefaultsAsync(Request(id, ["acme"]));

            ShouldBeInvalid(result, "ConfigurationId", "Invalid or missing ConfigurationId");
            _repo.Verify(r => r.GetMailConfigurationByIdAsync(It.IsAny<string>()), Times.Never);
            VerifyNoWrite();
        }

        [Fact]
        public async Task Set_AnUnknownConfiguration_IsNotFound()
        {
            var result = await Service().SetOrganizationDefaultsAsync(Request("missing", ["acme"]));

            ShouldBeInvalid(result, "ConfigurationId", "Configuration not found");
            VerifyNoWrite();
        }

        [Fact]
        public async Task Set_ConfigurationDeletedAfterTheLookup_IsNotFoundAndPullsNothingFromIt()
        {
            GivenStored(Stored("g2", defaultFor: ["old-org"]));
            _repo.Setup(r => r.AddMailOrganizationDefaultsAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<DateTime>(), It.IsAny<string>()))
                 .Callback(() => _writes.Add("add"))
                 .ReturnsAsync(false);

            var result = await Service().SetOrganizationDefaultsAsync(Request("g2", remove: ["old-org"]));

            ShouldBeInvalid(result, "ConfigurationId", "Configuration not found");
            _writes.Should().Equal("add");
        }

        [Fact]
        public async Task Set_ConfigurationDeletedAfterTheLookup_WhenAdding_IsNotFoundAfterThePullFromOthers()
        {
            // D13 runs the pull from the others first, so a target deleted meanwhile leaves the added organizations on
            // no list (C12); nothing is pulled from the target.
            GivenStored(Stored("g2"));
            _repo.Setup(r => r.AddMailOrganizationDefaultsAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<DateTime>(), It.IsAny<string>()))
                 .Callback(() => _writes.Add("add"))
                 .ReturnsAsync(false);

            var result = await Service().SetOrganizationDefaultsAsync(Request("g2", ["acme"]));

            ShouldBeInvalid(result, "ConfigurationId", "Configuration not found");
            _writes.Should().Equal("pull-others", "add");
        }

        // ---------- C3, C4 (example 5), and the §6 check order ----------

        [Fact]
        public async Task Set_OnAnInboundConfiguration_IsRefused()
        {
            GivenStored(Stored("in1", isInbound: true));

            var result = await Service().SetOrganizationDefaultsAsync(Request("in1", ["acme"]));

            ShouldBeInvalid(result, "ConfigurationId", "An inbound configuration can't be an organization default");
            VerifyNoWrite();
        }

        [Theory]
        [InlineData("acme")]
        [InlineData("globex")]
        public async Task Set_OnAnotherOrganizationsConfiguration_IsRefused(string organizationId)
        {
            GivenStored(Stored("a1", organizationId: organizationId));

            var result = await Service().SetOrganizationDefaultsAsync(Request("a1", ["initech"]));

            ShouldBeInvalid(result, "ConfigurationId", "Only a Default organization configuration can be shared as an organization default");
            VerifyNoWrite();
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public async Task Set_OnAConfigurationStoredWithoutAnOrganization_TreatsItAsTheDefaultOrganizations(string? organizationId)
        {
            GivenStored(Stored("legacy", organizationId: organizationId));

            var result = await Service().SetOrganizationDefaultsAsync(Request("legacy", ["acme"]));

            result.Outcome.Should().Be(MailConfigurationOutcome.Success);
        }

        [Fact]
        public async Task Set_OnThePlatformRecord_IsRefused()
        {
            GivenStored(Stored("platform", isDefault: true));

            var result = await Service().SetOrganizationDefaultsAsync(Request("platform", remove: ["acme"]));

            ShouldBeInvalid(result, "ConfigurationId", "The platform default can't be assigned to organizations");
            VerifyNoWrite();
        }

        [Fact]
        public async Task Set_AddingToTheProjectDefault_IsRefused()
        {
            GivenStored(Stored("g1", isProjectFallback: true));

            var result = await Service().SetOrganizationDefaultsAsync(Request("g1", ["acme"]));

            ShouldBeInvalid(result, "ConfigurationId", "The project default already applies to every organization");
            VerifyNoWrite();
        }

        [Fact]
        public async Task Set_RemoveOnlyOnTheProjectDefault_Succeeds()
        {
            GivenStored(Stored("g1", defaultFor: ["acme"], isProjectFallback: true));

            var result = await Service().SetOrganizationDefaultsAsync(Request("g1", remove: ["acme"]));

            result.Outcome.Should().Be(MailConfigurationOutcome.Success);
            _repo.Verify(r => r.PullMailOrganizationDefaultsAsync("g1", Ids("acme")), Times.Once);
        }

        [Fact]
        public async Task Set_ConfigurationErrorsComeBeforeRequestErrors()
        {
            // An inbound configuration with an empty request: step 4 answers before step 5.
            GivenStored(Stored("in1", isInbound: true));

            var result = await Service().SetOrganizationDefaultsAsync(Request("in1"));

            ShouldBeInvalid(result, "ConfigurationId", "An inbound configuration can't be an organization default");
        }

        [Fact]
        public async Task Set_CountErrorsComeBeforeOverlapAndEnabledChecks()
        {
            GivenStored(Stored("g2"));
            var add = Enumerable.Range(0, 1001).Select(i => $"org-{i}").ToList();

            var result = await Service().SetOrganizationDefaultsAsync(Request("g2", add, ["org-0"]));

            ShouldBeInvalid(result, "Organizations", "No more than 1000 organizations per request");
            _organizations.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task Set_OverlapComesBeforeTheEnabledCheck()
        {
            GivenStored(Stored("g2"));

            var result = await Service().SetOrganizationDefaultsAsync(Request("g2", ["umbrella"], ["umbrella"]));

            ShouldBeInvalid(result, "Organizations", "An organization can't be added and removed at once");
            _organizations.VerifyNoOtherCalls();
        }

        // ---------- C1 ----------

        [Fact]
        public async Task Set_ByACallerConfinedToAnOrganization_IsRefusedBeforeAnyRead()
        {
            using var _ = new BlocksTestContext(organizationId: "acme");
            GivenStored(Stored("g2"));

            await FluentActions.Awaiting(() => Service().SetOrganizationDefaultsAsync(Request("g2", ["acme"])))
                .Should().ThrowAsync<OrganizationAccessDeniedException>();
            await FluentActions.Awaiting(() => Service().SetOrganizationDefaultsAsync(new SetOrganizationDefaultsRequest()))
                .Should().ThrowAsync<OrganizationAccessDeniedException>();

            _repo.Verify(r => r.GetMailConfigurationByIdAsync(It.IsAny<string>()), Times.Never);
            VerifyNoWrite();
        }

        [Fact]
        public async Task Set_ByACallerOfTheDefaultOrganization_IsAllowed()
        {
            using var _ = new BlocksTestContext(organizationId: "default");
            GivenStored(Stored("g2"));

            var result = await Service().SetOrganizationDefaultsAsync(Request("g2", ["acme"]));

            result.Outcome.Should().Be(MailConfigurationOutcome.Success);
        }

        // ---------- C12: a failed write propagates ----------

        [Fact]
        public async Task Set_AFailedWriteAfterThePullFromOthers_Propagates()
        {
            GivenStored(Stored("g2"));
            _repo.Setup(r => r.AddMailOrganizationDefaultsAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<DateTime>(), It.IsAny<string>()))
                 .ThrowsAsync(new InvalidOperationException("write failed"));

            await FluentActions.Awaiting(() => Service().SetOrganizationDefaultsAsync(Request("g2", ["acme"])))
                .Should().ThrowAsync<InvalidOperationException>();
            _writes.Should().Equal("pull-others");
        }

        [Fact]
        public async Task Set_NullRequest_Throws()
        {
            await FluentActions.Awaiting(() => Service().SetOrganizationDefaultsAsync(null!))
                .Should().ThrowAsync<ArgumentNullException>();
        }

        // ---------- H11, C9, C10, C13 (Mail/Gets and Mail/Get) ----------

        private void GivenListed(string? organizationId, params MailServerConfiguration[] configurations) =>
            _repo.Setup(r => r.GetAllMailConfigurationsAsync(organizationId)).ReturnsAsync(configurations.ToList());

        [Theory]
        [InlineData(null)]
        [InlineData("default")]
        public async Task Gets_ForEveryOrganizationOrTheDefaultOne_ReturnsTheEnabledFullLists(string? organizationId)
        {
            GivenListed(organizationId,
                Stored("g2", defaultFor: ["acme", "old-org", "globex"]),
                Stored("g3", defaultFor: ["initech", "acme"]),
                Stored("g4"));

            var responses = await Service().GetAllAsync(new GetAllMailConfigurationsRequest { OrganizationId = organizationId });

            responses.Select(r => r.DefaultForOrganizationIds).Should().BeEquivalentTo(
                new[] { new[] { "acme", "globex" }, new[] { "initech", "acme" }, Array.Empty<string>() },
                options => options.WithStrictOrdering());
            // One extra read for the union of the lists (C13).
            _organizations.Verify(o => o.GetEnabledAmongAsync(Ids("acme", "old-org", "globex", "initech"), It.IsAny<CancellationToken>()), Times.Once);
            _organizations.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task Gets_ForAnOrganization_ReturnsOnlyThatOrganizationOrNothing()
        {
            // Example 2: acme's page sees g2 listing acme, never globex (C10).
            GivenListed("acme",
                Stored("a1", organizationId: "acme"),
                Stored("g2", defaultFor: ["acme", "globex", "initech"]),
                Stored("g3", defaultFor: ["globex"]));

            var responses = await Service().GetAllAsync(new GetAllMailConfigurationsRequest { OrganizationId = "acme" });

            responses.Select(r => (r.ItemId, string.Join(",", r.DefaultForOrganizationIds)))
                .Should().Equal(("a1", ""), ("g2", "acme"), ("g3", ""));
            _organizations.Verify(o => o.GetEnabledAmongAsync(Ids("acme"), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("default")]
        [InlineData("globex")]
        public async Task Gets_ByACallerConfinedToAnOrganization_ShowsOnlyThatOrganization(string? requested)
        {
            // §6 security, C10: a confined token never sees another organization's assignments, whatever it asks for.
            using var _ = new BlocksTestContext(organizationId: "acme");
            GivenListed(requested, Stored("g2", defaultFor: ["acme", "globex"]), Stored("g3", defaultFor: ["globex"]));

            var responses = await Service().GetAllAsync(new GetAllMailConfigurationsRequest { OrganizationId = requested });

            responses.Select(r => string.Join(",", r.DefaultForOrganizationIds)).Should().Equal("acme", "");
        }

        [Fact]
        public async Task Gets_ForADisabledOrganization_ReturnsEmptyLists()
        {
            GivenListed("umbrella", Stored("g2", defaultFor: ["umbrella", "acme"]));

            var responses = await Service().GetAllAsync(new GetAllMailConfigurationsRequest { OrganizationId = "umbrella" });

            responses.Single().DefaultForOrganizationIds.Should().BeEmpty();
        }

        [Fact]
        public async Task Gets_WithoutAnyList_MakesNoOrganizationRead()
        {
            GivenListed(null, Stored("g2"), Stored("g3", defaultFor: []));

            var responses = await Service().GetAllAsync(new GetAllMailConfigurationsRequest());

            responses.Should().OnlyContain(r => r.DefaultForOrganizationIds.Count == 0);
            _organizations.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task Gets_AnOrganizationThatNoListNames_MakesNoOrganizationRead()
        {
            GivenListed("initech", Stored("g2", defaultFor: ["acme"]));

            var responses = await Service().GetAllAsync(new GetAllMailConfigurationsRequest { OrganizationId = "initech" });

            responses.Single().DefaultForOrganizationIds.Should().BeEmpty();
            _organizations.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task Get_ReturnsTheEnabledFullList()
        {
            _repo.Setup(r => r.GetMailConfigurationByNameForViewAsync("Gamil Test 2"))
                 .ReturnsAsync(Stored("g2", defaultFor: ["acme", "old-org"]));

            var response = await Service().GetAsync(new GetMailConfigurationRequest { ConfigurationName = "Gamil Test 2" });

            response!.DefaultForOrganizationIds.Should().Equal("acme");
        }

        [Fact]
        public async Task Get_Unknown_IsNull()
        {
            var response = await Service().GetAsync(new GetMailConfigurationRequest { ConfigurationName = "nope" });

            response.Should().BeNull();
            _organizations.VerifyNoOtherCalls();
        }

        // ---------- H16, C17 (Mail/Save, Mail/Duplicate) ----------

        private static MailConfiguration ZohoEdit(string id) => new()
        {
            ConfigurationId = id,
            ConfigurationName = "Gamil Test 2",
            Provider = MailServiceProvider.Zoho,
            Host = "smtp.zoho.com",
            Port = 587,
            EnableSSL = true,
            SenderName = "Acme Orders",
            SenderAddress = "orders@acme.example",
            SenderUserName = "acme-user",
            AccountPassword = "password1"
        };

        [Fact]
        public async Task Save_AnEditWithoutAnyListField_KeepsTheStoredList()
        {
            GivenStored(Stored("g2", defaultFor: ["acme", "globex"]));

            var result = await Service().SaveAsync(ZohoEdit("g2"));

            result.Outcome.Should().Be(MailConfigurationOutcome.Success, string.Join(";", result.Response.Errors?.Values ?? []));
            var saved = _saved.Should().ContainSingle().Subject;
            saved.Port.Should().Be(587);
            saved.DefaultForOrganizationIds.Should().Equal("acme", "globex");
        }

        [Fact]
        public async Task Save_ACreate_HasNoList()
        {
            var create = ZohoEdit("");
            create.ConfigurationName = "Brand New";

            var result = await Service().SaveAsync(create);

            result.Outcome.Should().Be(MailConfigurationOutcome.Success, string.Join(";", result.Response.Errors?.Values ?? []));
            _saved.Should().ContainSingle().Which.DefaultForOrganizationIds.Should().BeNull();
        }

        [Fact]
        public async Task Duplicate_CreatesTheCopyWithAnEmptyList()
        {
            GivenStored(Stored("g2", defaultFor: ["acme"]));

            var result = await Service().DuplicateAsync(new DuplicateMailConfigurationRequest { ConfigurationId = "g2" });

            result.Outcome.Should().Be(MailConfigurationOutcome.Success, string.Join(";", result.Response.Errors?.Values ?? []));
            _saved.Should().ContainSingle().Which.DefaultForOrganizationIds.Should().BeNullOrEmpty();
        }
    }
}
