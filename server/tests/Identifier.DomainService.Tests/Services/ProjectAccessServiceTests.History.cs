using Blocks.Genesis;
using Blocks.Genesis.Entities.Iam;
using FluentAssertions;
using Identifier.DomainService.Access;
using Identifier.DomainService.Access.History;
using Identifier.DomainService.Access.Services;
using Identifier.DomainService.People;
using Microsoft.Extensions.Logging;
using Moq;

namespace Identifier.DomainService.Tests.Services
{
    /// <summary>
    /// SPEC38: the access history written by both save methods (§6.2) and its list (§6.3). Owner Mira (<c>owner</c>);
    /// Tomas (<c>u1</c>) holds <c>["*"]</c> in <c>t-dev</c> and <c>secrets::view</c> in <c>t-prod</c>.
    /// </summary>
    public partial class ProjectAccessServiceTests
    {
        private readonly Mock<IProjectAccessHistory> _history = new();
        private readonly List<ProjectAccessAudit> _recorded = [];

        private ProjectAccessService HistoryService(MemberAccessMode mode = MemberAccessMode.Audit, IProjectAccessHistory? history = null)
        {
            _history.Setup(h => h.RecordAsync(It.IsAny<IReadOnlyCollection<ProjectAccessAudit>>()))
                .Callback((IReadOnlyCollection<ProjectAccessAudit> entries) => _recorded.AddRange(entries))
                .Returns(Task.CompletedTask);
            return new(_projects.Object, _people.Object, _store.Object, _http, _notifications.Object, _tenants.Object,
                new MemberAccessSettings(mode, "test"), _logger.Object, history ?? _history.Object);
        }

        // ---------- Recording a save (§6.2) ----------

        [Fact]
        public async Task History_ASave_WritesOneEntry_WithTheChangedEnvironmentOnly_BeforeAndAfter_H2()
        {
            SignedInAs(Owner);

            await HistoryService().SaveProjectAccessAsync(Save(new() { ["t-prod"] = ["secrets::rotate"], ["t-dev"] = ["*"] }));

            var entry = _recorded.Should().ContainSingle().Subject;
            entry.Kind.Should().Be(ProjectAccessChangeKinds.AccessChanged);
            entry.TenantGroupId.Should().Be(Group);
            entry.UserId.Should().Be(Member);
            entry.ChangedBy!.UserId.Should().Be(Owner);
            entry.Project.Should().BeNull();
            var environment = entry.Environments.Should().ContainSingle().Subject;
            environment.TenantId.Should().Be("t-prod");
            environment.Before.Should().Equal("secrets::view");
            environment.After.Should().Equal("secrets::rotate", "secrets::view");
            entry.Sensitive.Should().BeFalse("Rotate has no warning (E2)");
        }

        [Fact]
        public async Task History_ANewWarnedAction_IsSensitive_E1()
        {
            SignedInAs(Owner);

            await HistoryService().SaveProjectAccessAsync(Save(new() { ["t-prod"] = ["secrets::view", "secrets::reveal"] }));

            _recorded.Single().Sensitive.Should().BeTrue();
        }

        [Fact]
        public async Task History_AWarnedActionHeldBefore_IsNotNewlyGiven()
        {
            _memberRows = [Row(Member, "t-prod", grants: ["secrets::view", "secrets::reveal"])];
            SignedInAs(Owner);

            await HistoryService().SaveProjectAccessAsync(Save(new() { ["t-prod"] = ["secrets::view", "secrets::reveal", "secrets::rotate"] }));

            _recorded.Single().Sensitive.Should().BeFalse();
        }

        [Fact]
        public async Task History_RemovingAWarnedAction_IsNotSensitive_E3()
        {
            _memberRows = [Row(Member, "t-prod", grants: ["secrets::view", "secrets::reveal"])];
            SignedInAs(Owner);

            await HistoryService().SaveProjectAccessAsync(Save(new() { ["t-prod"] = ["secrets::view"] }));

            var entry = _recorded.Single();
            entry.Sensitive.Should().BeFalse();
            entry.Environments.Single().After.Should().Equal("secrets::view");
        }

