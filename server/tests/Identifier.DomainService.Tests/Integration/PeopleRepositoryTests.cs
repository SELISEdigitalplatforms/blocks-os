using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Blocks.Genesis;
using Identifier.DomainService.Entities;
using Identifier.DomainService.People;
using Identifier.DomainService.Projects;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using Blocks.TestSupport;
using Blocks.Genesis.Entities.Iam;

namespace Identifier.DomainService.Tests.Integration
{
    [Collection(MongoIntegrationCollection.Name)]
    public partial class PeopleRepositoryTests
    {
        private readonly MongoIntegrationFixture _fixture;

        public PeopleRepositoryTests(MongoIntegrationFixture fixture)
        {
            _fixture = fixture;
        }

        private readonly Mock<ITenants> _tenants = new();
        private readonly Mock<IProjectRepository> _projectRepo = new();

        private PeopleRepository NewRepository() => NewRepository(_fixture.DbContextProvider);

        private PeopleRepository NewRepository(IDbContextProvider provider)
        {
            _tenants.Setup(t => t.GetTenantByID(It.IsAny<string>()))
                    .Returns(new Tenant
                    {
                        Environment = "dev",
                        DbConnectionString = "mongodb://x",
                        JwtTokenParameters = new JwtTokenParameters { IssueDate = DateTime.UtcNow, PrivateCertificatePassword = "p" }
                    });
            var secret = new Mock<IBlocksSecret>();
            secret.SetupGet(s => s.DatabaseConnectionString).Returns("mongodb://localhost:27017");
            secret.SetupGet(s => s.RootDatabaseName).Returns("BlocksRootDb");
            return new PeopleRepository(provider, _tenants.Object, _projectRepo.Object, secret.Object);
        }

        private Task InsertPeopleAsync(params ProjectPeople[] people)
            => _fixture.Collection<ProjectPeople>("ProjectPeoples").InsertManyAsync(people);

        private Task InsertUsersAsync(params User[] users)
            => _fixture.Collection<User>("Users").InsertManyAsync(users);

        private static ProjectPeople Person(string userId, string tenantId, string email,
            bool confirmed = true, bool creator = false)
            => new()
            {
                ItemId = Guid.NewGuid().ToString("N"),
                UserId = userId,
                TenantId = tenantId,
                Email = email,
                IsInvitationConfirmed = confirmed,
                IsInvitationSent = true,
                IsCreator = creator
            };

        private static User NewUser(string id, string email, string first, string last)
            => new() { ItemId = id, Email = email, FirstName = first, LastName = last, Active = true, IsVerified = true };

        [Fact]
        public async Task GetPeoplesAsync_ReturnsDistinctPeopleWithDetailsAndOwnership()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var tenantA = "tA-" + suffix;
            var tenantB = "tB-" + suffix;
            var owner = "owner-" + suffix;
            var member = "member-" + suffix;
            // Context user is the owner so IsOwner resolves true.
            using var _ = new IntegrationContext(suffix, userId: owner);

            _projectRepo.Setup(r => r.GetProjectIdsByGroupId("grp-" + suffix))
                        .ReturnsAsync(new List<string> { tenantA, tenantB });

            await InsertPeopleAsync(
                Person(owner, tenantA, "owner@x.com", creator: true),
                Person(owner, tenantB, "owner@x.com", creator: true),
                Person(member, tenantA, "member@x.com"));
            await InsertUsersAsync(
                NewUser(owner, "owner@x.com", "Olivia", "Owner"),
                NewUser(member, "member@x.com", "Mike", "Member"));

            var (peoples, totalCount, peoplesTotalCount, isOwner) = await NewRepository().GetPeoplesAsync(
                new GetPeoplesRequest { ProjectGroupId = "grp-" + suffix, Page = 0, PageSize = 10 });

            totalCount.Should().Be(3);
            peoplesTotalCount.Should().Be(2);
            isOwner.Should().BeTrue();
            peoples.Should().Contain(p => p.peopleDetails.Email == "owner@x.com");
            peoples.Should().Contain(p => p.peopleDetails.FirstName == "Mike");
        }

        [Fact]
        public async Task GetPeoplesAsync_FlagsOnlyDeactivatedPeopleAsInactive()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var tenant = "t-" + suffix;
            using var _ = new IntegrationContext("ctx-" + suffix);
            _projectRepo.Setup(r => r.GetProjectIdsByGroupId("grp-" + suffix))
                        .ReturnsAsync(new List<string> { tenant });

