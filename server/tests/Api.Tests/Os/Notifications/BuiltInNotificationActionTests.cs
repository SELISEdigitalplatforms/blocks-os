using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Iam;
using Blocks.Genesis.Entities.Os;
using Blocks.Genesis.Notifications;
using Blocks.Secrets;
using Api.Controllers.Os;
using Blocks.Lmt.Models.ColdRestore;
using Blocks.Lmt.Models.Shared;
using Blocks.Lmt.Repositories.ColdRestore;
using Blocks.Lmt.Repositories.Shared;
using Blocks.Lmt.Services.ArchiveAndDelete;
using Blocks.Lmt.Services.ColdRestore;
using Identifier.DomainService.Access.Services;
using Identifier.DomainService.Access;
using Identifier.DomainService.Certificate;
using Identifier.DomainService.Dtos;
using Identifier.DomainService.Entities;
using Identifier.DomainService.Migration;
using Identifier.DomainService.Migration.Services;
using Identifier.DomainService.People;
using Identifier.DomainService.Projects;
using Identifier.DomainService.Shared;
using Identifier.DomainService.Shared.Certificates;
using Identifier.DomainService.Shared.Services;
using FluentAssertions;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Blocks.Notifications;
using Blocks.DataAccess.Notifications;
using Blocks.TestSupport;

namespace Api.Tests.Os.Notifications
{
    // ── os-project-member-removed, os-project-ownership-transferred ─────────────────────────

    public class PeopleNotificationTests
    {
        private readonly Mock<IPeopleRepository> _peopleRepo = new();
        private readonly Mock<IProjectRepository> _projectRepo = new();
        private readonly Mock<ITenants> _tenants = new();
        private readonly RecordingSender _sender = new();

        private PeopleService Service(IBuiltInNotificationSender? sender = null) => new(
            Mock.Of<ILogger<PeopleService>>(), _peopleRepo.Object, Mock.Of<IPeopleInvitationMessenger>(),
            Mock.Of<ICacheClient>(), _projectRepo.Object, _tenants.Object, Blocks.TestSupport.TestTenantDbKeys.NoKey(),
            sender ?? _sender);

        private void GivenRemovable(bool removed = true)
        {
            _projectRepo.Setup(r => r.GetProjectIdsByGroupId("grp")).ReturnsAsync(["t1", "t2"]);
            _peopleRepo.Setup(r => r.GetUsersByEmailAsync(It.IsAny<List<string>>()))
                       .ReturnsAsync([new User { ItemId = "removed-user", Email = "user@x.com" }]);
            _peopleRepo.Setup(r => r.RemovePeoplesAsync("user@x.com", It.IsAny<List<string>>())).ReturnsAsync(removed);
        }

        private static RemoveAccessRequest Remove() => new() { GroupId = "grp", Email = "user@x.com", TenantIds = ["t1"] };

        [Fact]
        public async Task Removing_a_member_tells_the_removed_user()
        {
            using var _ = new BlocksTestContext(userId: "owner");
            GivenRemovable();

            var response = await Service().RemoveAccessFromProjectAsync(Remove());

            response.IsSuccess.Should().BeTrue();
            var sent = _sender.Single(BuiltInNotificationNames.ProjectMemberRemoved);
            RecordingSender.Recipients(sent).Should().Equal("removed-user");
            sent.Ids["tenantGroupId"].Should().Be("grp");
            sent.Ids["projectKeys"].Should().Be("t1");
            sent.Ids.Values.Should().NotContain("user@x.com", "an email is not sent in the payload");
        }

        [Fact]
        public async Task Nothing_is_sent_when_the_remove_wrote_nothing()
        {
            using var _ = new BlocksTestContext();
            GivenRemovable(removed: false);

            await Service().RemoveAccessFromProjectAsync(Remove());

            _sender.Sent.Should().BeEmpty();
        }

        [Fact]
        public async Task Nothing_is_sent_when_the_user_does_not_exist()
        {
            using var _ = new BlocksTestContext();
            _projectRepo.Setup(r => r.GetProjectIdsByGroupId("grp")).ReturnsAsync(["t1"]);
            _peopleRepo.Setup(r => r.GetUsersByEmailAsync(It.IsAny<List<string>>())).ReturnsAsync([]);

            await Service().RemoveAccessFromProjectAsync(Remove());

            _sender.Sent.Should().BeEmpty();
        }

        [Fact]
        public async Task A_failing_notifier_does_not_fail_the_remove()
        {
            using var _ = new BlocksTestContext();
            GivenRemovable();

            var response = await Service(FailingNotifier.Sender()).RemoveAccessFromProjectAsync(Remove());

            response.IsSuccess.Should().BeTrue();
        }