        [Fact]
        public async Task History_NewlyFull_IsSensitive_E4()
        {
            SignedInAs(Owner);

            await HistoryService().SaveProjectAccessAsync(Save(new() { ["t-prod"] = ["*"] }));

            var entry = _recorded.Single();
            entry.Sensitive.Should().BeTrue();
            entry.Environments.Single().After.Should().Equal("*");
        }

        [Fact]
        public async Task History_FormerlyFull_GivesNothingNew_E5()
        {
            SignedInAs(Owner);

            await HistoryService().SaveProjectAccessAsync(Save(new() { ["t-dev"] = ["secrets::view", "secrets::reveal", "data-gateway::view", "data-gateway::read-records"] }));

            var entry = _recorded.Single();
            entry.Sensitive.Should().BeFalse();
            entry.Environments.Single().Before.Should().Equal("*");
        }

        [Fact]
        public async Task History_TheSameListInAnotherOrder_WritesNoEntry_E6_C4()
        {
            _memberRows = [Row(Member, "t-prod", grants: ["secrets::view", "secrets::rotate"])];
            SignedInAs(Owner);

            var response = await HistoryService().SaveProjectAccessAsync(Save(new() { ["t-prod"] = ["secrets::rotate", "secrets::view"] }, [], Member));

            response.IsSuccess.Should().BeTrue();
            _recorded.Should().BeEmpty();
        }

        [Fact]
        public async Task History_EnvironmentsAndProjectMenus_InOneEntry_E7()
        {
            SignedInAs(Owner);

            await HistoryService().SaveProjectAccessAsync(Save(new() { ["t-prod"] = ["secrets::rotate", "data-gateway::view"] }, ["people::view"]));

            var entry = _recorded.Should().ContainSingle().Subject;
            entry.Environments.Select(e => e.TenantId).Should().Equal("t-prod");
            entry.Project!.Before.Should().BeEmpty();
            entry.Project.After.Should().Equal("people::view");
            entry.Sensitive.Should().BeFalse("project menus never count as sensitive");
        }

        [Fact]
        public async Task History_ProjectMenusOnly_HaveNoEnvironments()
        {
            SignedInAs(Owner);

            await HistoryService().SaveProjectAccessAsync(Save(project: ["people::invite"]));

            var entry = _recorded.Single();
            entry.Environments.Should().BeEmpty();
            entry.Project!.After.Should().Equal("people::invite", "people::view");
        }

        [Fact]
        public async Task History_TheOlderSaveMethod_WritesAnEntry_WhenTheProjectMenusChange()
        {
            SignedInAs(Owner);

            await HistoryService().SaveAccessPolicyAsync(new SaveAccessPolicyRequest { ProjectGroupId = Group, UserId = Member, AccessPolicies = ["people::view"] });

            var entry = _recorded.Single();
            entry.Kind.Should().Be(ProjectAccessChangeKinds.AccessChanged);
            entry.Project!.After.Should().Equal("people::view");
            entry.Sensitive.Should().BeFalse();
        }

        [Fact]
        public async Task History_TheOlderSaveMethod_WithoutARealChange_WritesNoEntry()
        {
            _memberRows = [Row(Member, "t-dev", policies: ["people::view"])];
            SignedInAs(Owner);

            await HistoryService().SaveAccessPolicyAsync(new SaveAccessPolicyRequest { ProjectGroupId = Group, UserId = Member, AccessPolicies = ["people::view"] });

            _recorded.Should().BeEmpty();
        }

        [Fact]
        public async Task History_IsWritten_AlsoWhenTheCheckIsOff_C19()
        {
            SignedInAs(Owner);

            await HistoryService(MemberAccessMode.Off).SaveProjectAccessAsync(Save(project: ["people::view"]));

            _recorded.Should().ContainSingle();
        }