            var deactivated = NewUser("off-" + suffix, "off@x.com", "Off", "User");
            deactivated.Active = false;
            deactivated.Status = UserLifecycleStatus.Disabled;
            deactivated.DeactivatedAtUtc = DateTime.UtcNow;
            // Invited, never activated: still active, and may get a fresh activation mail.
            var pending = NewUser("pending-" + suffix, "pending@x.com", "Pen", "Ding");
            pending.Active = false;
            pending.IsVerified = false;

            await InsertPeopleAsync(
                Person("on-" + suffix, tenant, "on@x.com"),
                Person(deactivated.ItemId, tenant, "off@x.com"),
                Person(pending.ItemId, tenant, "pending@x.com", confirmed: false));
            await InsertUsersAsync(NewUser("on-" + suffix, "on@x.com", "On", "User"), deactivated, pending);

            var (peoples, _, _, _) = await NewRepository().GetPeoplesAsync(
                new GetPeoplesRequest { ProjectGroupId = "grp-" + suffix, Page = 0, PageSize = 10 });

            var byEmail = peoples.ToDictionary(p => p.peopleDetails.Email!, p => p.peopleDetails);
            byEmail["on@x.com"].IsActive.Should().BeTrue();
            byEmail["off@x.com"].IsActive.Should().BeFalse();
            byEmail["off@x.com"].AllowResendActivation.Should().BeFalse();
            byEmail["pending@x.com"].IsActive.Should().BeTrue();
            byEmail["pending@x.com"].AllowResendActivation.Should().BeTrue();
        }

        [Fact]
        public async Task GetPeoplesAsync_SearchByEmail_FiltersOnProjectPeople()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var tenant = "t-" + suffix;
            using var _ = new IntegrationContext("ctx-" + suffix);
            _projectRepo.Setup(r => r.GetProjectIdsByGroupId("grp-" + suffix))
                        .ReturnsAsync(new List<string> { tenant });

            await InsertPeopleAsync(
                Person("u1-" + suffix, tenant, "alice@example.com"),
                Person("u2-" + suffix, tenant, "bob@example.com"));
            await InsertUsersAsync(
                NewUser("u1-" + suffix, "alice@example.com", "Alice", "A"),
                NewUser("u2-" + suffix, "bob@example.com", "Bob", "B"));

            var (peoples, _, peoplesTotalCount, _) = await NewRepository().GetPeoplesAsync(
                new GetPeoplesRequest
                {
                    ProjectGroupId = "grp-" + suffix,
                    Page = 0,
                    PageSize = 10,
                    Filter = "alice",
                    SearchField = PeopleSearchFields.Email
                });

            peoplesTotalCount.Should().Be(1);
            peoples.Should().ContainSingle(p => p.peopleDetails.Email == "alice@example.com");
        }

        [Fact]
        public async Task UserIdFilterReturnsEveryRowOfThatMemberOnlyAsync()
        {
            // The People detail page reads one member by id. The email search it used before missed
            // an owner's own row, so the id filter must find every environment row of the member.
            var suffix = Guid.NewGuid().ToString("N");
            var tenantA = "tA-" + suffix;
            var tenantB = "tB-" + suffix;
            var owner = "owner-" + suffix;
            var member = "member-" + suffix;
            using var _ = new IntegrationContext("ctx-" + suffix, userId: owner);
            _projectRepo.Setup(r => r.GetProjectIdsByGroupId("grp-" + suffix))
                        .ReturnsAsync(new List<string> { tenantA, tenantB });

            await InsertPeopleAsync(
                Person(owner, tenantA, "owner@x.com", creator: true),
                Person(owner, tenantB, "owner@x.com", creator: true),
                Person(member, tenantA, "member@x.com"));
            await InsertUsersAsync(
                NewUser(owner, "owner@x.com", "Olivia", "Owner"),
                NewUser(member, "member@x.com", "Mike", "Member"));

            var (peoples, totalCount, peoplesTotalCount, isOwner) = await NewRepository().GetPeoplesAsync(
                new GetPeoplesRequest { ProjectGroupId = "grp-" + suffix, Page = 0, PageSize = 100, UserId = owner });

            totalCount.Should().Be(2);
            peoplesTotalCount.Should().Be(1);
            isOwner.Should().BeTrue();
            peoples.Select(p => p.TenantId).Should().BeEquivalentTo([tenantA, tenantB]);
            peoples.Should().OnlyContain(p => p.peopleDetails.UserId == owner && p.peopleDetails.FirstName == "Olivia");
            // The service groups rows by the details record, so both rows must carry equal details.
            peoples.Select(p => p.peopleDetails).Distinct().Should().ContainSingle();
        }

        [Fact]
        public async Task UserIdFilterDoesNotReachOutsideTheGroupAsync()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var tenant = "t-" + suffix;
            var otherTenant = "other-" + suffix;
            var outsider = "outsider-" + suffix;
            using var _ = new IntegrationContext("ctx-" + suffix);
            _projectRepo.Setup(r => r.GetProjectIdsByGroupId("grp-" + suffix))
                        .ReturnsAsync(new List<string> { tenant });

            // The outsider is a member of another group's environment only.
            await InsertPeopleAsync(
                Person("member-" + suffix, tenant, "member@x.com"),
                Person(outsider, otherTenant, "outsider@x.com"));
            await InsertUsersAsync(
                NewUser("member-" + suffix, "member@x.com", "Mike", "Member"),
                NewUser(outsider, "outsider@x.com", "Oscar", "Outsider"));

            var (peoples, totalCount, peoplesTotalCount, _) = await NewRepository().GetPeoplesAsync(
                new GetPeoplesRequest { ProjectGroupId = "grp-" + suffix, Page = 0, PageSize = 100, UserId = outsider });

            peoples.Should().BeEmpty();
            totalCount.Should().Be(0);
            peoplesTotalCount.Should().Be(0);
        }

        [Fact]
        public async Task PeopleCarryLastLoginAndCreatedDateNullWhenUnsetAsync()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var tenant = "t-" + suffix;
            using var _ = new IntegrationContext("ctx-" + suffix);
            _projectRepo.Setup(r => r.GetProjectIdsByGroupId("grp-" + suffix))
                        .ReturnsAsync(new List<string> { tenant });

            var created = new DateTime(2025, 7, 3, 14, 18, 41, DateTimeKind.Utc);
            var lastLogin = new DateTime(2026, 12, 21, 12, 32, 52, DateTimeKind.Utc);
            var signedIn = NewUser("in-" + suffix, "in@x.com", "Sig", "Nedin");
            signedIn.CreatedDate = created;
            signedIn.LastLoggedInTime = lastLogin;
            // Invited, never signed in: IAM leaves LastLoggedInTime at its default.
            var invited = NewUser("new-" + suffix, "new@x.com", "New", "Comer");
            invited.CreatedDate = created;

            await InsertPeopleAsync(
                Person(signedIn.ItemId, tenant, "in@x.com"),
                Person(invited.ItemId, tenant, "new@x.com", confirmed: false));
            await InsertUsersAsync(signedIn, invited);

            var (peoples, _, _, _) = await NewRepository().GetPeoplesAsync(
                new GetPeoplesRequest { ProjectGroupId = "grp-" + suffix, Page = 0, PageSize = 10 });

            var byEmail = peoples.ToDictionary(p => p.peopleDetails.Email!, p => p.peopleDetails);
            byEmail["in@x.com"].LastLoggedInTime.Should().Be(lastLogin);
            byEmail["in@x.com"].CreatedDate.Should().Be(created);
            byEmail["new@x.com"].LastLoggedInTime.Should().BeNull();
            byEmail["new@x.com"].CreatedDate.Should().Be(created);
        }

        [Fact]
        public async Task GetPeoplesAsync_SearchByName_UsesUsersCollection()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var tenant = "t-" + suffix;
            using var _ = new IntegrationContext("ctx-" + suffix);
            _projectRepo.Setup(r => r.GetProjectIdsByGroupId("grp-" + suffix))
                        .ReturnsAsync(new List<string> { tenant });

            await InsertPeopleAsync(
                Person("u1-" + suffix, tenant, "carol@example.com"),
                Person("u2-" + suffix, tenant, "dave@example.com"));
            await InsertUsersAsync(
                NewUser("u1-" + suffix, "carol@example.com", "Carol", "Zephyr"),
                NewUser("u2-" + suffix, "dave@example.com", "Dave", "Young"));

            var (peoples, _, peoplesTotalCount, _) = await NewRepository().GetPeoplesAsync(
                new GetPeoplesRequest
                {
                    ProjectGroupId = "grp-" + suffix,
                    Page = 0,
                    PageSize = 10,
                    Filter = "Zephyr",
                    SearchField = PeopleSearchFields.Name
                });

            peoplesTotalCount.Should().Be(1);
            peoples.Should().ContainSingle(p => p.peopleDetails.LastName == "Zephyr");
        }

        [Fact]
        public async Task GetPeoplesAsync_ConfirmedFilter_ExcludesUnconfirmed()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var tenant = "t-" + suffix;
            using var _ = new IntegrationContext("ctx-" + suffix);
            _projectRepo.Setup(r => r.GetProjectIdsByGroupId("grp-" + suffix))
                        .ReturnsAsync(new List<string> { tenant });

            await InsertPeopleAsync(
                Person("u1-" + suffix, tenant, "conf@example.com", confirmed: true),
                Person("u2-" + suffix, tenant, "pending@example.com", confirmed: false));
            await InsertUsersAsync(
                NewUser("u1-" + suffix, "conf@example.com", "C", "One"),
                NewUser("u2-" + suffix, "pending@example.com", "P", "Two"));

            var (_, _, peoplesTotalCount, _) = await NewRepository().GetPeoplesAsync(
                new GetPeoplesRequest
                {
                    ProjectGroupId = "grp-" + suffix,
                    Page = 0,
                    PageSize = 10,
                    IsInvitationConfirmed = true
                });

            peoplesTotalCount.Should().Be(1);
        }

        [Fact]
        public async Task GetPeoplesAsync_NoMatches_ReturnsEmpty()
        {
            var suffix = Guid.NewGuid().ToString("N");
            using var _ = new IntegrationContext("ctx-" + suffix);
            _projectRepo.Setup(r => r.GetProjectIdsByGroupId("grp-" + suffix))
                        .ReturnsAsync(new List<string> { "unused-" + suffix });

            var (peoples, totalCount, peoplesTotalCount, isOwner) = await NewRepository().GetPeoplesAsync(
                new GetPeoplesRequest { ProjectGroupId = "grp-" + suffix, Page = 0, PageSize = 10 });

            peoples.Should().BeEmpty();
            totalCount.Should().Be(0);
            peoplesTotalCount.Should().Be(0);
            isOwner.Should().BeFalse();
        }

        [Fact]
        public async Task GetProjectByIdAsync_ReturnsTenant()
        {
            var suffix = Guid.NewGuid().ToString("N");
            using var _ = new IntegrationContext("ctx-" + suffix);
            await _fixture.Collection<Tenant>("Tenants").InsertOneAsync(new Tenant
            {
                ItemId = "p-" + suffix,
                TenantId = "tid-" + suffix,
                Name = "Proj",
                DbConnectionString = "x",
                JwtTokenParameters = new JwtTokenParameters { IssueDate = DateTime.UtcNow, PrivateCertificatePassword = "p" }
            });

            var result = await NewRepository().GetProjectByIdAsync("tid-" + suffix);

            result.Should().NotBeNull();
            result.TenantId.Should().Be("tid-" + suffix);
        }

        [Fact]
        public async Task GetProjectByIdAsync_SkipsDeletedRowWithSameTenantId()
        {
            var suffix = Guid.NewGuid().ToString("N");
            using var _ = new IntegrationContext("ctx-" + suffix);
            await _fixture.Collection<Tenant>("Tenants").InsertManyAsync(new[]
            {
                NewTenantRow("old-" + suffix, "tid-" + suffix, "Deleted", isDisabled: true),
                NewTenantRow("new-" + suffix, "tid-" + suffix, "Live", isDisabled: false)
            });

            var result = await NewRepository().GetProjectByIdAsync("tid-" + suffix);

            result.Should().NotBeNull();
            result.ItemId.Should().Be("new-" + suffix);
        }

        [Fact]
        public async Task GetProjectByIdAsync_OnlyDeletedRow_ReturnsNull()
        {
            var suffix = Guid.NewGuid().ToString("N");
            using var _ = new IntegrationContext("ctx-" + suffix);
            await _fixture.Collection<Tenant>("Tenants").InsertOneAsync(
                NewTenantRow("old-" + suffix, "tid-" + suffix, "Deleted", isDisabled: true));

            var result = await NewRepository().GetProjectByIdAsync("tid-" + suffix);

            result.Should().BeNull();
        }

        private static Tenant NewTenantRow(string itemId, string tenantId, string name, bool isDisabled) => new()
        {
            ItemId = itemId,
            TenantId = tenantId,
            Name = name,
            IsDisabled = isDisabled,
            DbConnectionString = "x",
            JwtTokenParameters = new JwtTokenParameters { IssueDate = DateTime.UtcNow, PrivateCertificatePassword = "p" }
        };

        [Fact]
        public async Task Users_GetByEmailListAndById()
        {
            var suffix = Guid.NewGuid().ToString("N");
            using var _ = new IntegrationContext("ctx-" + suffix);
            await InsertUsersAsync(
                NewUser("u1-" + suffix, "e1-" + suffix + "@x.com", "F1", "L1"),
                NewUser("u2-" + suffix, "e2-" + suffix + "@x.com", "F2", "L2"));

            var repo = NewRepository();
            var byEmails = await repo.GetUsersByEmailAsync(new List<string> { "e1-" + suffix + "@x.com" });
            var byId = await repo.GetUserByIdAsync("u2-" + suffix);
            var byEmail = await repo.GetUserByEmailAsync("e2-" + suffix + "@x.com");

            byEmails.Should().ContainSingle();
            byId.FirstName.Should().Be("F2");
            byEmail.ItemId.Should().Be("u2-" + suffix);
        }

        [Fact]
        public async Task InsertRemoveUpdateProjectPeople_Lifecycle()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var tenant = "t-" + suffix;
            using var _ = new IntegrationContext("ctx-" + suffix);
            var repo = NewRepository();

            var p1 = Person("u1-" + suffix, tenant, "p1@x.com", confirmed: false);
            var p2 = Person("u1-" + suffix, tenant, "p1@x.com", confirmed: false);
            (await repo.InsertPeoplesAsync(new List<ProjectPeople> { p1, p2 })).Should().BeTrue();

            (await repo.UpdateProjectPeoples(new List<string> { p1.ItemId })).Should().BeTrue();
            var reloaded = await repo.GetProjectPeopleAsync(p1.ItemId);
            reloaded.IsInvitationConfirmed.Should().BeTrue();

            (await repo.GetProjectPeoplesAsync("u1-" + suffix, new List<string> { tenant })).Should().HaveCount(2);
            (await repo.GetProjectPeopleByTenantIdAndUserIdAsync(tenant, "u1-" + suffix)).Should().NotBeNull();

            (await repo.RemovePeoplesAsync("p1@x.com", new List<string> { tenant })).Should().BeTrue();
            (await repo.GetProjectPeoplesAsync("u1-" + suffix, new List<string> { tenant })).Should().BeEmpty();
        }

        [Fact]
        public async Task IsOwner_And_UpdateOwnership()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var tenant = "t-" + suffix;
            var user = "u-" + suffix;
            using var _ = new IntegrationContext("ctx-" + suffix);
            var repo = NewRepository();
            var person = Person(user, tenant, "own@x.com", creator: true);
            await InsertPeopleAsync(person);

            (await repo.IsOwner(user, new List<string> { tenant })).Should().BeTrue();
            (await repo.IsOwner("someone-else", new List<string> { tenant })).Should().BeFalse();

            (await repo.UpdateProjectPeopleOwnerShipAsync(new List<string> { person.ItemId }, false)).Should().BeTrue();
            (await repo.IsOwner(user, new List<string> { tenant })).Should().BeFalse();
        }

        [Fact]
        public async Task IsOwner_IsFalse_ForAnEmptyTenantList()
        {
            using var _ = new IntegrationContext("ctx-" + Guid.NewGuid().ToString("N"));
            (await NewRepository().IsOwner("u1", new List<string>())).Should().BeFalse();
        }

        [Fact]
        public async Task ProjectPeoples_IsReadFromTheRootDb_WhenImpersonating()
        {
            // Every request made from inside a project is impersonated, so BlocksContext.TenantId
            // is the project's own tenant and the bare IDbContextProvider.GetCollection resolves
            // to that project's database. ProjectPeoples is never written there -- ProjectRepository
            // pins all of its writes to the root database -- so these reads came back empty, and
            // because ProjectAccessService decides ownership from exactly these rows, the owner of
            // a project was refused as a non-member of it: Project/Create and Project/Disable both
            // answered "Only the project owner can do this" with rows=0; ownerRows=0.
            var suffix = Guid.NewGuid().ToString("N");
            var tenant = "t-" + suffix;
            var user = "u-" + suffix;

            var provider = new SplitDatabaseContextProvider(_fixture.Client, _fixture.Database, "tenantdb_" + suffix);
            using var _ = new BlocksTestContext(tenantId: tenant, userId: user, impersonated: true,
                                                originalTenantId: "root-" + suffix);
            var repo = NewRepository(provider);

            // Written the way provisioning writes it: through the root database, not through the
            // repository under test.
            await InsertPeopleAsync(Person(user, tenant, "own@x.com", creator: true));

            (await repo.GetProjectPeoplesAsync(user, new List<string> { tenant })).Should().HaveCount(1);
            (await repo.IsOwner(user, new List<string> { tenant })).Should().BeTrue();
            (await repo.GetProjectPeopleByTenantIdAndUserIdAsync(tenant, user)).Should().NotBeNull();

            provider.Drop();
        }

        // ---------- SPEC36: environment grants ----------

        private Task<MongoDB.Bson.BsonDocument> RawRowAsync(string itemId) =>
            _fixture.Collection<MongoDB.Bson.BsonDocument>("ProjectPeoples")
                .Find(Builders<MongoDB.Bson.BsonDocument>.Filter.Eq("_id", itemId)).FirstOrDefaultAsync();

        [Fact]
        public async Task InsertPeoplesAsync_ARowWithoutGrants_LeavesTheFieldAbsent_C6()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var row = Person("u-" + suffix, "t-" + suffix, "a@x.com");

            await NewRepository().InsertPeoplesAsync([row]);

            (await RawRowAsync(row.ItemId)).Contains("FeatureGrants").Should().BeFalse();
        }

        [Fact]
        public async Task SaveGrantsAsync_WritesEachRow_InOneBulkWrite_AndKeepsWhatIsNull()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var dev = Person("u-" + suffix, "dev-" + suffix, "a@x.com");
            var prod = Person("u-" + suffix, "prod-" + suffix, "a@x.com");
            dev.AccessPolicies = ["people::view"];
            prod.FeatureGrants = ["secrets::view"];
            await InsertPeopleAsync(dev, prod);
            using var _ = new IntegrationContext(suffix, userId: "owner-" + suffix);

            var saved = await NewRepository().SaveGrantsAsync(
            [
                new ProjectPeopleGrantUpdate(dev.ItemId, null, ["*"]),
                new ProjectPeopleGrantUpdate(prod.ItemId, ["people::invite", "people::view"], null),
                new ProjectPeopleGrantUpdate("nothing-to-do", null, null),
            ]);

            saved.Should().BeTrue();
            var storedDev = await NewRepository().GetProjectPeopleAsync(dev.ItemId);
            storedDev.FeatureGrants.Should().Equal("*");
            storedDev.AccessPolicies.Should().Equal("people::view");
            storedDev.LastUpdatedBy.Should().Be("owner-" + suffix);
            var storedProd = await NewRepository().GetProjectPeopleAsync(prod.ItemId);
            storedProd.FeatureGrants.Should().Equal("secrets::view");
            storedProd.AccessPolicies.Should().Equal("people::invite", "people::view");
        }

        [Fact]
        public async Task SaveGrantsAsync_WithNothingToWrite_WritesNothing()
        {
            (await NewRepository().SaveGrantsAsync([new ProjectPeopleGrantUpdate("x", null, null)])).Should().BeFalse();
            (await NewRepository().SaveGrantsAsync([])).Should().BeFalse();
        }

        [Fact]
        public async Task SaveGrantsAsync_AnEmptyList_IsStoredAsEmpty_NotRemoved()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var row = Person("u-" + suffix, "t-" + suffix, "a@x.com");
            await InsertPeopleAsync(row);

            await NewRepository().SaveGrantsAsync([new ProjectPeopleGrantUpdate(row.ItemId, null, [])]);

            var raw = await RawRowAsync(row.ItemId);
            raw["FeatureGrants"].AsBsonArray.Should().BeEmpty();
        }

        [Fact]
        public async Task DemoteOwnerRowsAsync_TakesOwnership_AndLeavesFullAccess()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var row = Person("u-" + suffix, "t-" + suffix, "a@x.com", creator: true);
            await InsertPeopleAsync(row);

            (await NewRepository().DemoteOwnerRowsAsync([row.ItemId])).Should().BeTrue();
            (await NewRepository().DemoteOwnerRowsAsync([])).Should().BeFalse();

            var stored = await NewRepository().GetProjectPeopleAsync(row.ItemId);
            stored.IsCreator.Should().BeFalse();
            stored.FeatureGrants.Should().Equal("*");
            stored.IsInvitationConfirmed.Should().BeTrue();
        }

        [Fact]
        public async Task GetOwnerUserIdAsync_FindsTheOwnerRow_OfTheGivenEnvironments()
        {
            var suffix = Guid.NewGuid().ToString("N");
            await InsertPeopleAsync(
                Person("member-" + suffix, "t-" + suffix, "m@x.com"),
                Person("owner-" + suffix, "t-" + suffix, "o@x.com", creator: true));

            (await NewRepository().GetOwnerUserIdAsync(["t-" + suffix])).Should().Be("owner-" + suffix);
            (await NewRepository().GetOwnerUserIdAsync(["other-" + suffix])).Should().BeNull();
            (await NewRepository().GetOwnerUserIdAsync([])).Should().BeNull();
        }

        [Fact]
        public async Task GetRootUserByIdAsync_ReadsTheRootTenantsUsers_WhateverTheTokensTenant_C18()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var tenantDb = _fixture.Client.GetDatabase("tenantdb_" + suffix[..12]);
            var provider = new Mock<IDbContextProvider>();
            provider.Setup(p => p.GetDatabase(It.IsAny<string>(), "BlocksRootDb", It.IsAny<bool>())).Returns(_fixture.Database);
            provider.Setup(p => p.GetDatabase("root-tenant")).Returns(_fixture.Database);
            provider.Setup(p => p.GetCollection<User>("Users")).Returns(tenantDb.GetCollection<User>("Users"));
            var configuration = new Mock<Microsoft.Extensions.Configuration.IConfiguration>();
            configuration.Setup(c => c["RootTenantId"]).Returns("root-tenant");
            var secret = new Mock<IBlocksSecret>();
            secret.SetupGet(s => s.DatabaseConnectionString).Returns("mongodb://localhost:27017");
            secret.SetupGet(s => s.RootDatabaseName).Returns("BlocksRootDb");
            await InsertUsersAsync(NewUser("owner-" + suffix, "o@x.com", "Mira", "Castellan"));

            var withRoot = new PeopleRepository(provider.Object, _tenants.Object, _projectRepo.Object, secret.Object, configuration.Object);
            var withoutRoot = new PeopleRepository(provider.Object, _tenants.Object, _projectRepo.Object, secret.Object);

            (await withRoot.GetRootUserByIdAsync("owner-" + suffix))!.FirstName.Should().Be("Mira");
            (await withoutRoot.GetRootUserByIdAsync("owner-" + suffix)).Should().BeNull();
            (await withRoot.GetRootUserByIdAsync(" ")).Should().BeNull();
            await _fixture.Client.DropDatabaseAsync(tenantDb.DatabaseNamespace.DatabaseName);
        }

        [Fact]
        public async Task GetPeoplesAsync_CarriesEachRowsGrants()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var tenant = "t-" + suffix;
            using var _ = new IntegrationContext(suffix, userId: "owner-" + suffix);
            _projectRepo.Setup(r => r.GetProjectIdsByGroupId("grp-" + suffix)).ReturnsAsync(new List<string> { tenant });
            var withGrants = Person("a-" + suffix, tenant, "a@x.com");
            withGrants.FeatureGrants = ["secrets::view"];
            await InsertPeopleAsync(withGrants, Person("b-" + suffix, tenant, "b@x.com"));

            var (peoples, _, _, _) = await NewRepository().GetPeoplesAsync(new GetPeoplesRequest { ProjectGroupId = "grp-" + suffix, Page = 0, PageSize = 10 });

            peoples.Single(p => p.ItemId == withGrants.ItemId).FeatureGrants.Should().Equal("secrets::view");
            peoples.Single(p => p.ItemId != withGrants.ItemId).FeatureGrants.Should().BeNull();
        }

    }
}
