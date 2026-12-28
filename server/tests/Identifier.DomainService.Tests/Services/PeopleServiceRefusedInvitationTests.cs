using Blocks.Genesis;
using Blocks.Genesis.Entities.Iam;
using Blocks.Notifications;
using Blocks.TestSupport;
using FluentAssertions;
using Identifier.DomainService.Dtos;
using Identifier.DomainService.Entities;
using Identifier.DomainService.People;
using Identifier.DomainService.Projects;
using Identifier.DomainService.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;

namespace Identifier.DomainService.Tests.Services
{
    /// <summary>IAM refuses to create the invited account (#555): the inviter, or the owners, are told in the console.</summary>
    public class PeopleServiceRefusedInvitationTests
    {
        private const string RolesKey = "invitation-roles:new@x.com";

        private readonly Mock<IPeopleRepository> _peopleRepo = new();
        private readonly Mock<IMessageClient> _messageClient = new();
        private readonly Mock<ICacheClient> _cache = new();
        private readonly Mock<IBuiltInNotificationSender> _notifications = new();
        private readonly Mock<IProjectRepository> _projectRepo = new();
        private readonly List<BuiltInNotification> _sent = [];

        public PeopleServiceRefusedInvitationTests()
        {
            _notifications.Setup(n => n.SendAsync(It.IsAny<BuiltInNotification>(), It.IsAny<CancellationToken>()))
                .Callback<BuiltInNotification, CancellationToken>((n, _) => _sent.Add(n))
                .ReturnsAsync(true);
            Environment("t1", "dev");
            Environment("t2", "stg");
            _peopleRepo.Setup(r => r.GetProjectPeoplesAsync(It.IsAny<string>(), It.IsAny<List<string>>())).ReturnsAsync([]);
            Rows("inviter", new ProjectPeople { TenantId = "t1", IsInvitationConfirmed = true });
            _peopleRepo.Setup(r => r.GetOwnerUserIdAsync(It.IsAny<List<string>>())).ReturnsAsync("owner");
        }

        private void Environment(string tenantId, string environment, string group = "grp") =>
            _peopleRepo.Setup(r => r.GetProjectByIdAsync(tenantId)).ReturnsAsync(new Tenant
            {
                TenantId = tenantId,
                TenantGroupId = group,
                Name = "Webshop",
                Environment = environment,
                DbConnectionString = "mongodb://x",
                JwtTokenParameters = new JwtTokenParameters { IssueDate = DateTime.UtcNow, PrivateCertificatePassword = "pwd" },
                Applications = [],
            });

        private void Rows(string userId, params ProjectPeople[] rows) =>
            _peopleRepo.Setup(r => r.GetProjectPeoplesAsync(userId, It.IsAny<List<string>>())).ReturnsAsync([.. rows]);

