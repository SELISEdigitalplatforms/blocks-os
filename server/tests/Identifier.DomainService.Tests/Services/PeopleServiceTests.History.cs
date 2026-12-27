using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Iam;
using Blocks.TestSupport;
using FluentAssertions;
using Identifier.DomainService.Access.History;
using Identifier.DomainService.Dtos;
using Identifier.DomainService.Entities;
using Identifier.DomainService.People;
using Identifier.DomainService.Shared;
using Microsoft.Extensions.Logging;
using Moq;

namespace Identifier.DomainService.Tests.Services
{
    /// <summary>SPEC38 §6.2: the entries the People writers add to the access history, and those they never add.</summary>
    public partial class PeopleServiceTests
    {
        private readonly List<ProjectAccessAudit> _recorded = [];
        private int _recordCalls;

        private PeopleService HistoryService(IProjectAccessHistory? history = null, MemberAccessMode mode = MemberAccessMode.Off)
        {
            var recorder = new Mock<IProjectAccessHistory>();
            recorder.Setup(h => h.RecordAsync(It.IsAny<IReadOnlyCollection<ProjectAccessAudit>>()))
                .Callback((IReadOnlyCollection<ProjectAccessAudit> entries) => { _recordCalls++; _recorded.AddRange(entries); })
                .Returns(Task.CompletedTask);
            return new PeopleService(
                _logger.Object, _peopleRepo.Object,
                new PeopleInvitationMessenger(Mock.Of<ILogger<PeopleInvitationMessenger>>(), _messageClient.Object, _configuration),
                _cache.Object, _projectRepo.Object, _tenants.Object, TestTenantDbKeys.NoKey(),
                memberAccessSettings: new MemberAccessSettings(mode, "test"),
                accessHistory: history ?? recorder.Object);
        }

        private static InviteRequest Invite(params (string Email, string TenantId)[] invitations) => new()
        {
            GroupId = "grp",
            Invitations = invitations
                .GroupBy(i => i.Email)
                .ToDictionary(g => g.Key, g => g.Select(i => new EnviromentDetails { TenantId = i.TenantId }).ToList()),
        };

        private void InviteSetup(List<User> users, Dictionary<string, List<ProjectPeople>> rows)
        {
            _projectRepo.Setup(r => r.GetProjectIdsByGroupId("grp")).ReturnsAsync(new List<string> { "t1", "t2" });
            _peopleRepo.Setup(r => r.GetUsersByEmailAsync(It.IsAny<List<string>>()))
                .ReturnsAsync((List<string> emails) => users.Where(u => emails.Contains(u.Email)).ToList());
            _peopleRepo.Setup(r => r.GetProjectPeoplesAsync(It.IsAny<string>(), It.IsAny<List<string>>()))
                .ReturnsAsync((string userId, List<string> _) => rows.TryGetValue(userId, out var list) ? list : new List<ProjectPeople>());
            _peopleRepo.Setup(r => r.GetProjectByIdAsync(It.IsAny<string>())).ReturnsAsync(NewTenant());
            _peopleRepo.Setup(r => r.InsertPeoplesAsync(It.IsAny<List<ProjectPeople>>())).ReturnsAsync(true);
            _cache.Setup(c => c.AddStringValueAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<long>())).ReturnsAsync(true);
        }

        private static User ActiveUser(string id, string email) => new() { ItemId = id, Email = email, Active = true, IsVerified = true };

        // ---------- Invited (in the request) ----------

