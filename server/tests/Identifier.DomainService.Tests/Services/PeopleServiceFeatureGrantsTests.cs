using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Iam;
using Blocks.TestSupport;
using FluentAssertions;
using Identifier.DomainService.Dtos;
using Identifier.DomainService.Entities;
using Identifier.DomainService.People;
using Identifier.DomainService.Projects;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;

namespace Identifier.DomainService.Tests.Services
{
    /// <summary>
    /// SPEC37 §6.4 (H17, C16, C17): a new membership row that is not an owner's starts with <c>FeatureGrants: []</c>
    /// while the member access check is on, and leaves the field absent while it is <c>Off</c>. Every way a row is
    /// created: an invitation (synchronous and through IAM's reply), a further environment for an accepted member,
    /// and the new owner's row of a transfer.
    /// </summary>
    public class PeopleServiceFeatureGrantsTests
    {
        private readonly Mock<IPeopleRepository> _peopleRepo = new();
        private readonly Mock<IMessageClient> _messageClient = new();
        private readonly Mock<ICacheClient> _cache = new();
        private readonly Mock<IProjectRepository> _projectRepo = new();
        private readonly Mock<ITenants> _tenants = new();
        private readonly List<ProjectPeople> _inserted = [];

        public PeopleServiceFeatureGrantsTests()
        {
            _peopleRepo.Setup(r => r.InsertPeoplesAsync(It.IsAny<List<ProjectPeople>>()))
                       .Callback<List<ProjectPeople>>(rows => _inserted.AddRange(rows))
                       .ReturnsAsync(true);
            _peopleRepo.Setup(r => r.GetProjectByIdAsync(It.IsAny<string>())).ReturnsAsync(NewTenant());
            _cache.Setup(c => c.AddStringValueAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<long>())).ReturnsAsync(true);
        }