        private void GivenTransferable()
        {
            _peopleRepo.Setup(r => r.GetUserByEmailAsync("new@x.com")).ReturnsAsync(new User { ItemId = "new-owner", Email = "new@x.com" });
            _projectRepo.Setup(r => r.GetProjectIdsByGroupId("grp")).ReturnsAsync(["t1"]);
            _peopleRepo.Setup(r => r.GetProjectPeoplesAsync("old-owner", It.IsAny<List<string>>()))
                       .ReturnsAsync([new ProjectPeople { ItemId = "row-1", UserId = "old-owner", TenantId = "t1", IsCreator = true }]);
            _peopleRepo.Setup(r => r.UpdateProjectPeopleOwnerShipAsync(It.IsAny<List<string>>(), It.IsAny<bool>())).ReturnsAsync(true);
            _peopleRepo.Setup(r => r.GetProjectPeopleByTenantIdAndUserIdAsync("t1", "new-owner")).ReturnsAsync((ProjectPeople?)null);
            _peopleRepo.Setup(r => r.InsertPeoplesAsync(It.IsAny<List<ProjectPeople>>())).ReturnsAsync(true);
            _tenants.Setup(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>())).Returns(Task.CompletedTask);
        }

        [Fact]
        public async Task Transferring_ownership_tells_the_old_and_the_new_owner()
        {
            using var _ = new BlocksTestContext(userId: "old-owner", userName: "owner@x.com");
            GivenTransferable();

            var response = await Service().TransferOwnershipAsync(new TransferOwnershipRequest { TenantGroupId = "grp", TransferToUserEmail = "new@x.com" });

            response.IsSuccess.Should().BeTrue();
            var sent = _sender.Single(BuiltInNotificationNames.ProjectOwnershipTransferred);
            RecordingSender.Recipients(sent).Should().BeEquivalentTo("old-owner", "new-owner");
            sent.Ids["previousOwnerId"].Should().Be("old-owner");
            sent.Ids["newOwnerId"].Should().Be("new-owner");
            sent.TenantId.Should().BeNull("the caller's tenant is used");
        }