        [Fact]
        public async Task History_AnInvitation_WritesOneInvitedEntryPerPerson_InOneInsert_H3()
        {
            using var _ = new BlocksTestContext(userId: "mira", userName: "owner@x.com");
            InviteSetup([ActiveUser("u2", "a@x.com"), ActiveUser("u3", "b@x.com")], []);

            var response = await HistoryService(mode: MemberAccessMode.Audit).InvitePeoplesAsync(Invite(("a@x.com", "t1"), ("b@x.com", "t1"), ("b@x.com", "t2")));

            response.IsSuccess.Should().BeTrue();
            _recordCalls.Should().Be(1, "an invitation of several people adds one bulk insert");
            _recorded.Should().HaveCount(2);
            _recorded.Should().OnlyContain(e => e.Kind == ProjectAccessChangeKinds.Invited && e.TenantGroupId == "grp"
                && e.ChangedBy!.UserId == "mira" && !e.AlreadyMember);
            var b = _recorded.Single(e => e.UserId == "u3");
            b.Email.Should().Be("b@x.com");
            b.Environments.Select(e => e.TenantId).Should().BeEquivalentTo(["t1", "t2"]);
            b.Environments.Should().OnlyContain(e => e.Before == null && e.After != null && e.After.Count == 0, "the new rows start with no menus");
        }

        [Fact]
        public async Task History_AddingSomeoneToAFurtherEnvironment_IsAlreadyAMember_E9()
        {
            using var _ = new BlocksTestContext(userId: "mira", userName: "owner@x.com");
            InviteSetup([ActiveUser("u2", "tomas@x.com")],
                new() { ["u2"] = [new ProjectPeople { ItemId = "r1", UserId = "u2", TenantId = "t1", IsInvitationConfirmed = true }] });

            await HistoryService().InvitePeoplesAsync(Invite(("tomas@x.com", "t2")));

            var entry = _recorded.Should().ContainSingle().Subject;
            entry.AlreadyMember.Should().BeTrue();
            entry.Environments.Single().TenantId.Should().Be("t2");
            entry.Environments.Single().After.Should().BeNull("the field stays absent while the check is Off");
        }

        [Fact]
        public async Task History_AnInvitationThatCreatesNoRow_WritesNothing_C4()
        {
            using var _ = new BlocksTestContext(userId: "mira", userName: "owner@x.com");
            InviteSetup([ActiveUser("u2", "tomas@x.com")],
                new() { ["u2"] = [new ProjectPeople { ItemId = "r1", UserId = "u2", TenantId = "t1", IsInvitationConfirmed = true }] });

            // Already in t1; and a person without an account is written later, by the Worker.
            await HistoryService().InvitePeoplesAsync(Invite(("tomas@x.com", "t1"), ("leo@x.com", "t1")));

            _recordCalls.Should().Be(0);
        }

        [Fact]
        public async Task History_AFailingInsert_KeepsTheInvitation_C3()
        {
            using var _ = new BlocksTestContext(userId: "mira", userName: "owner@x.com");
            InviteSetup([ActiveUser("u2", "a@x.com")], []);
            _peopleRepo.Setup(r => r.InsertAccessAuditsAsync(It.IsAny<IReadOnlyCollection<ProjectAccessAudit>>())).ThrowsAsync(new System.InvalidOperationException("down"));
            var logger = new Mock<ILogger<ProjectAccessHistory>>();

            var response = await HistoryService(new ProjectAccessHistory(_peopleRepo.Object, _tenants.Object, logger.Object))
                .InvitePeoplesAsync(Invite(("a@x.com", "t1")));

            response.IsSuccess.Should().BeTrue();
            response.Results["a@x.com"].Should().Be(InvitationOutcomes.Invited);
            logger.Verify(l => l.Log(LogLevel.Error, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<System.Exception?>(),
                It.IsAny<System.Func<It.IsAnyType, System.Exception?, string>>()), Times.Once);
        }

        [Fact]
        public async Task History_WhenALaterPersonsInvitationFails_TheEntriesSoFarAreStillWritten_InOneInsert()
        {
            using var _ = new BlocksTestContext(userId: "mira", userName: "owner@x.com");
            InviteSetup([ActiveUser("u2", "a@x.com"), ActiveUser("u3", "b@x.com")], []);
            _peopleRepo.Setup(r => r.GetProjectPeoplesAsync("u3", It.IsAny<List<string>>())).ThrowsAsync(new System.TimeoutException("db"));

            var invite = () => HistoryService().InvitePeoplesAsync(Invite(("a@x.com", "t1"), ("b@x.com", "t1")));

            await invite.Should().ThrowAsync<System.TimeoutException>();
            _recordCalls.Should().Be(1);
            _recorded.Should().ContainSingle().Which.UserId.Should().Be("u2");
        }

