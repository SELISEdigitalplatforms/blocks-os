using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Blocks.Genesis;
using FluentAssertions;
using Identifier.DomainService.Access.History;
using Identifier.DomainService.Entities;
using Identifier.DomainService.People;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;

namespace Identifier.DomainService.Tests.Integration
{
    /// <summary>SPEC38 §6.1/§6.3: the access history in the root database, read and written by the People repository.</summary>
    public partial class PeopleRepositoryTests
    {
        private PeopleRepository NewRepositoryWithRoot(string rootDatabaseName)
        {
            var secret = new Mock<IBlocksSecret>();
            secret.SetupGet(s => s.DatabaseConnectionString).Returns("mongodb://localhost:27017");
            secret.SetupGet(s => s.RootDatabaseName).Returns(rootDatabaseName);
            return new PeopleRepository(_fixture.DbContextProvider, _tenants.Object, _projectRepo.Object, secret.Object);
        }

        private static ProjectAccessAudit Audit(string group, string userId, string kind, DateTime created, string? name = null,
            string? email = null, params string[] tenantIds) => new()
        {
            ItemId = Guid.NewGuid().ToString("N"),
            TenantGroupId = group,
            Kind = kind,
            CreatedDate = created,
            UserId = userId,
            Name = name,
            Email = email,
            Environments = [.. tenantIds.Select(t => new ProjectAccessAuditEnvironment { TenantId = t, After = ["a::view"] })],
        };

        private static ProjectAccessAuditQuery Query(string group, Action<ProjectAccessAuditQuery>? change = null)
        {
            var query = new ProjectAccessAuditQuery { TenantGroupId = group, Page = 0, PageSize = 10 };
            change?.Invoke(query);
            return query;
        }

        [Fact]
        public async Task AccessAudits_AreWrittenAndReadNewestFirst_ByProject_WithPaging()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var group = "grp-" + suffix;
            var repository = NewRepository();
            var start = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
            await repository.InsertAccessAuditsAsync(
            [
                Audit(group, "u1", ProjectAccessChangeKinds.Invited, start, "Tomas Reyes", "tomas@example.com", "t-dev"),
                Audit(group, "u1", ProjectAccessChangeKinds.AccessChanged, start.AddMinutes(1), "Tomas Reyes", "tomas@example.com", "t-stg"),
                Audit(group, "u2", ProjectAccessChangeKinds.Removed, start.AddMinutes(2), null, "leo@example.com", "t-prod"),
                Audit("other-" + suffix, "u1", ProjectAccessChangeKinds.Invited, start.AddMinutes(3), "Tomas Reyes", "tomas@example.com", "t-dev"),
            ]);

            var (entries, total) = await repository.GetAccessAuditsAsync(Query(group));
            total.Should().Be(3);
            entries.Select(e => e.Kind).Should().Equal(ProjectAccessChangeKinds.Removed, ProjectAccessChangeKinds.AccessChanged, ProjectAccessChangeKinds.Invited);
            entries[1].Environments.Single().After.Should().Equal("a::view");

            var (second, secondTotal) = await repository.GetAccessAuditsAsync(Query(group, q => { q.Page = 1; q.PageSize = 2; }));
            secondTotal.Should().Be(3);
            second.Should().ContainSingle().Which.Kind.Should().Be(ProjectAccessChangeKinds.Invited);
        }

        [Fact]
        public async Task AccessAudits_FilterByPersonKindEnvironmentAndEscapedSearch()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var group = "grp-" + suffix;
            var repository = NewRepository();
            var start = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
            await repository.InsertAccessAuditsAsync(
            [
                Audit(group, "u1", ProjectAccessChangeKinds.Invited, start, "Tomas Reyes", "tomas@example.com", "t-dev"),
                Audit(group, "u2", ProjectAccessChangeKinds.AccessChanged, start.AddMinutes(1), "a.*b literal", "ab@example.com", "t-stg"),
                Audit(group, "u3", ProjectAccessChangeKinds.OwnershipTransferred, start.AddMinutes(2), "Ines Okafor", "ines@example.com"),
                Audit(group, "u4", ProjectAccessChangeKinds.AccessChanged, start.AddMinutes(3), "axxb", "axxb@example.com", "t-prod"),
            ]);