        [Fact]
        public async Task A_refused_transfer_sends_nothing()
        {
            using var _ = new BlocksTestContext(userId: "old-owner", userName: "new@x.com");
            GivenTransferable();

            var response = await Service().TransferOwnershipAsync(new TransferOwnershipRequest { TenantGroupId = "grp", TransferToUserEmail = "new@x.com" });

            response.IsSuccess.Should().BeFalse();
            _sender.Sent.Should().BeEmpty();
        }
    }

    // ── os-project-access-changed ───────────────────────────────────────────────────────────

    public class ProjectAccessNotificationTests
    {
        private readonly Mock<IProjectRepository> _projectRepo = new();
        private readonly Mock<IPeopleRepository> _peopleRepo = new();
        private readonly RecordingSender _sender = new();

        private ProjectAccessService Service() => new(
            _projectRepo.Object, _peopleRepo.Object, Mock.Of<IKeyValueStore>(), Mock.Of<IHttpContextAccessor>(), _sender);

        private void GivenMember()
        {
            _projectRepo.Setup(r => r.GetProjectIdsByGroupId("grp")).ReturnsAsync(["t1"]);
            _peopleRepo.Setup(r => r.GetProjectPeoplesAsync("member", It.IsAny<List<string>>()))
                       .ReturnsAsync([new ProjectPeople { ItemId = "row-1", UserId = "member", TenantId = "t1" }]);
            _peopleRepo.Setup(r => r.UpdateAccessPoliciesAsync(It.IsAny<List<string>>(), It.IsAny<List<string>>())).ReturnsAsync(true);
        }

        [Fact]
        public async Task Saving_access_tells_the_member_whose_grants_changed()
        {
            using var _ = new BlocksTestContext(userId: "owner");
            GivenMember();

            var response = await Service().SaveAccessPolicyAsync(new SaveAccessPolicyRequest { ProjectGroupId = "grp", UserId = "member" });

            response.IsSuccess.Should().BeTrue();
            var sent = _sender.Single(BuiltInNotificationNames.ProjectAccessChanged);
            RecordingSender.Recipients(sent).Should().Equal("member");
            sent.Ids["projectGroupId"].Should().Be("grp");
        }

        [Fact]
        public async Task An_unknown_policy_is_refused_and_sends_nothing()
        {
            using var _ = new BlocksTestContext(userId: "owner");
            GivenMember();

            var response = await Service().SaveAccessPolicyAsync(new SaveAccessPolicyRequest
            {
                ProjectGroupId = "grp", UserId = "member", AccessPolicies = ["nope::view"]
            });

            response.IsSuccess.Should().BeFalse();
            _sender.Sent.Should().BeEmpty();
            _peopleRepo.Verify(r => r.UpdateAccessPoliciesAsync(It.IsAny<List<string>>(), It.IsAny<List<string>>()), Times.Never);
        }

        [Fact]
        public async Task An_inactive_member_is_refused_and_nothing_is_written()
        {
            using var _ = new BlocksTestContext(userId: "owner");
            GivenMember();
            _peopleRepo.Setup(r => r.GetUserByIdAsync("member")).ReturnsAsync(new User
            {
                ItemId = "member", Email = "member@x.com", Active = false, IsVerified = true, Status = UserLifecycleStatus.Disabled
            });

            var response = await Service().SaveAccessPolicyAsync(new SaveAccessPolicyRequest { ProjectGroupId = "grp", UserId = "member" });

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey(UserAccountStatus.InactiveErrorCode);
            _sender.Sent.Should().BeEmpty();
            _peopleRepo.Verify(r => r.UpdateAccessPoliciesAsync(It.IsAny<List<string>>(), It.IsAny<List<string>>()), Times.Never);
        }

        [Fact]
        public async Task A_pending_invitee_can_still_be_given_access()
        {
            using var _ = new BlocksTestContext(userId: "owner");
            GivenMember();
            _peopleRepo.Setup(r => r.GetUserByIdAsync("member")).ReturnsAsync(new User { ItemId = "member", Active = false, IsVerified = false });

            var response = await Service().SaveAccessPolicyAsync(new SaveAccessPolicyRequest { ProjectGroupId = "grp", UserId = "member" });

            response.IsSuccess.Should().BeTrue();
        }

        [Fact]
        public async Task A_non_member_is_refused_and_sends_nothing()
        {
            using var _ = new BlocksTestContext(userId: "owner");
            _projectRepo.Setup(r => r.GetProjectIdsByGroupId("grp")).ReturnsAsync(["t1"]);
            _peopleRepo.Setup(r => r.GetProjectPeoplesAsync("stranger", It.IsAny<List<string>>())).ReturnsAsync([]);

            var response = await Service().SaveAccessPolicyAsync(new SaveAccessPolicyRequest { ProjectGroupId = "grp", UserId = "stranger" });

            response.IsSuccess.Should().BeFalse();
            _sender.Sent.Should().BeEmpty();
        }
    }

    // ── os-custom-domain-status ─────────────────────────────────────────────────────────────

    public class DomainStatusNotificationTests
    {
        private readonly Mock<IDomainManagementService> _service = new();
        private readonly RecordingSender _sender = new();

        private DomainController Controller(IBuiltInNotificationSender? sender = null, Stream? body = null)
        {
            var http = new DefaultHttpContext();
            if (body is not null) http.Response.Body = body;
            return new DomainController(_service.Object, Mock.Of<ICustomDomainCertificateService>(), NullLogger<DomainController>.Instance, sender ?? _sender)
            {
                ControllerContext = new ControllerContext { HttpContext = http }
            };
        }

        [Theory]
        [InlineData(true, "domain-setup-finished")]
        [InlineData(false, "domain-setup-failed")]
        public async Task Configure_tells_the_caller_how_it_ended(bool success, string eventName)
        {
            using var _ = new BlocksTestContext(userId: "requester");
            _service.Setup(s => s.ConfigureDomainAsync(It.IsAny<ConfigureDomainRequest>()))
                    .ReturnsAsync(new BaseResponse { IsSuccess = success });

            var result = await Controller().Configure(new ConfigureDomainRequest { CookieDomain = "app.example.com" });

            result.IsSuccess.Should().Be(success);
            var sent = _sender.Single(BuiltInNotificationNames.CustomDomainStatus);
            sent.Event.Should().Be(eventName);
            sent.IsSuccess.Should().Be(success);
            sent.Ids["domain"].Should().Be("app.example.com");
            RecordingSender.Recipients(sent).Should().Equal("requester");
        }

        [Fact]
        public async Task A_missing_domain_is_refused_and_sends_nothing()
        {
            using var _ = new BlocksTestContext();

            await Controller().Configure(new ConfigureDomainRequest { CookieDomain = " " });

            _sender.Sent.Should().BeEmpty();
        }

        [Fact]
        public async Task The_stream_sends_the_final_result_from_its_background_run()
        {
            using var _ = new BlocksTestContext(userId: "requester");
            _service.Setup(s => s.ConfigureDomainWithProgressAsync(It.IsAny<ConfigureDomainRequest>(), It.IsAny<Func<DomainSetupProgress, Task>>()))
                    .ThrowsAsync(new InvalidOperationException("boom"));

            await Controller(body: new MemoryStream()).ConfigureStream(new ConfigureDomainRequest { CookieDomain = "app.example.com" });
            await _sender.FirstSend.WaitAsync(TimeSpan.FromSeconds(10));

            var sent = _sender.Single(BuiltInNotificationNames.CustomDomainStatus);
            sent.IsSuccess.Should().BeFalse();
            sent.Description.Should().NotContain("boom", "error text is not sent");
        }

        [Fact]
        public async Task A_failing_notifier_does_not_fail_configure()
        {
            using var _ = new BlocksTestContext(userId: "requester");
            _service.Setup(s => s.ConfigureDomainAsync(It.IsAny<ConfigureDomainRequest>())).ReturnsAsync(new BaseResponse { IsSuccess = true });

            var result = await Controller(FailingNotifier.Sender()).Configure(new ConfigureDomainRequest { CookieDomain = "app.example.com" });

            result.IsSuccess.Should().BeTrue();
        }
    }
}
