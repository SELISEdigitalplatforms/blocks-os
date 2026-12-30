using Blocks.DataAccess.Notifications;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Iam;
using Blocks.Notifications;
using FluentAssertions;
using Identifier.DomainService.Access;
using Identifier.DomainService.Access.Services;
using Identifier.DomainService.Entities;
using Identifier.DomainService.People;
using Identifier.DomainService.Projects;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Moq;

namespace Identifier.DomainService.Tests.Services
{
    /// <summary>
    /// SPEC36: environment grants (<c>ProjectAccess/Features</c>, <c>ProjectAccess/Save</c>) and the two new fields of
    /// <c>People/GetMyAccess</c>. Project <c>g1</c> has <c>t-dev</c>, <c>t-stg</c> and <c>t-prod</c>; Mira (<c>owner</c>)
    /// owns it; Tomas (<c>u1</c>) is in <c>t-dev</c> and <c>t-prod</c>.
    /// </summary>
    public partial class ProjectAccessServiceTests
    {
        private const string Group = "g1";
        private const string Owner = "owner";
        private const string Member = "u1";
        private static readonly List<string> Tenants = ["t-dev", "t-stg", "t-prod"];

        private readonly Mock<IProjectRepository> _projects = new();
        private readonly Mock<IPeopleRepository> _people = new();
        private readonly Mock<IKeyValueStore> _store = new();
        private readonly Mock<IBuiltInNotificationSender> _notifications = new();
        private readonly Mock<ITenants> _tenants = new();
        private readonly Mock<ILogger<ProjectAccessService>> _logger = new();
        private readonly HttpContextAccessor _http = new() { HttpContext = new DefaultHttpContext() };
        private readonly List<IReadOnlyList<ProjectPeopleGrantUpdate>> _saved = [];
        private List<ProjectPeople> _memberRows;
        private List<ProjectPeople> _ownerRows;