        [Fact]
        public async Task History_RemovingStillWorks_WhenTheRowsCannotBeReadForTheHistory()
        {
            using var _ = new BlocksTestContext(userId: "mira");
            RemoveSetup([]);
            _peopleRepo.Setup(r => r.GetProjectPeoplesAsync("u2", It.IsAny<List<string>>())).ThrowsAsync(new System.TimeoutException());

            var response = await HistoryService().RemoveAccessFromProjectAsync(Remove("t1"));

            response.IsSuccess.Should().BeTrue();
            _peopleRepo.Verify(r => r.RemovePeoplesAsync("tomas@x.com", It.IsAny<List<string>>()), Times.Once);
            _recordCalls.Should().Be(0);
        }

        // ---------- Invited (by the Worker) ----------

        private CreateUserByEmailPostEvent WorkerEvent(bool? success = null, bool force = false) => new()
        {
            UserId = "u1",
            TenantId = "t1",
            Key = "k1",
            Email = "leo@x.com",
            Success = success,
            ForceInvitation = force,
            RequestedByUserId = "mira",
            EventType = IdentifierConstants.ProjectPeopleInvitationMailPurpose,
        };

        private void WorkerSetup(List<ProjectPeople> existing, List<ProjectPeople>? groupRows = null)
        {
            var tenant = NewTenant();
            tenant.TenantGroupId = "grp";
            _peopleRepo.Setup(r => r.GetProjectByIdAsync("t1")).ReturnsAsync(tenant);
            _peopleRepo.Setup(r => r.GetUserByIdAsync("u1")).ReturnsAsync(new User { ItemId = "u1", Email = "leo@x.com" });
            _peopleRepo.Setup(r => r.GetProjectPeoplesAsync("u1", It.Is<List<string>>(t => t.Count == 1))).ReturnsAsync(existing);
            _projectRepo.Setup(r => r.GetProjectIdsByGroupId("grp")).ReturnsAsync(new List<string> { "t1", "t2" });
            _peopleRepo.Setup(r => r.GetProjectPeoplesAsync("u1", It.Is<List<string>>(t => t.Count == 2))).ReturnsAsync(groupRows ?? existing);
            _peopleRepo.Setup(r => r.InsertPeoplesAsync(It.IsAny<List<ProjectPeople>>())).ReturnsAsync(true);
            _cache.Setup(c => c.AddStringValueAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<long>())).ReturnsAsync(true);
        }

        [Fact]
        public async Task History_TheWorker_WritesInvited_ByTheOneWhoAsked_H3_E8()
        {
            using var _ = new BlocksTestContext();
            WorkerSetup([]);

            var result = await HistoryService().SendProjectInvitationToNewUser(WorkerEvent());

            result.Should().BeTrue();
            var entry = _recorded.Should().ContainSingle().Subject;
            entry.Kind.Should().Be(ProjectAccessChangeKinds.Invited);
            entry.TenantGroupId.Should().Be("grp");
            entry.UserId.Should().Be("u1");
            entry.ChangedBy!.UserId.Should().Be("mira");
            entry.AlreadyMember.Should().BeFalse();
            entry.Environments.Single().TenantId.Should().Be("t1");
        }

        [Fact]
        public async Task History_TheWorker_KnowsSomeoneWhoAlreadyHeldARow()
        {
            using var _ = new BlocksTestContext();
            WorkerSetup([], [new ProjectPeople { ItemId = "old", UserId = "u1", TenantId = "t2" }]);

            await HistoryService().SendProjectInvitationToNewUser(WorkerEvent());

            _recorded.Single().AlreadyMember.Should().BeTrue();
        }

        [Fact]
        public async Task History_TheWorker_StillWritesTheEntry_WhenTheProjectRowsCannotBeRead()
        {
            using var _ = new BlocksTestContext();
            WorkerSetup([]);
            _projectRepo.Setup(r => r.GetProjectIdsByGroupId("grp")).ThrowsAsync(new System.TimeoutException());

            var result = await HistoryService().SendProjectInvitationToNewUser(WorkerEvent());

            result.Should().BeTrue();
            _recorded.Single().AlreadyMember.Should().BeFalse();
        }

        [Fact]
        public async Task History_TheWorker_CreatingNoRow_WritesNothing_ResendOrRedelivery_C4()
        {
            using var _ = new BlocksTestContext();
            WorkerSetup([new ProjectPeople { ItemId = "r1", UserId = "u1", TenantId = "t1" }]);

            await HistoryService().SendProjectInvitationToNewUser(WorkerEvent());
            await HistoryService().SendProjectInvitationToNewUser(WorkerEvent(force: true));

            _recordCalls.Should().Be(0);
        }

        [Fact]
        public async Task History_ARefusedInvitation_WritesNothing_C4()
        {
            using var _ = new BlocksTestContext();
            WorkerSetup([]);

            await HistoryService().SendProjectInvitationToNewUser(WorkerEvent(success: false));

            _recordCalls.Should().Be(0);
        }

        // ---------- Joined ----------

        private void ConfirmSetup(string code, List<ProjectPeople> rows)
        {
            _cache.Setup(c => c.GetStringValueAsync(code)).ReturnsAsync(JsonSerializer.Serialize(new CacheProjectPeopleInvitation
            {
                ProjectPeopleIds = string.Join(";", rows.Select(r => r.ItemId)),
                UserId = "u1",
                TenantGroupId = "grp",
            }));
            _projectRepo.Setup(r => r.GetProjectIdsByGroupId("grp")).ReturnsAsync(new List<string> { "t1", "t2" });
            _peopleRepo.Setup(r => r.GetProjectPeoplesAsync("u1", It.IsAny<List<string>>())).ReturnsAsync(rows);
            _peopleRepo.Setup(r => r.GetProjectPeoplesByIdsAsync(It.IsAny<IReadOnlyCollection<string>>())).ReturnsAsync(rows);
            _peopleRepo.Setup(r => r.UpdateProjectPeoples(It.IsAny<List<string>>())).ReturnsAsync(true);
            _cache.Setup(c => c.RemoveKeyAsync(code)).ReturnsAsync(true);
        }

        [Fact]
        public async Task History_AcceptingAnInvitation_WritesJoined_ByThePerson_H4()
        {
            ConfirmSetup("code1",
            [
                new ProjectPeople { ItemId = "r1", UserId = "u1", TenantId = "t1", Email = "leo@x.com", FeatureGrants = ["secrets::view"] },
                new ProjectPeople { ItemId = "r2", UserId = "u1", TenantId = "t2", IsInvitationConfirmed = true },
            ]);

            var response = await HistoryService().ConfirmInvitationAsync(new ConfirmInvitationRequest { Code = "code1" });

            response.IsSuccess.Should().BeTrue();
            var entry = _recorded.Should().ContainSingle().Subject;
            entry.Kind.Should().Be(ProjectAccessChangeKinds.Joined);
            entry.TenantGroupId.Should().Be("grp");
            entry.ChangedBy!.UserId.Should().Be("u1");
            entry.Email.Should().Be("leo@x.com");
            entry.Environments.Should().ContainSingle().Which.After.Should().Equal("secrets::view");
        }

        [Fact]
        public async Task History_AcceptingAgain_ConfirmsNothing_AndWritesNothing_E10_C4()
        {
            ConfirmSetup("code2", [new ProjectPeople { ItemId = "r1", UserId = "u1", TenantId = "t1", IsInvitationConfirmed = true }]);

            await HistoryService().ConfirmInvitationAsync(new ConfirmInvitationRequest { Code = "code2" });

            _recordCalls.Should().Be(0);
        }

        [Fact]
        public async Task History_AcceptingStillWorks_WhenTheRowsCannotBeReadForTheHistory()
        {
            ConfirmSetup("code3", [new ProjectPeople { ItemId = "r1", UserId = "u1", TenantId = "t1" }]);
            _peopleRepo.Setup(r => r.GetProjectPeoplesByIdsAsync(It.IsAny<IReadOnlyCollection<string>>())).ThrowsAsync(new System.TimeoutException());

            var response = await HistoryService().ConfirmInvitationAsync(new ConfirmInvitationRequest { Code = "code3" });

            response.IsSuccess.Should().BeTrue();
            _peopleRepo.Verify(r => r.UpdateProjectPeoples(It.IsAny<List<string>>()), Times.Once);
            _recordCalls.Should().Be(0);
        }

        [Fact]
        public async Task History_AnOldInvitationWithoutAGroup_TakesTheGroupOfTheEnvironment()
        {
            _cache.Setup(c => c.GetStringValueAsync("old")).ReturnsAsync(JsonSerializer.Serialize(new CacheProjectPeopleInvitation { ProjectPeopleIds = "r1" }));
            _peopleRepo.Setup(r => r.GetProjectPeoplesByIdsAsync(It.IsAny<IReadOnlyCollection<string>>()))
                .ReturnsAsync([new ProjectPeople { ItemId = "r1", UserId = "u1", TenantId = "t1" }]);
            _peopleRepo.Setup(r => r.UpdateProjectPeoples(It.IsAny<List<string>>())).ReturnsAsync(true);
            var tenant = NewTenant();
            tenant.TenantGroupId = "grp";
            _tenants.Setup(t => t.GetTenantByID("t1")).Returns(tenant);

            await HistoryService().ConfirmInvitationAsync(new ConfirmInvitationRequest { Code = "old" });

            var entry = _recorded.Single();
            entry.TenantGroupId.Should().Be("grp");
            entry.UserId.Should().Be("u1");
        }

        // ---------- Removed ----------

        private void RemoveSetup(List<ProjectPeople> rows)
        {
            _projectRepo.Setup(r => r.GetProjectIdsByGroupId("grp")).ReturnsAsync(new List<string> { "t1", "t2" });
            _peopleRepo.Setup(r => r.GetUsersByEmailAsync(It.IsAny<List<string>>()))
                .ReturnsAsync(new List<User> { new() { ItemId = "u2", Email = "tomas@x.com", Active = true, IsVerified = true } });
            _peopleRepo.Setup(r => r.GetProjectPeoplesAsync("u2", It.IsAny<List<string>>())).ReturnsAsync(rows);
            _peopleRepo.Setup(r => r.RemovePeoplesAsync("tomas@x.com", It.IsAny<List<string>>())).ReturnsAsync(true);
        }

        private static RemoveAccessRequest Remove(params string[] tenantIds) =>
            new() { GroupId = "grp", Email = "tomas@x.com", TenantIds = [.. tenantIds] };

        [Fact]
        public async Task History_RemovingFromTheProject_KeepsWhatTheyHad_H5()
        {
            using var _ = new BlocksTestContext(userId: "mira");
            RemoveSetup([new ProjectPeople { ItemId = "r1", UserId = "u2", TenantId = "t1", FeatureGrants = ["*"] }]);

            var response = await HistoryService().RemoveAccessFromProjectAsync(Remove("t1"));

            response.IsSuccess.Should().BeTrue();
            var entry = _recorded.Should().ContainSingle().Subject;
            entry.Kind.Should().Be(ProjectAccessChangeKinds.Removed);
            entry.ChangedBy!.UserId.Should().Be("mira");
            entry.StillMember.Should().BeFalse();
            entry.Environments.Single().Before.Should().Equal("*");
            entry.Environments.Single().After.Should().BeNull();
        }

        [Fact]
        public async Task History_RemovingFromOneEnvironment_LeavesThemAMember_E11()
        {
            using var _ = new BlocksTestContext(userId: "mira");
            RemoveSetup(
            [
                new ProjectPeople { ItemId = "r1", UserId = "u2", TenantId = "t1", FeatureGrants = ["secrets::view"] },
                new ProjectPeople { ItemId = "r2", UserId = "u2", TenantId = "t2" },
            ]);

            await HistoryService().RemoveAccessFromProjectAsync(Remove("t1"));

            var entry = _recorded.Single();
            entry.StillMember.Should().BeTrue();
            entry.Environments.Select(e => e.TenantId).Should().Equal("t1");
        }

        [Fact]
        public async Task History_RemovingWithoutARowThere_WritesNothing_C4()
        {
            using var _ = new BlocksTestContext(userId: "mira");
            RemoveSetup([new ProjectPeople { ItemId = "r2", UserId = "u2", TenantId = "t2" }]);

            await HistoryService().RemoveAccessFromProjectAsync(Remove("t1"));

            _recordCalls.Should().Be(0);
        }

        // ---------- OwnershipTransferred ----------

        [Fact]
        public async Task History_ATransfer_WritesOneEntryForTheNewOwner_ByTheOldOne_H6()
        {
            using var _ = new BlocksTestContext(userId: "owner-id", userName: "owner@x.com");
            _peopleRepo.Setup(r => r.GetUserByEmailAsync("new@x.com")).ReturnsAsync(new User { ItemId = "u2", Email = "new@x.com", Active = true, IsVerified = true });
            _projectRepo.Setup(r => r.GetProjectIdsByGroupId("grp")).ReturnsAsync(new List<string> { "t1" });
            _peopleRepo.Setup(r => r.GetProjectPeoplesAsync("owner-id", It.IsAny<List<string>>()))
                .ReturnsAsync(new List<ProjectPeople> { new() { ItemId = "p1", TenantId = "t1" } });
            _peopleRepo.Setup(r => r.GetProjectPeopleByTenantIdAndUserIdAsync("t1", "u2")).ReturnsAsync(new ProjectPeople { ItemId = "p2", TenantId = "t1" });
            _peopleRepo.Setup(r => r.UpdateProjectPeopleOwnerShipAsync(It.IsAny<List<string>>(), It.IsAny<bool>())).ReturnsAsync(true);
            _tenants.Setup(t => t.GetTenantByID(It.IsAny<string>())).Returns(NewTenant());
            _tenants.Setup(t => t.UpdateTenantVersionAsync(It.IsAny<TenantCacheUpdateMessage>())).Returns(Task.CompletedTask);

            var response = await HistoryService().TransferOwnershipAsync(new TransferOwnershipRequest { TenantGroupId = "grp", TransferToUserEmail = "new@x.com" });

            response.IsSuccess.Should().BeTrue();
            var entry = _recorded.Should().ContainSingle().Subject;
            entry.Kind.Should().Be(ProjectAccessChangeKinds.OwnershipTransferred);
            entry.TenantGroupId.Should().Be("grp");
            entry.UserId.Should().Be("u2");
            entry.ChangedBy!.UserId.Should().Be("owner-id");
            entry.Environments.Should().BeEmpty();
        }

        [Fact]
        public async Task History_ResendingAnInvitation_WritesNothing_C4()
        {
            using var _ = new BlocksTestContext(userId: "mira");
            _projectRepo.Setup(r => r.GetProjectIdsByGroupId("grp")).ReturnsAsync(new List<string> { "t1" });
            _peopleRepo.Setup(r => r.GetUsersByEmailAsync(It.IsAny<List<string>>()))
                .ReturnsAsync(new List<User> { ActiveUser("u2", "tomas@x.com") });
            _peopleRepo.Setup(r => r.GetProjectPeoplesAsync("u2", It.IsAny<List<string>>()))
                .ReturnsAsync(new List<ProjectPeople> { new() { ItemId = "r1", UserId = "u2", TenantId = "t1" } });
            _peopleRepo.Setup(r => r.GetProjectByIdAsync("t1")).ReturnsAsync(NewTenant());
            _cache.Setup(c => c.AddStringValueAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<long>())).ReturnsAsync(true);

            await HistoryService().ResendInvitationAsync(new ResendInvitationRequest { GroupId = "grp", Email = "tomas@x.com" });

            _recordCalls.Should().Be(0);
        }
    }
}