        private PeopleService Service()
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { { "FrontendRuntime:BLOCKS_OS_URL", "https://console.example" } })
                .Build();
            return new PeopleService(
                Mock.Of<ILogger<PeopleService>>(), _peopleRepo.Object,
                new PeopleInvitationMessenger(Mock.Of<ILogger<PeopleInvitationMessenger>>(), _messageClient.Object, configuration),
                _cache.Object, _projectRepo.Object, Mock.Of<ITenants>(), TestTenantDbKeys.NoKey(), _notifications.Object);
        }

        private static CreateUserByEmailPostEvent Refused(string? reason = "email_not_allowed") => new()
        {
            UserId = "",
            Key = "",
            TenantId = "t1;t2",
            EventType = IdentifierConstants.ProjectPeopleInvitationMailPurpose,
            Success = false,
            FailureReason = reason,
            Email = "new@x.com",
            RequestedByUserId = "inviter",
        };

        [Fact]
        public async Task The_request_to_IAM_asks_for_a_refusal_and_names_the_inviter()
        {
            using var _ = new BlocksTestContext(userId: "inviter", userName: "owner@x.com");
            _projectRepo.Setup(r => r.GetProjectIdsByGroupId("grp")).ReturnsAsync(["t1"]);
            _peopleRepo.Setup(r => r.GetUsersByEmailAsync(It.IsAny<List<string>>())).ReturnsAsync([]);
            CreateUserByEmailEvent? request = null;
            _messageClient.Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<CreateUserByEmailEvent>>()))
                .Callback<ConsumerMessage<CreateUserByEmailEvent>>(c => request = c.Payload)
                .Returns(Task.CompletedTask);

            await Service().InvitePeoplesAsync(new InviteRequest
            {
                GroupId = "grp",
                Invitations = new Dictionary<string, List<EnviromentDetails>> { { "new@x.com", [new() { TenantId = "t1" }] } },
            });

            request.Should().NotBeNull();
            request!.ReportFailure.Should().BeTrue();
            request.RequestedByUserId.Should().Be("inviter");
        }

        [Theory]
        [InlineData("too_many_permissions", "The new account would get more access than the person who invited them may give.")]
        [InlineData("email_not_allowed", "This email address is not allowed to have an account.")]
        [InlineData("signup_policy_not_met", "This email address does not meet the sign-up rules.")]
        [InlineData("a_reason_added_later", "The account could not be created.")]
        [InlineData(null, "The account could not be created.")]
        public async Task The_inviter_is_told_the_address_the_project_and_a_plain_reason(string? reason, string text)
        {
            var result = await Service().SendProjectInvitationToNewUser(Refused(reason));

            result.Should().BeFalse();
            var notification = _sent.Should().ContainSingle().Subject;
            notification.UserIds.Should().Equal("inviter");
            notification.ConfigurationName.Should().Be(BuiltInNotificationNames.ProjectAccessChanged);
            notification.Event.Should().Be("project-invitation-refused");
            notification.IsSuccess.Should().BeFalse();
            notification.Title.Should().Be("Invitation not sent");
            notification.Description.Should().Be($"new@x.com could not be invited to Webshop (dev, stg). {text}");
            notification.Ids["projectGroupId"].Should().Be("grp");
            _peopleRepo.Verify(r => r.InsertPeoplesAsync(It.IsAny<List<ProjectPeople>>()), Times.Never);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("a-stranger")]
        [InlineData("not-accepted")]
        public async Task The_owners_are_told_when_the_inviter_is_missing_or_not_a_member(string? inviter)
        {
            Rows("not-accepted", new ProjectPeople { TenantId = "t1" });
            _peopleRepo.Setup(r => r.GetOwnerUserIdAsync(It.Is<List<string>>(l => l.Contains("t2")))).ReturnsAsync("owner-2");
            var refused = Refused();
            refused.RequestedByUserId = inviter;

            await Service().SendProjectInvitationToNewUser(refused);

            _sent.Should().ContainSingle().Which.UserIds.Should().Equal("owner", "owner-2");
        }

        [Fact]
        public async Task An_environment_that_is_gone_or_of_another_project_is_not_named()
        {
            _peopleRepo.Setup(r => r.GetProjectByIdAsync("gone")).ReturnsAsync((Tenant?)null!);
            Environment("other", "prod", group: "another-project");
            var refused = Refused();
            refused.TenantId = "gone;t1;other";

            await Service().SendProjectInvitationToNewUser(refused);

            var notification = _sent.Should().ContainSingle().Subject;
            notification.Description.Should().StartWith("new@x.com could not be invited to Webshop (dev).");
            notification.Ids["projectKeys"].Should().Be("t1");
        }

        [Fact]
        public async Task Nothing_is_sent_when_no_environment_is_left()
        {
            _peopleRepo.Setup(r => r.GetProjectByIdAsync(It.IsAny<string>())).ReturnsAsync((Tenant?)null!);

            await Service().SendProjectInvitationToNewUser(Refused());

            _sent.Should().BeEmpty();
        }

        [Fact]
        public async Task An_answer_for_another_purpose_or_without_an_address_tells_nobody()
        {
            var otherPurpose = Refused();
            otherPurpose.EventType = "some-other-purpose";
            var withoutAddress = Refused();
            withoutAddress.Email = null;

            (await Service().SendProjectInvitationToNewUser(otherPurpose)).Should().BeFalse();
            (await Service().SendProjectInvitationToNewUser(withoutAddress)).Should().BeFalse();

            _sent.Should().BeEmpty();
            _cache.Verify(c => c.RemoveKeyAsync(It.IsAny<string>()), Times.Never);
        }

        [Theory]
        [InlineData("""{"t1":["admin"],"t2":[]}""", true)]
        [InlineData("""{"t9":["admin"]}""", false)] // a newer invitation of the same person to another project
        [InlineData(null, false)]
        public async Task The_roles_kept_for_the_refused_invitation_are_dropped(string? cached, bool dropped)
        {
            _cache.Setup(c => c.GetStringValueAsync(RolesKey)).ReturnsAsync(cached!);

            await Service().SendProjectInvitationToNewUser(Refused());

            _cache.Verify(c => c.RemoveKeyAsync(RolesKey), dropped ? Times.Once : Times.Never);
        }
    }
}