        [Fact]
        public async Task History_IsWritten_AfterTheRequestEnded_C5()
        {
            SignedInAs(Owner);
            using var ended = new CancellationTokenSource();
            ended.Cancel();
            _notifications.Setup(n => n.SendAsync(It.IsAny<Blocks.Notifications.BuiltInNotification>(), It.IsAny<CancellationToken>()))
                .Returns((Blocks.Notifications.BuiltInNotification _, CancellationToken token) => Task.FromCanceled<bool>(token));

            var save = () => HistoryService().SaveProjectAccessAsync(Save(new() { ["t-prod"] = ["secrets::rotate"] }), ended.Token);

            await save.Should().ThrowAsync<OperationCanceledException>("the notification honours the ended request");
            _recorded.Should().ContainSingle("the entry is written before anything that honours the cancellation");
        }

        [Fact]
        public async Task History_AFailingInsert_KeepsTheChange_AndTheNormalAnswer_C3_E13()
        {
            SignedInAs(Owner);
            _people.Setup(p => p.InsertAccessAuditsAsync(It.IsAny<IReadOnlyCollection<ProjectAccessAudit>>())).ThrowsAsync(new InvalidOperationException("db down"));
            var logger = new Mock<ILogger<ProjectAccessHistory>>();
            var recorder = new ProjectAccessHistory(_people.Object, _tenants.Object, logger.Object);

            var response = await HistoryService(history: recorder).SaveProjectAccessAsync(Save(new() { ["t-prod"] = ["secrets::rotate"] }));

            response.IsSuccess.Should().BeTrue();
            _saved.Should().ContainSingle();
            logger.Verify(l => l.Log(LogLevel.Error, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<InvalidOperationException>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
        }

        // ---------- The list (§6.3) ----------

        private ProjectAccessAuditQuery? _query;

        private void HistoryHolds(params ProjectAccessAudit[] entries)
        {
            _people.Setup(p => p.GetAccessAuditsAsync(It.IsAny<ProjectAccessAuditQuery>(), It.IsAny<CancellationToken>()))
                .Callback((ProjectAccessAuditQuery query, CancellationToken _) => _query = query)
                .ReturnsAsync(([.. entries], entries.Length));
            _people.Setup(p => p.GetMemberUserIdsAsync(It.IsAny<List<string>>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync([Member]);
        }

        private static GetProjectAccessHistoryRequest HistoryRequest(Action<GetProjectAccessHistoryRequest>? change = null)
        {
            var request = new GetProjectAccessHistoryRequest { ProjectGroupId = Group };
            change?.Invoke(request);
            return request;
        }

        [Fact]
        public async Task List_ReturnsTheEntries_WithInProject_H1_H5()
        {
            SignedInAs(Owner);
            var created = new DateTime(2026, 12, 28, 9, 42, 0, DateTimeKind.Unspecified);
            HistoryHolds(
                new ProjectAccessAudit
                {
                    ItemId = "a1", TenantGroupId = Group, Kind = ProjectAccessChangeKinds.AccessChanged, CreatedDate = created, UserId = Member,
                    Name = "Tomas Reyes", Email = "tomas@example.com", ChangedBy = new ProjectAccessAuditPerson { UserId = Owner, Name = "Mira" },
                    Environments = [new ProjectAccessAuditEnvironment { TenantId = "t-stg", Name = "stg", Before = ["a::view"], After = ["a::view", "a::x"] }],
                    Project = new ProjectAccessAuditProject { Before = [], After = ["people::view"] }, Sensitive = true,
                },
                new ProjectAccessAudit { ItemId = "a2", TenantGroupId = Group, Kind = ProjectAccessChangeKinds.Removed, UserId = "gone", StillMember = false });

            var response = await HistoryService().GetHistoryAsync(HistoryRequest());

            response.IsSuccess.Should().BeTrue();
            response.TotalCount.Should().Be(2);
            var first = response.Changes[0];
            first.Person.Should().BeEquivalentTo(new ProjectAccessHistoryPerson { UserId = Member, Name = "Tomas Reyes", Email = "tomas@example.com", InProject = true });
            first.ChangedBy!.Name.Should().Be("Mira");
            first.CreatedDate.Kind.Should().Be(DateTimeKind.Utc);
            first.Environments.Single().After.Should().Equal("a::view", "a::x");
            first.Project!.After.Should().Equal("people::view");
            first.Sensitive.Should().BeTrue();
            response.Changes[1].Person.InProject.Should().BeFalse();
            response.Changes[1].ChangedBy.Should().BeNull();
            _query!.TenantGroupId.Should().Be(Group);
            _people.Verify(p => p.GetMemberUserIdsAsync(It.Is<List<string>>(t => t.SequenceEqual(Tenants)), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task List_WithoutEntries_IsEmpty_AndReadsNoMembers_E15()
        {
            SignedInAs(Owner);
            HistoryHolds();

            var response = await HistoryService().GetHistoryAsync(HistoryRequest());

            response.IsSuccess.Should().BeTrue();
            response.TotalCount.Should().Be(0);
            response.Changes.Should().BeEmpty();
            _people.Verify(p => p.GetMemberUserIdsAsync(It.IsAny<List<string>>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("  ")]
        public async Task List_WithoutAProject_IsRefused_AndReadsNothing_C6_E14(string? group)
        {
            SignedInAs(Owner);
            HistoryHolds();

            var response = await HistoryService().GetHistoryAsync(new GetProjectAccessHistoryRequest { ProjectGroupId = group! });

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey("property_missing");
            _people.Verify(p => p.GetAccessAuditsAsync(It.IsAny<ProjectAccessAuditQuery>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Theory]
        [InlineData("Deleted", null)]
        [InlineData(null, "phone")]
        public async Task List_AnUnknownFilterValue_IsRefused_WithTheValue_C6(string? change, string? searchField)
        {
            SignedInAs(Owner);
            HistoryHolds();

            var response = await HistoryService().GetHistoryAsync(HistoryRequest(r =>
            {
                r.Changes = change is null ? null : ["Invited", change];
                r.SearchField = searchField;
            }));

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey("invalid_filter").WhoseValue.Should().Contain(change ?? searchField);
            _people.Verify(p => p.GetAccessAuditsAsync(It.IsAny<ProjectAccessAuditQuery>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task List_AnUnknownProject_IsRefused()
        {
            SignedInAs(Owner);
            HistoryHolds();

            var response = await HistoryService().GetHistoryAsync(new GetProjectAccessHistoryRequest { ProjectGroupId = "nope" });

            response.Errors.Should().ContainKey("invalid_group_id");
        }

        [Theory]
        [InlineData(-3, 0, 0, 10)]
        [InlineData(2, 500, 2, 100)]
        [InlineData(1, 25, 1, 25)]
        public async Task List_PageAndPageSize_AreKeptInTheirLimits_C7_E16(int page, int pageSize, int expectedPage, int expectedSize)
        {
            SignedInAs(Owner);
            HistoryHolds();

            await HistoryService().GetHistoryAsync(HistoryRequest(r => { r.Page = page; r.PageSize = pageSize; }));

            _query!.Page.Should().Be(expectedPage);
            _query.PageSize.Should().Be(expectedSize);
        }

        [Theory]
        [InlineData("to", null)]
        [InlineData(" .* ", null)]
        [InlineData(" a.*b ", "a.*b")]
        [InlineData("tomas", "tomas")]
        public async Task List_ASearchUnderThreeCharacters_IsIgnored_C8_E16(string search, string? expected)
        {
            SignedInAs(Owner);
            HistoryHolds();

            await HistoryService().GetHistoryAsync(HistoryRequest(r => r.Search = search));

            _query!.Search.Should().Be(expected);
            _query.SearchField.Should().Be("name");
        }

        [Fact]
        public async Task List_PassesPersonEnvironmentsAndKinds_H7_H8()
        {
            SignedInAs(Owner);
            HistoryHolds();

            await HistoryService().GetHistoryAsync(HistoryRequest(r =>
            {
                r.UserId = " u1 ";
                r.SearchField = "EMAIL";
                r.Search = "tomas@example.com";
                r.Environments = ["t-stg", "t-stg", " "];
                r.Changes = ["Invited", "OwnershipTransferred"];
            }));

            _query!.UserId.Should().Be(Member);
            _query.SearchField.Should().Be("email");
            _query.Environments.Should().Equal("t-stg");
            _query.Kinds.Should().Equal("Invited", "OwnershipTransferred");
        }

        [Fact]
        public async Task List_IsTheSame_WhenTheCheckIsOff_C19()
        {
            SignedInAs(Owner);
            HistoryHolds(new ProjectAccessAudit { ItemId = "a1", TenantGroupId = Group, Kind = ProjectAccessChangeKinds.Invited, UserId = Member });

            var response = await HistoryService(MemberAccessMode.Off).GetHistoryAsync(HistoryRequest());

            response.Changes.Should().ContainSingle();
        }
    }

    /// <summary>The history writer (SPEC38 §6.2): names, one insert, and a failure that never escapes.</summary>
    public class ProjectAccessHistoryTests
    {
        private readonly Mock<IPeopleRepository> _people = new();
        private readonly Mock<ITenants> _tenants = new();
        private readonly Mock<ILogger<ProjectAccessHistory>> _logger = new();
        private readonly List<IReadOnlyCollection<ProjectAccessAudit>> _inserted = [];
        private static readonly DateTimeOffset Now = new(2026, 12, 28, 9, 42, 0, TimeSpan.Zero);

        public ProjectAccessHistoryTests()
        {
            _people.Setup(p => p.InsertAccessAuditsAsync(It.IsAny<IReadOnlyCollection<ProjectAccessAudit>>()))
                .Callback((IReadOnlyCollection<ProjectAccessAudit> entries) => _inserted.Add(entries))
                .Returns(Task.CompletedTask);
            _people.Setup(p => p.GetRootUsersByIdsAsync(It.IsAny<IReadOnlyCollection<string>>())).ReturnsAsync(
            [
                new User { ItemId = "u1", FirstName = "Tomas", LastName = "Reyes", Email = "tomas@example.com" },
                new User { ItemId = "owner", FirstName = " ", LastName = "", Email = "mira@example.com" },
            ]);
            _tenants.Setup(t => t.GetTenantByID("t-stg")).Returns(new Tenant
            {
                TenantId = "t-stg",
                Environment = "stg",
                DbConnectionString = "mongodb://x",
                JwtTokenParameters = new JwtTokenParameters { IssueDate = DateTime.UtcNow, PrivateCertificatePassword = "p" },
            });
        }

        private ProjectAccessHistory Recorder() => new(_people.Object, _tenants.Object, _logger.Object, new FixedTime(Now));

        private sealed class FixedTime(DateTimeOffset now) : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => now;
        }

        private static ProjectAccessAudit Entry(string userId = "u1", string kind = ProjectAccessChangeKinds.Invited) => new()
        {
            TenantGroupId = "g1",
            Kind = kind,
            UserId = userId,
            ChangedBy = new ProjectAccessAuditPerson { UserId = "owner" },
            Environments = [new ProjectAccessAuditEnvironment { TenantId = "t-stg", After = [] }],
        };

        [Fact]
        public async Task Record_AddsNamesIdsAndTime_AndInsertsOnce()
        {
            await Recorder().RecordAsync([Entry(), Entry("unknown")]);

            var entries = _inserted.Should().ContainSingle().Subject.ToList();
            entries.Should().HaveCount(2);
            var first = entries[0];
            first.ItemId.Should().NotBeNullOrWhiteSpace();
            first.CreatedDate.Should().Be(Now.UtcDateTime);
            first.Name.Should().Be("Tomas Reyes");
            first.Email.Should().Be("tomas@example.com");
            first.ChangedBy!.Name.Should().BeNull("a blank name is no name");
            first.ChangedBy.Email.Should().Be("mira@example.com");
            first.Environments.Single().Name.Should().Be("stg");
            entries[1].Name.Should().BeNull();
            _people.Verify(p => p.GetRootUsersByIdsAsync(It.Is<IReadOnlyCollection<string>>(ids => ids.Count == 3)), Times.Once);
        }

        [Fact]
        public async Task Record_KeepsANameGivenByTheCaller()
        {
            var entry = Entry();
            entry.Email = "given@example.com";

            await Recorder().RecordAsync([entry]);

            entry.Email.Should().Be("given@example.com");
        }

        [Fact]
        public async Task Record_Nothing_WritesNothing()
        {
            await Recorder().RecordAsync([]);

            _people.Verify(p => p.InsertAccessAuditsAsync(It.IsAny<IReadOnlyCollection<ProjectAccessAudit>>()), Times.Never);
        }

        [Fact]
        public async Task Record_WhenTheNamesCannotBeRead_StillWritesTheEntries()
        {
            _people.Setup(p => p.GetRootUsersByIdsAsync(It.IsAny<IReadOnlyCollection<string>>())).ThrowsAsync(new TimeoutException());

            await Recorder().RecordAsync([Entry()]);

            _inserted.Should().ContainSingle();
            _inserted[0].Single().Name.Should().BeNull();
        }

        [Fact]
        public async Task Record_AFailingInsert_IsOneLoggedError_WithoutNamesOrGrants_C3()
        {
            _people.Setup(p => p.InsertAccessAuditsAsync(It.IsAny<IReadOnlyCollection<ProjectAccessAudit>>())).ThrowsAsync(new InvalidOperationException("down"));

            var record = () => Recorder().RecordAsync([Entry(kind: ProjectAccessChangeKinds.Removed)]);

            await record.Should().NotThrowAsync();
            _logger.Verify(l => l.Log(LogLevel.Error, It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => state.ToString()!.Contains("g1") && state.ToString()!.Contains("u1") && state.ToString()!.Contains("Removed")
                    && !state.ToString()!.Contains("Tomas") && !state.ToString()!.Contains("tomas@example.com")),
                It.IsAny<InvalidOperationException>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
        }

        [Theory]
        [InlineData(new[] { "a::view" }, new[] { "a::view", "a::warned" }, true)]
        [InlineData(new[] { "a::view" }, new[] { "a::view", "a::plain" }, false)]
        [InlineData(new[] { "a::view", "a::warned" }, new[] { "a::warned" }, false)]
        [InlineData(new[] { "a::view" }, new[] { "*" }, true)]
        [InlineData(new[] { "*" }, new[] { "a::warned" }, false)]
        [InlineData(null, new[] { "a::warned" }, true)]
        public void Rules_NewlySensitive(string[]? before, string[] after, bool expected)
        {
            ProjectAccessAuditRules.NewlySensitive(before, after, new HashSet<string> { "a::warned" }).Should().Be(expected);
        }

        [Fact]
        public void Rules_SameGrants_IgnoresOrder_AndCountsNullAsEmpty()
        {
            ProjectAccessAuditRules.SameGrants(["b", "a"], ["a", "b"]).Should().BeTrue();
            ProjectAccessAuditRules.SameGrants(null, []).Should().BeTrue();
            ProjectAccessAuditRules.SameGrants(["a"], ["a", "b"]).Should().BeFalse();
            ProjectAccessAuditRules.Copy(null).Should().BeNull();
            ProjectAccessAuditRules.Copy([]).Should().BeEmpty();
        }
    }
}