        private PeopleService Service(MemberAccessMode? mode)
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { { "FrontendRuntime:BLOCKS_OS_URL", "https://console.blocks.dev" } })
                .Build();
            return new PeopleService(
                Mock.Of<ILogger<PeopleService>>(), _peopleRepo.Object,
                new PeopleInvitationMessenger(Mock.Of<ILogger<PeopleInvitationMessenger>>(), _messageClient.Object, configuration),
                _cache.Object, _projectRepo.Object, _tenants.Object, TestTenantDbKeys.NoKey(),
                notificationSender: null,
                memberAccessSettings: mode is null ? null : new MemberAccessSettings(mode.Value, "test"));
        }

        private static Tenant NewTenant() => new()
        {
            DbConnectionString = "mongodb://x",
            JwtTokenParameters = new JwtTokenParameters { IssueDate = System.DateTime.UtcNow, PrivateCertificatePassword = "pwd" },
            TenantId = "t1",
            Name = "Proj",
            Applications = new List<Applications>()
        };

        private static InviteRequest Invite(string tenantId) => new()
        {
            GroupId = "grp",
            Invitations = new Dictionary<string, List<EnviromentDetails>>
            {
                { "invitee@x.com", new List<EnviromentDetails> { new() { TenantId = tenantId } } }
            }
        };

        private void ExistingUser(List<ProjectPeople> rows)
        {
            _projectRepo.Setup(r => r.GetProjectIdsByGroupId("grp")).ReturnsAsync(new List<string> { "t1", "t2" });
            _peopleRepo.Setup(r => r.GetUsersByEmailAsync(It.IsAny<List<string>>()))
                       .ReturnsAsync(new List<User> { new() { ItemId = "u2", Email = "invitee@x.com", FirstName = "Inv", Active = true, IsVerified = true } });
            _peopleRepo.Setup(r => r.GetProjectPeoplesAsync("u2", It.IsAny<List<string>>())).ReturnsAsync(rows);
        }

        [Theory]
        [InlineData(MemberAccessMode.Audit)]
        [InlineData(MemberAccessMode.Enforce)]
        public async Task Invitation_WhileTheCheckIsOn_StartsWithNothing_H17(MemberAccessMode mode)
        {
            using var _ = new BlocksTestContext(userName: "owner@x.com");
            ExistingUser([]);

            var response = await Service(mode).InvitePeoplesAsync(Invite("t1"));

            response.IsSuccess.Should().BeTrue();
            _inserted.Should().ContainSingle();
            _inserted[0].FeatureGrants.Should().NotBeNull().And.BeEmpty();
        }

        [Theory]
        [InlineData(MemberAccessMode.Off)]
        [InlineData(null)]
        public async Task Invitation_WhileTheCheckIsOff_LeavesTheFieldAbsent_C16(MemberAccessMode? mode)
        {
            using var _ = new BlocksTestContext(userName: "owner@x.com");
            ExistingUser([]);

            var response = await Service(mode).InvitePeoplesAsync(Invite("t1"));

            response.IsSuccess.Should().BeTrue();
            _inserted.Should().ContainSingle();
            _inserted[0].FeatureGrants.Should().BeNull();
        }

        [Fact]
        public async Task FurtherEnvironment_ForAnAcceptedMember_StartsWithNothing_AndCopiesNoGrants_C17()
        {
            using var _ = new BlocksTestContext(userName: "owner@x.com");
            ExistingUser([new() { TenantId = "t1", IsInvitationConfirmed = true, AccessPolicies = ["people::view"], FeatureGrants = ["*"] }]);

            var response = await Service(MemberAccessMode.Enforce).InvitePeoplesAsync(Invite("t2"));

            response.IsSuccess.Should().BeTrue();
            var row = _inserted.Should().ContainSingle().Subject;
            row.TenantId.Should().Be("t2");
            row.FeatureGrants.Should().NotBeNull().And.BeEmpty();
            // Project page grants stay group-wide, as before.
            row.AccessPolicies.Should().Equal("people::view");
        }

        [Theory]
        [InlineData(MemberAccessMode.Audit, true)]
        [InlineData(MemberAccessMode.Off, false)]
        public async Task InvitationThroughIam_FollowsTheMode_H17_C16(MemberAccessMode mode, bool expectEmpty)
        {
            using var _ = new BlocksTestContext();
            _peopleRepo.Setup(r => r.GetUserByIdAsync("u1")).ReturnsAsync(new User { ItemId = "u1", Email = "u@x.com" });

            var result = await Service(mode).SendProjectInvitationToNewUser(new CreateUserByEmailPostEvent
            {
                UserId = "u1",
                TenantId = "t1",
                Key = "k1",
                EventType = Identifier.DomainService.Shared.IdentifierConstants.ProjectPeopleInvitationMailPurpose
            });

            result.Should().BeTrue();
            var row = _inserted.Should().ContainSingle().Subject;
            if (expectEmpty) row.FeatureGrants.Should().NotBeNull().And.BeEmpty();
            else row.FeatureGrants.Should().BeNull();
        }

        [Fact]
        public async Task TransferOwnership_TheNewOwnersRow_NeverGetsTheField()
        {
            using var _ = new BlocksTestContext(userId: "owner-id", userName: "owner@x.com");
            _peopleRepo.Setup(r => r.GetUserByEmailAsync("new@x.com")).ReturnsAsync(new User { ItemId = "u2", Email = "new@x.com" });
            _projectRepo.Setup(r => r.GetProjectIdsByGroupId("grp")).ReturnsAsync(new List<string> { "t1" });
            _peopleRepo.Setup(r => r.GetProjectPeoplesAsync("owner-id", It.IsAny<List<string>>()))
                       .ReturnsAsync(new List<ProjectPeople> { new() { ItemId = "o1", TenantId = "t1", IsCreator = true } });
            _peopleRepo.Setup(r => r.GetProjectPeopleByTenantIdAndUserIdAsync("t1", "u2")).ReturnsAsync((ProjectPeople?)null);
            _peopleRepo.Setup(r => r.UpdateProjectPeopleOwnerShipAsync(It.IsAny<List<string>>(), It.IsAny<bool>())).ReturnsAsync(true);
            _peopleRepo.Setup(r => r.DemoteOwnerRowsAsync(It.IsAny<List<string>>())).ReturnsAsync(true);
            _tenants.Setup(t => t.GetTenantByID(It.IsAny<string>())).Returns(NewTenant());
            _tenants.Setup(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>())).Returns(Task.CompletedTask);

            var response = await Service(MemberAccessMode.Enforce).TransferOwnershipAsync(new TransferOwnershipRequest
            {
                TenantGroupId = "grp",
                TransferToUserEmail = "new@x.com"
            });

            response.IsSuccess.Should().BeTrue();
            var row = _inserted.Should().ContainSingle().Subject;
            row.IsCreator.Should().BeTrue();
            row.FeatureGrants.Should().BeNull();
        }
    }
}