            (await repository.GetAccessAuditsAsync(Query(group, q => q.UserId = "u1"))).entries.Should().ContainSingle(e => e.UserId == "u1");
            (await repository.GetAccessAuditsAsync(Query(group, q => q.Kinds = [ProjectAccessChangeKinds.Invited, ProjectAccessChangeKinds.OwnershipTransferred])))
                .entries.Select(e => e.UserId).Should().BeEquivalentTo(["u1", "u3"]);
            (await repository.GetAccessAuditsAsync(Query(group, q => q.Environments = ["t-stg"])))
                .entries.Select(e => e.UserId).Should().BeEquivalentTo(["u2", "u3"], "a transfer matches every environment (E7)");
            (await repository.GetAccessAuditsAsync(Query(group, q => q.Search = "a.*b")))
                .entries.Should().ContainSingle(e => e.UserId == "u2", "the text is escaped, never a pattern (E16)");
            (await repository.GetAccessAuditsAsync(Query(group, q => q.Search = "TOMAS")))
                .entries.Should().ContainSingle(e => e.UserId == "u1");
            (await repository.GetAccessAuditsAsync(Query(group, q => { q.Search = "ines@example"; q.SearchField = "email"; })))
                .entries.Should().ContainSingle(e => e.UserId == "u3");
            (await repository.GetAccessAuditsAsync(Query(group, q => { q.Search = "Okafor"; q.SearchField = "email"; })))
                .entries.Should().BeEmpty();
        }

        [Fact]
        public async Task AccessAudits_BothQueries_UseTheirIndex()
        {
            var group = "grp-" + Guid.NewGuid().ToString("N");
            var repository = NewRepository();
            await repository.InsertAccessAuditsAsync([Audit(group, "u1", ProjectAccessChangeKinds.Invited, DateTime.UtcNow, "Tomas", null, "t-dev")]);
            await repository.GetAccessAuditsAsync(Query(group));

            var collection = _fixture.Collection<BsonDocument>(ProjectAccessAudit.CollectionName);
            var names = (await (await collection.Indexes.ListAsync()).ToListAsync()).Select(i => i["name"].AsString).ToList();
            names.Should().Contain(["TenantGroupId_CreatedDate", "TenantGroupId_UserId_CreatedDate"]);

            async Task<string> PlanOf(BsonDocument filter)
            {
                var explain = await _fixture.Database.RunCommandAsync<BsonDocument>(new BsonDocument
                {
                    { "explain", new BsonDocument
                        {
                            { "find", ProjectAccessAudit.CollectionName },
                            { "filter", filter },
                            { "sort", new BsonDocument { { "CreatedDate", -1 }, { "_id", -1 } } },
                        }
                    },
                    { "verbosity", "queryPlanner" },
                });
                return explain["queryPlanner"]["winningPlan"].ToJson();
            }

            (await PlanOf(new BsonDocument("TenantGroupId", group))).Should().Contain("IXSCAN").And.Contain("TenantGroupId_CreatedDate");
            (await PlanOf(new BsonDocument { { "TenantGroupId", group }, { "UserId", "u1" } })).Should().Contain("IXSCAN").And.Contain("TenantGroupId_UserId_CreatedDate");
        }

        [Fact]
        public async Task AccessAudits_LiveInTheRootDatabase_WhateverTheTenantOfTheRequest()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var group = "grp-" + suffix;
            using var _ = new IntegrationContext("project-tenant-" + suffix);
            var repository = NewRepositoryWithRoot("AuditRoot" + suffix[..8]);

            await repository.InsertAccessAuditsAsync([Audit(group, "u1", ProjectAccessChangeKinds.Invited, DateTime.UtcNow, "Tomas", null, "t-dev")]);

            (await repository.GetAccessAuditsAsync(Query(group))).totalCount.Should().Be(1);
            (await _fixture.Collection<ProjectAccessAudit>(ProjectAccessAudit.CollectionName)
                .CountDocumentsAsync(Builders<ProjectAccessAudit>.Filter.Eq(e => e.TenantGroupId, group))).Should().Be(0);
        }

        [Fact]
        public async Task MemberUserIds_NameThePeopleWhoStillHoldARowInTheProject()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var tenant = "t-" + suffix;
            await InsertPeopleAsync(Person("u1-" + suffix, tenant, "a@x.com"), Person("u2-" + suffix, "elsewhere-" + suffix, "b@x.com"));

            var members = await NewRepository().GetMemberUserIdsAsync([tenant], ["u1-" + suffix, "u2-" + suffix, "u3-" + suffix]);

            members.Should().Equal("u1-" + suffix);
            (await NewRepository().GetMemberUserIdsAsync([tenant], [])).Should().BeEmpty();
        }

        [Fact]
        public async Task ProjectPeoplesByIds_AndRootUsersByIds_ReadInOneQueryEach()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var row = Person("u1-" + suffix, "t-" + suffix, "a@x.com", confirmed: false);
            await InsertPeopleAsync(row);
            await InsertUsersAsync(NewUser("u1-" + suffix, "a@x.com", "Tomas", "Reyes"));
            var repository = NewRepository();

            (await repository.GetProjectPeoplesByIdsAsync([row.ItemId, " "])).Should().ContainSingle(p => p.ItemId == row.ItemId);
            (await repository.GetProjectPeoplesByIdsAsync([])).Should().BeEmpty();
            (await repository.GetRootUsersByIdsAsync(["u1-" + suffix, "u1-" + suffix])).Should().ContainSingle(u => u.FirstName == "Tomas");
            (await repository.GetRootUsersByIdsAsync([])).Should().BeEmpty();
        }
    }
}