        public ProjectAccessServiceTests()
        {
            _ownerRows = Tenants.Select(t => Row(Owner, t, creator: true)).ToList();
            _memberRows = [Row(Member, "t-dev", grants: ["*"]), Row(Member, "t-prod", grants: ["secrets::view"])];

            _projects.Setup(p => p.GetProjectIdsByGroupId(It.IsAny<string>())).ReturnsAsync(() => []);
            _projects.Setup(p => p.GetProjectIdsByGroupId(Group)).ReturnsAsync(() => [.. Tenants]);
            _people.Setup(p => p.GetProjectPeoplesAsync(Owner, It.IsAny<List<string>>())).ReturnsAsync(() => _ownerRows);
            _people.Setup(p => p.GetProjectPeoplesAsync(Member, It.IsAny<List<string>>())).ReturnsAsync(() => _memberRows);
            _people.Setup(p => p.GetUserByIdAsync(It.IsAny<string>())).ReturnsAsync((string id) => new User { ItemId = id, Active = true, IsVerified = true });
            _people.Setup(p => p.SaveGrantsAsync(It.IsAny<IReadOnlyList<ProjectPeopleGrantUpdate>>()))
                .Callback((IReadOnlyList<ProjectPeopleGrantUpdate> updates) => _saved.Add(updates))
                .ReturnsAsync(true);
            _store.Setup(s => s.GetAsync<Dictionary<string, List<string>>>(ProjectAccessCatalog.StoreKey, false, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Dictionary<string, List<string>> { ["people"] = ["view", "invite"], ["environments"] = ["view", "migrate"] });
            _store.Setup(s => s.GetByPrefixAsync<ProjectFeatureGuards>(ProjectFeatureGuards.KeyPrefix, false, It.IsAny<CancellationToken>()))
                .ReturnsAsync([OsDocument(), IamDocument()]);
            _tenants.Setup(t => t.GetTenantByID(It.IsAny<string>())).Returns((string id) => NewTenant(id, false));
        }

        private static Tenant NewTenant(string tenantId, bool root) => new()
        {
            TenantId = tenantId,
            IsRootTenant = root,
            DbConnectionString = "mongodb://x",
            JwtTokenParameters = new JwtTokenParameters { IssueDate = DateTime.UtcNow, PrivateCertificatePassword = "p" },
        };

        private ProjectAccessService Service(MemberAccessMode mode = MemberAccessMode.Audit) => new(
            _projects.Object, _people.Object, _store.Object, _http, _notifications.Object, _tenants.Object,
            new MemberAccessSettings(mode, "test"), _logger.Object);

        private static ProjectPeople Row(string userId, string tenantId, bool creator = false, bool confirmed = true, List<string>? grants = null, List<string>? policies = null) => new()
        {
            ItemId = $"{userId}-{tenantId}",
            UserId = userId,
            TenantId = tenantId,
            IsCreator = creator,
            IsInvitationConfirmed = confirmed,
            FeatureGrants = grants,
            AccessPolicies = policies ?? [],
        };

        private static ProjectFeature Feature(string id, int? order, bool rootOnly = false, params string[] operations) => new()
        {
            Id = id,
            Label = id + " label",
            Group = "Group",
            Order = order,
            RootOnly = rootOnly ? true : null,
            Operations = [.. operations.Select(o => new ProjectFeatureOperation { Id = o, Label = o + " label", Warn = o == "reveal" ? "Shows the secret in plain text" : null })],
        };

        private static ProjectFeatureGuards OsDocument() => new()
        {
            Service = "blocks-os-net-react",
            Features =
            [
                Feature("secrets", 2, false, "view", "reveal", "rotate"),
                Feature("overview", 1, false, "domains"),
                Feature("tenants", 40, true, "view", "renew"),
                Feature("data-gateway", 20, false, "view", "read-records", "change-records"),
            ],
            Endpoints = new Dictionary<string, IReadOnlyList<string>> { ["blocks-os::secret::gets"] = ["secrets::view"] },
        };

        private static ProjectFeatureGuards IamDocument() => new()
        {
            Service = "blocks-iam",
            Features = [Feature("users", 10, false, "view", "create")],
        };

        private void SignedInAs(string userId, string tenantId = "root-tenant", bool impersonated = false) =>
            BlocksContext.SetContext(BlocksContext.Create(
                tenantId: tenantId, roles: [], userId: userId, isAuthenticated: true, requestUri: "http://test",
                organizationId: "org", expireOn: DateTime.UtcNow.AddHours(1), email: userId + "@x.test", permissions: [],
                userName: userId + "@x.test", phoneNumber: "", displayName: "", oauthToken: "", originalTenantId: tenantId,
                applicationDomain: "", impersonated: impersonated, impersonationSessionId: impersonated ? "s" : ""));

        private static SaveProjectAccessRequest Save(Dictionary<string, List<string>?>? environments = null, List<string>? project = null, string userId = Member) =>
            new() { ProjectGroupId = Group, UserId = userId, Environments = environments, Project = project };

        private void NothingWritten()
        {
            _people.Verify(p => p.SaveGrantsAsync(It.IsAny<IReadOnlyList<ProjectPeopleGrantUpdate>>()), Times.Never);
            _notifications.Verify(n => n.SendAsync(It.IsAny<BuiltInNotification>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        // ---------- Features ----------

        [Fact]
        public async Task Features_MergesEveryDocument_InOrder_WithoutEndpoints_H1()
        {
            SignedInAs(Owner);

            var response = await Service().GetFeaturesAsync(Group);

            response.IsSuccess.Should().BeTrue();
            response.Features.Select(f => f.Id).Should().Equal("overview", "secrets", "users", "data-gateway");
            var secrets = response.Features.Single(f => f.Id == "secrets");
            secrets.Operations.Select(o => o.Id).Should().Equal("view", "reveal", "rotate");
            secrets.Operations.Single(o => o.Id == "reveal").Warn.Should().Be("Shows the secret in plain text");
            secrets.Label.Should().Be("secrets label");
            secrets.RootOnly.Should().BeFalse();
            System.Text.Json.JsonSerializer.Serialize(response).Should().NotContain("blocks-os::secret::gets").And.NotContain("ndpoint");
            _store.Verify(s => s.GetByPrefixAsync<ProjectFeatureGuards>(ProjectFeatureGuards.KeyPrefix, false, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task Features_TheSameIdInTwoDocuments_FirstByKeyWins_AndOneWarningIsLogged()
        {
            SignedInAs(Owner);
            var duplicate = new ProjectFeatureGuards { Service = "blocks-a", Features = [Feature("secrets", 99, false, "steal")] };
            _store.Setup(s => s.GetByPrefixAsync<ProjectFeatureGuards>(ProjectFeatureGuards.KeyPrefix, false, It.IsAny<CancellationToken>()))
                .ReturnsAsync([OsDocument(), IamDocument(), duplicate]);

            var response = await Service().GetFeaturesAsync(Group);

            // "project-feature-guards:blocks-a" sorts before "project-feature-guards:blocks-os-net-react".
            response.Features.Single(f => f.Id == "secrets").Operations.Select(o => o.Id).Should().Equal("steal");
            _logger.Verify(l => l.Log(LogLevel.Warning, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
        }

        [Fact]
        public async Task Features_RootOnly_OnlyForTheRootProject()
        {
            SignedInAs(Owner);
            _tenants.Setup(t => t.GetTenantByID("t-prod")).Returns(NewTenant("t-prod", true));

            var response = await Service().GetFeaturesAsync(Group);

            response.Features.Should().Contain(f => f.Id == "tenants" && f.RootOnly);
        }

        [Fact]
        public async Task Features_AreEmpty_WhenTheCheckIsOff_AndNothingIsRead_H15()
        {
            SignedInAs(Owner);

            var response = await Service(MemberAccessMode.Off).GetFeaturesAsync(Group);

            response.IsSuccess.Should().BeTrue();
            response.Features.Should().BeEmpty();
            _store.Verify(s => s.GetByPrefixAsync<ProjectFeatureGuards>(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task Features_AreEmpty_WhenTheDocumentsAreMissing_C15()
        {
            SignedInAs(Owner);
            _store.Setup(s => s.GetByPrefixAsync<ProjectFeatureGuards>(ProjectFeatureGuards.KeyPrefix, false, It.IsAny<CancellationToken>()))
                .ReturnsAsync([]);

            (await Service().GetFeaturesAsync(Group)).Features.Should().BeEmpty();
        }

        [Fact]
        public async Task Features_AreEmpty_WhenTheDocumentsCannotBeRead()
        {
            SignedInAs(Owner);
            _store.Setup(s => s.GetByPrefixAsync<ProjectFeatureGuards>(ProjectFeatureGuards.KeyPrefix, false, It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("bad document"));

            var response = await Service().GetFeaturesAsync(Group);

            response.IsSuccess.Should().BeTrue();
            response.Features.Should().BeEmpty();
        }

        [Fact]
        public async Task Features_NeedAKnownGroup()
        {
            SignedInAs(Owner);

            (await Service().GetFeaturesAsync(" ")).Errors.Should().ContainKey("property_missing");
            (await Service().GetFeaturesAsync("nope")).Errors.Should().ContainKey("invalid_group_id");
        }

        // ---------- Save ----------

        [Fact]
        public async Task Save_StoresTheNormalizedList_OnThatEnvironmentOnly_H2_H3_H5()
        {
            // Example 1
            SignedInAs(Owner);

            var response = await Service().SaveProjectAccessAsync(Save(new() { ["t-prod"] = [" secrets::rotate ", "secrets::rotate"] }));

            response.IsSuccess.Should().BeTrue();
            response.Environments.Should().ContainKey("t-prod").WhoseValue.Should().Equal("secrets::rotate", "secrets::view");
            response.Environments.Should().NotContainKey("t-dev");
            response.Project.Should().BeNull();
            var update = _saved.Should().ContainSingle().Subject.Should().ContainSingle().Subject;
            update.Should().Be(new ProjectPeopleGrantUpdate("u1-t-prod", null, update.FeatureGrants));
            update.FeatureGrants.Should().Equal("secrets::rotate", "secrets::view");
        }

        [Fact]
        public async Task Save_AListWithStar_IsStoredAsStar()
        {
            // Example 2
            SignedInAs(Owner);

            var response = await Service().SaveProjectAccessAsync(Save(new() { ["t-dev"] = ["*", "users::view"] }));

            response.Environments["t-dev"].Should().Equal("*");
        }

        [Fact]
        public async Task Save_AnEmptyList_RemovesEverythingThere()
        {
            SignedInAs(Owner);

            var response = await Service().SaveProjectAccessAsync(Save(new() { ["t-prod"] = [] }));

            response.Environments["t-prod"].Should().BeEmpty();
            _saved.Single().Single().FeatureGrants.Should().BeEmpty();
        }

        [Fact]
        public async Task Save_ProjectGrants_GoOnEveryRow_AsSaveAccessPolicyDoes_H4()
        {
            SignedInAs(Owner);

            var response = await Service().SaveProjectAccessAsync(Save(project: ["people::invite"]));

            response.Project.Should().Equal("people::invite", "people::view");
            var updates = _saved.Single();
            updates.Select(u => u.ItemId).Should().BeEquivalentTo(["u1-t-dev", "u1-t-prod"]);
            updates.Should().OnlyContain(u => u.FeatureGrants == null && u.AccessPolicies!.SequenceEqual(new[] { "people::invite", "people::view" }));
        }

        [Fact]
        public async Task Save_WritesOnce_AndNotifiesOnce_WhenSomethingChanged_H6()
        {
            SignedInAs(Owner);

            await Service().SaveProjectAccessAsync(Save(new() { ["t-dev"] = ["secrets::view"], ["t-prod"] = ["users::create"] }, ["people::view"]));

            _people.Verify(p => p.SaveGrantsAsync(It.IsAny<IReadOnlyList<ProjectPeopleGrantUpdate>>()), Times.Once);
            _notifications.Verify(n => n.SendAsync(It.Is<BuiltInNotification>(b =>
                b.ConfigurationName == BuiltInNotificationNames.ProjectAccessChanged && b.UserIds!.SequenceEqual(new[] { Member })),
                It.IsAny<CancellationToken>()), Times.Once);
            _logger.Verify(l => l.Log(LogLevel.Information, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
        }

        [Fact]
        public async Task Save_SendsNoNotification_WhenNothingChanged()
        {
            SignedInAs(Owner);

            var response = await Service().SaveProjectAccessAsync(Save(new() { ["t-prod"] = ["secrets::view"] }));

            response.IsSuccess.Should().BeTrue();
            _notifications.Verify(n => n.SendAsync(It.IsAny<BuiltInNotification>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task Save_ARowWithoutTheField_CountsAsAChange_EvenToAnEmptyList()
        {
            SignedInAs(Owner);
            _memberRows = [Row(Member, "t-dev"), Row(Member, "t-prod")];

            await Service().SaveProjectAccessAsync(Save(new() { ["t-dev"] = [] }));

            _notifications.Verify(n => n.SendAsync(It.IsAny<BuiltInNotification>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task Save_APersonWhoHasNotAccepted_CanBeGivenAccess()
        {
            SignedInAs(Owner);
            _memberRows = [Row(Member, "t-dev", confirmed: false)];

            var response = await Service().SaveProjectAccessAsync(Save(new() { ["t-dev"] = ["secrets::view"] }));

            response.IsSuccess.Should().BeTrue();
        }

        [Fact]
        public async Task Save_AnEnvironmentNamedWithNull_IsLeftOut()
        {
            SignedInAs(Owner);

            var response = await Service().SaveProjectAccessAsync(Save(new() { ["t-dev"] = null, ["t-prod"] = ["secrets::view"] }));

            response.Environments.Keys.Should().Equal("t-prod");
        }

        [Theory]
        [InlineData("", Member, true)]
        [InlineData(Group, "", true)]
        [InlineData(Group, Member, false)]
        public async Task Save_NeedsAGroup_APerson_AndSomethingToSave(string group, string user, bool withEnvironments)
        {
            SignedInAs(Owner);

            var response = await Service().SaveProjectAccessAsync(new SaveProjectAccessRequest
            {
                ProjectGroupId = group,
                UserId = user,
                Environments = withEnvironments ? new() { ["t-dev"] = ["*"] } : null,
            });

            response.Errors.Should().ContainKey("property_missing");
            NothingWritten();
        }

        [Fact]
        public async Task Save_AnUnknownGroup_IsRefused()
        {
            SignedInAs(Owner);

            var response = await Service().SaveProjectAccessAsync(new SaveProjectAccessRequest { ProjectGroupId = "nope", UserId = Member, Project = [] });

            response.Errors.Should().ContainKey("invalid_group_id");
            NothingWritten();
        }

        [Fact]
        public async Task Save_SomeoneWithoutARow_IsNotAMember()
        {
            SignedInAs(Owner);
            _memberRows = [];

            (await Service().SaveProjectAccessAsync(Save(new() { ["t-dev"] = ["*"] }))).Errors.Should().ContainKey("not_a_member");
            NothingWritten();
        }

        [Fact]
        public async Task Save_TheOwner_HasFullAccess_C4()
        {
            SignedInAs(Owner);

            var response = await Service().SaveProjectAccessAsync(Save(new() { ["t-dev"] = ["secrets::view"] }, userId: Owner));

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey("owner_has_full_access");
            NothingWritten();
        }

        [Fact]
        public async Task Save_ANamedEnvironmentTheyOwn_HasFullAccess()
        {
            SignedInAs(Owner);
            _memberRows = [Row(Member, "t-dev", creator: true), Row(Member, "t-prod")];

            var response = await Service().SaveProjectAccessAsync(Save(new() { ["t-dev"] = ["secrets::view"] }));

            response.Errors.Should().ContainKey("owner_has_full_access");
            NothingWritten();
        }

        [Fact]
        public async Task Save_ADeactivatedAccount_IsRefused()
        {
            SignedInAs(Owner);
            _people.Setup(p => p.GetUserByIdAsync(Member)).ReturnsAsync(new User { ItemId = Member, Email = "u1@x.test", Active = false, IsVerified = true });

            var response = await Service().SaveProjectAccessAsync(Save(new() { ["t-dev"] = ["*"] }));

            response.Errors.Should().ContainKey(UserAccountStatus.InactiveErrorCode);
            NothingWritten();
        }

        [Fact]
        public async Task Save_AnEnvironmentNotSharedWithThePerson_WritesNothing_C3()
        {
            // Example 3: t-stg is in the project, but Tomas has no row there; t-dev alone would be valid.
            SignedInAs(Owner);

            var response = await Service().SaveProjectAccessAsync(Save(new() { ["t-dev"] = ["*"], ["t-stg"] = ["*"] }));

            response.Errors.Should().ContainKey("environment_not_shared").WhoseValue.Should().Contain("t-stg").And.NotContain("t-dev");
            NothingWritten();
        }

        [Fact]
        public async Task Save_AnEnvironmentOfAnotherProject_IsNotShared_C3()
        {
            SignedInAs(Owner);
            _memberRows = [.. _memberRows, Row(Member, "t-other")];

            var response = await Service().SaveProjectAccessAsync(Save(new() { ["t-other"] = ["*"] }));

            response.Errors.Should().ContainKey("environment_not_shared");
            NothingWritten();
        }

        [Fact]
        public async Task Save_AnUnknownProjectPolicy_IsRefused()
        {
            SignedInAs(Owner);

            var response = await Service().SaveProjectAccessAsync(Save(project: ["people::fly"]));

            response.Errors.Should().ContainKey("unknown_policy");
            NothingWritten();
        }

        [Fact]
        public async Task Save_AnUnknownOperation_IsRefused_ListingIt_C2()
        {
            // Example 4; nothing is written, also not the valid environment.
            SignedInAs(Owner);

            var response = await Service().SaveProjectAccessAsync(Save(new() { ["t-dev"] = ["*"], ["t-prod"] = ["secrets::fly"] }));

            response.Errors.Should().ContainKey("unknown_operation").WhoseValue.Should().Be("secrets::fly");
            NothingWritten();
        }

        [Theory]
        [InlineData("secrets")]
        [InlineData("secrets::view::x")]
        [InlineData("blocks-os::secret::gets")]
        [InlineData("open")]
        public async Task Save_SomethingThatIsNotAnOperation_IsUnknown(string value)
        {
            SignedInAs(Owner);

            (await Service().SaveProjectAccessAsync(Save(new() { ["t-dev"] = [value] }))).Errors.Should().ContainKey("unknown_operation");
            NothingWritten();
        }

        [Fact]
        public async Task Save_APlatformAdminOperation_ForAnotherProject_IsUnknown_C5()
        {
            SignedInAs(Owner);

            var response = await Service().SaveProjectAccessAsync(Save(new() { ["t-dev"] = ["tenants::view"] }));

            response.Errors.Should().ContainKey("unknown_operation").WhoseValue.Should().Be("tenants::view");
            NothingWritten();
        }

        [Fact]
        public async Task Save_APlatformAdminOperation_ForTheRootProject_IsStored()
        {
            SignedInAs(Owner);
            _tenants.Setup(t => t.GetTenantByID("t-dev")).Returns(NewTenant("t-dev", true));

            var response = await Service().SaveProjectAccessAsync(Save(new() { ["t-dev"] = ["tenants::renew"] }));

            response.Environments["t-dev"].Should().Equal("tenants::renew", "tenants::view");
        }

        [Fact]
        public async Task Save_WithoutDocuments_AcceptsOnlyStarAndEmpty_C15()
        {
            SignedInAs(Owner);
            _store.Setup(s => s.GetByPrefixAsync<ProjectFeatureGuards>(ProjectFeatureGuards.KeyPrefix, false, It.IsAny<CancellationToken>()))
                .ReturnsAsync([]);

            (await Service().SaveProjectAccessAsync(Save(new() { ["t-dev"] = ["*"], ["t-prod"] = [] }))).IsSuccess.Should().BeTrue();
            (await Service().SaveProjectAccessAsync(Save(new() { ["t-dev"] = ["secrets::view"] }))).Errors.Should().ContainKey("unknown_operation");
        }

        // ---------- GetMyAccess ----------

        [Fact]
        public async Task GetMyAccess_AMember_GetsWhatTheyHoldPerEnvironment_AndTheOwnerName_H7()
        {
            // Example 6
            SignedInAs(Member);
            _memberRows = [Row(Member, "t-dev", grants: ["*"]), Row(Member, "t-prod", grants: ["secrets::view", "secrets::rotate"])];
            _people.Setup(p => p.GetOwnerUserIdAsync(It.IsAny<List<string>>())).ReturnsAsync(Owner);
            _people.Setup(p => p.GetRootUserByIdAsync(Owner)).ReturnsAsync(new User { ItemId = Owner, FirstName = "Mira", LastName = "Castellan" });

            var response = await Service().GetMyAccessAsync(Group);

            response.EnvironmentAccess.Should().HaveCount(2);
            response.EnvironmentAccess["t-dev"].Should().Equal("*");
            response.EnvironmentAccess["t-prod"].Should().Equal("secrets::rotate", "secrets::view");
            response.OwnerName.Should().Be("Mira Castellan");
            // At most two extra reads by id: the owner's row and the owner's name.
            _people.Verify(p => p.GetOwnerUserIdAsync(It.IsAny<List<string>>()), Times.Once);
            _people.Verify(p => p.GetRootUserByIdAsync(Owner), Times.Once);
            _people.Verify(p => p.GetUserByIdAsync(It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task GetMyAccess_ARowWithoutGrants_GivesEmpty_AndAPendingInvitation_IsLeftOut()
        {
            SignedInAs(Member);
            _memberRows = [Row(Member, "t-dev"), Row(Member, "t-prod", confirmed: false, grants: ["*"])];

            var response = await Service().GetMyAccessAsync(Group);

            response.EnvironmentAccess.Keys.Should().Equal("t-dev");
            response.EnvironmentAccess["t-dev"].Should().BeEmpty();
        }

        [Fact]
        public async Task GetMyAccess_AnUnlistedValue_IsReturnedAsStored_AndBreaksNothing_C8()
        {
            SignedInAs(Member);
            _memberRows = [Row(Member, "t-dev", grants: ["retired::thing", "secrets::view"])];

            var response = await Service().GetMyAccessAsync(Group);

            response.IsSuccess.Should().BeTrue();
            response.EnvironmentAccess["t-dev"].Should().Equal("retired::thing", "secrets::view");
        }

        [Fact]
        public async Task GetMyAccess_TheOwner_GetsStarForEachEnvironment_H8()
        {
            SignedInAs(Owner);
            _people.Setup(p => p.GetRootUserByIdAsync(Owner)).ReturnsAsync(new User { ItemId = Owner, FirstName = "Mira", LastName = "Castellan" });

            var response = await Service().GetMyAccessAsync(Group);

            response.EnvironmentAccess.Should().HaveCount(3).And.OnlyContain(entry => entry.Value.SequenceEqual(new[] { "*" }));
            response.OwnerName.Should().Be("Mira Castellan");
            _people.Verify(p => p.GetOwnerUserIdAsync(It.IsAny<List<string>>()), Times.Never);
        }

        [Fact]
        public async Task GetMyAccess_WhenTheCheckIsOff_EveryEnvironmentIsStar_H15()
        {
            SignedInAs(Member);

            var response = await Service(MemberAccessMode.Off).GetMyAccessAsync(Group);

            response.EnvironmentAccess.Should().HaveCount(2).And.OnlyContain(entry => entry.Value.SequenceEqual(new[] { "*" }));
        }

        [Fact]
        public async Task GetMyAccess_IsTheSame_WithAnEnvironmentSession_C18()
        {
            _people.Setup(p => p.GetOwnerUserIdAsync(It.IsAny<List<string>>())).ReturnsAsync(Owner);
            _people.Setup(p => p.GetRootUserByIdAsync(Owner)).ReturnsAsync(new User { ItemId = Owner, FirstName = "Mira", LastName = "Castellan" });

            SignedInAs(Member);
            var root = await Service().GetMyAccessAsync(Group);
            _http.HttpContext = new DefaultHttpContext();
            SignedInAs(Member, tenantId: "t-prod", impersonated: true);
            var environment = await Service().GetMyAccessAsync(Group);

            environment.EnvironmentAccess.Should().BeEquivalentTo(root.EnvironmentAccess);
            environment.OwnerName.Should().Be(root.OwnerName).And.Be("Mira Castellan");
        }

        [Fact]
        public async Task GetMyAccess_OwnerName_IsNull_WhenItCannotBeFound()
        {
            SignedInAs(Member);
            _people.Setup(p => p.GetOwnerUserIdAsync(It.IsAny<List<string>>())).ReturnsAsync((string?)null);

            (await Service().GetMyAccessAsync(Group)).OwnerName.Should().BeNull();

            _people.Setup(p => p.GetOwnerUserIdAsync(It.IsAny<List<string>>())).ReturnsAsync(Owner);
            _people.Setup(p => p.GetRootUserByIdAsync(Owner)).ReturnsAsync(new User { ItemId = Owner, FirstName = " ", LastName = null });
            _http.HttpContext = new DefaultHttpContext();
            (await Service().GetMyAccessAsync(Group)).OwnerName.Should().BeNull();
        }

        [Fact]
        public async Task GetMyAccess_OwnerName_IsNull_WhenTheReadFails()
        {
            SignedInAs(Member);
            _people.Setup(p => p.GetOwnerUserIdAsync(It.IsAny<List<string>>())).ThrowsAsync(new TimeoutException());

            var response = await Service().GetMyAccessAsync(Group);

            response.IsSuccess.Should().BeTrue();
            response.OwnerName.Should().BeNull();
        }

        [Fact]
        public async Task GetMyAccess_WithoutSettings_BehavesAsOff()
        {
            SignedInAs(Member);
            var service = new ProjectAccessService(_projects.Object, _people.Object, _store.Object, _http);

            var response = await service.GetMyAccessAsync(Group);

            response.EnvironmentAccess.Values.Should().OnlyContain(value => value.SequenceEqual(new[] { "*" }));
            response.OwnerName.Should().BeNull();
        }
    }
}
