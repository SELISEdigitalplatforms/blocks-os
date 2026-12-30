using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Blocks.Genesis;
using Identifier.DomainService.Dtos;
using Identifier.DomainService.Entities;
using Identifier.DomainService.Projects;
using Identifier.DomainService.Shared;
using Identifier.DomainService.Shared.Entities;
using Identifier.DomainService.Shared.Services;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using Blocks.TestSupport;
using Blocks.Genesis.Entities.Os;

namespace Identifier.DomainService.Tests.Integration
{
    [Collection(MongoIntegrationCollection.Name)]
    public class ProjectRepositoryTests
    {
        private const string PlainConnection = "mongodb://x";
        private readonly MongoIntegrationFixture _fixture;

        public ProjectRepositoryTests(MongoIntegrationFixture fixture)
        {
            _fixture = fixture;
        }

        private ProjectRepository NewRepository() => NewRepository(_fixture.DbContextProvider);

        private ProjectRepository NewRepository(IDbContextProvider provider, IEncodingService? encodingService = null,
            ITenantDbConnectionProtector? connectionProtector = null)
        {
            var secret = new Mock<IBlocksSecret>();
            secret.SetupGet(s => s.DatabaseConnectionString).Returns("mongodb://localhost:27017");
            secret.SetupGet(s => s.RootDatabaseName).Returns("BlocksRootDb");
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { { "KbtclIdentifier", ".blocks.dev" } })
                .Build();
            var encoding = new Mock<IEncodingService>();
            encoding.Setup(e => e.EncodeToBase26Async(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()))
                    .ReturnsAsync("abcde");
            return new ProjectRepository(provider, config, secret.Object, encodingService ?? encoding.Object, Mock.Of<IDataGatewayRootProvisioner>(), new Blocks.TestSupport.PassThroughBlocksDataAccess(), Mock.Of<IStorageConfigurationSeedCopier>(), Mock.Of<IMailConfigurationSeedCopier>(),
                connectionProtector ?? Blocks.TestSupport.TestTenantDbKeys.NoKey());
        }

        // The real encoder over the same throwaway database, for tests about the urls it produces.
        private Identifier.DomainService.Shared.Utilities.EncodingService RealEncoding()
        {
            var secret = new Mock<IBlocksSecret>();
            secret.SetupGet(s => s.DatabaseConnectionString).Returns("mongodb://localhost:27017");
            secret.SetupGet(s => s.RootDatabaseName).Returns("BlocksRootDb");
            return new Identifier.DomainService.Shared.Utilities.EncodingService(_fixture.DbContextProvider, secret.Object);
        }

        private static string UserOf(string tenant) => "user-" + tenant;

        private static Tenant NewTenant(string itemId, string group, string createdBy,
            string? tenantId = null, string? domain = null, string name = "Proj",
            bool verified = false, DomainType domainType = DomainType.Unspecified)
            => new()
            {
                ItemId = itemId,
                TenantId = tenantId ?? itemId,
                TenantGroupId = group,
                CreatedBy = createdBy,
                Name = name,
                Environment = "dev",
                DbConnectionString = PlainConnection,
                IsDisabled = false,
                JwtTokenParameters = new JwtTokenParameters
                {
                    IssueDate = DateTime.UtcNow,
                    PrivateCertificatePassword = "pwd"
                },
                Applications = domain == null
                    ? new List<Applications>()
                    : new List<Applications> { new() { Domain = domain, IsDomainVerified = verified, DomainType = domainType } }
            };

        private Task InsertTenantsAsync(params Tenant[] tenants)
            => _fixture.Collection<Tenant>("Tenants").InsertManyAsync(tenants);

        private Task InsertProjectsAsync(params Project[] projects)
            => _fixture.Collection<Project>("Tenants").InsertManyAsync(projects);

        [Fact]
        public async Task InsertAndGetById_RoundTrips()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();
            var project = NewTenant("proj-" + tenant, "grp-" + tenant, UserOf(tenant));

            await repo.InsertProjectAsync(project);
            var loaded = await repo.GetByIdAsync(project.ItemId);

            loaded.Should().NotBeNull();
            loaded.ItemId.Should().Be(project.ItemId);
        }

        // The worker holds the tenant as it was at creation. Saving the certificate path must
        // not put back the host list from then.
        [Fact]
        public async Task SetPublicCertificatePathAsync_SetsThePathAndKeepsLaterChanges()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();
            var stored = NewTenant("cert-" + tenant, "grp-" + tenant, UserOf(tenant), domain: "https://app.example.com");
            await repo.InsertProjectAsync(stored);
            stored.Applications.Add(new Applications { Domain = "https://app-repo.example.com" });
            await repo.UpdateProjectAsync(stored);

            await repo.SetPublicCertificatePathAsync(stored.ItemId, "https://download/cert");

            var loaded = await repo.GetByIdAsync(stored.ItemId);
            loaded.JwtTokenParameters.PublicCertificatePath.Should().Be("https://download/cert");
            loaded.Applications.Select(a => a.Domain).Should().Equal("https://app.example.com", "https://app-repo.example.com");
        }

        [Fact]
        public async Task GetByGroupIdAsync_ReturnsAllInGroup()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var group = "grp-" + tenant;
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();
            await repo.InsertProjectAsync(NewTenant("a-" + tenant, group, UserOf(tenant)));
            await repo.InsertProjectAsync(NewTenant("b-" + tenant, group, UserOf(tenant)));

            var result = await repo.GetByGroupIdAsync(group);

            result.Should().HaveCount(2);
        }

        // Deleting an environment only disables its row, so the group still holds it.
        [Fact]
        public async Task GetByGroupIdAsync_LeavesOutDisabledEnvironments()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var group = "grp-" + tenant;
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();
            var deleted = NewTenant("b-" + tenant, group, UserOf(tenant));
            deleted.IsDisabled = true;
            await InsertTenantsAsync(NewTenant("a-" + tenant, group, UserOf(tenant)), deleted);

            var result = await repo.GetByGroupIdAsync(group);

            result.Should().ContainSingle().Which.ItemId.Should().Be("a-" + tenant);
        }

        [Fact]
        public async Task GetByDomainAsync_MatchesApplicationDomain()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var domain = "app-" + tenant + ".example.com";
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();
            await repo.InsertProjectAsync(NewTenant("d-" + tenant, "grp-" + tenant, UserOf(tenant), domain: domain));

            var result = await repo.GetByDomainAsync(domain);

            result.Should().NotBeNull();
            result.Applications.Should().Contain(a => a.Domain == domain);
        }

        [Fact]
        public async Task IsCustomDomainVerifiedByAnotherProjectAsync_MatchesEveryStoredForm_ButNotTheSameProject()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var host = "app-" + tenant + ".example.com";
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();
            await repo.InsertProjectAsync(NewTenant("s-" + tenant, "grp-" + tenant, UserOf(tenant), domain: "HTTPS://" + host.ToUpperInvariant() + "/", verified: true));

            (await repo.IsCustomDomainVerifiedByAnotherProjectAsync(host, "other-" + tenant)).Should().BeTrue();
            (await repo.IsCustomDomainVerifiedByAnotherProjectAsync(host, "s-" + tenant)).Should().BeFalse();
            (await repo.IsCustomDomainVerifiedByAnotherProjectAsync("x" + host, "other-" + tenant)).Should().BeFalse();
        }

        // Adding a domain is only a claim; verifying it is what takes it.
        [Fact]
        public async Task IsCustomDomainVerifiedByAnotherProjectAsync_IgnoresADomainThatIsOnlyAdded()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var host = "app-" + tenant + ".example.com";
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();
            // A verified domain beside it must not make the unverified one count.
            var claiming = NewTenant("claim-" + tenant, "grp-" + tenant, UserOf(tenant), domain: "https://" + host, domainType: DomainType.Custom);
            claiming.Applications.Add(new Applications { Domain = "https://other-" + host, IsDomainVerified = true, DomainType = DomainType.Custom });
            await InsertTenantsAsync(claiming);

            (await repo.IsCustomDomainVerifiedByAnotherProjectAsync(host, "other-" + tenant)).Should().BeFalse();

            await InsertTenantsAsync(NewTenant("owner-" + tenant, "grp2-" + tenant, UserOf(tenant), domain: "https://" + host, verified: true, domainType: DomainType.Custom));

            (await repo.IsCustomDomainVerifiedByAnotherProjectAsync(host, "other-" + tenant)).Should().BeTrue();
        }

        // Platform hosts are not checked, whether the host or the stored type says so.
        [Theory]
        [InlineData(".dev.slsblx.com", DomainType.PlatformSubdomain)]
        [InlineData(".seliseblocks.com", DomainType.Unspecified)]
        [InlineData(".example.com", DomainType.PlatformSubdomain)]
        [InlineData(".example.com", DomainType.PlatformDefault)]
        public async Task IsCustomDomainVerifiedByAnotherProjectAsync_IgnoresPlatformHosts(string suffix, DomainType storedType)
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var host = "app-" + tenant + suffix;
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();
            await InsertTenantsAsync(NewTenant("p-" + tenant, "grp-" + tenant, UserOf(tenant), domain: "https://" + host, verified: true, domainType: storedType));

            (await repo.IsCustomDomainVerifiedByAnotherProjectAsync(host, "other-" + tenant)).Should().BeFalse();
        }

        // A disabled project has given its hosts up, so only a live one holds a domain.
        [Fact]
        public async Task IsCustomDomainVerifiedByAnotherProjectAsync_IgnoresDisabledProjects()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var host = "app-" + tenant + ".example.com";
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();
            var disabled = NewTenant("off-" + tenant, "grp-" + tenant, UserOf(tenant), domain: "https://" + host, verified: true);
            disabled.IsDisabled = true;
            await InsertTenantsAsync(disabled);

            (await repo.IsCustomDomainVerifiedByAnotherProjectAsync(host, "other-" + tenant)).Should().BeFalse();

            await InsertTenantsAsync(NewTenant("on-" + tenant, "grp2-" + tenant, UserOf(tenant), domain: host, verified: true));

            (await repo.IsCustomDomainVerifiedByAnotherProjectAsync(host, "other-" + tenant)).Should().BeTrue();
        }

        // Older rows have no IsDisabled field at all; they are live and still hold their domain.
        [Fact]
        public async Task IsCustomDomainVerifiedByAnotherProjectAsync_CountsAProjectWithoutTheDisabledFlag()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var host = "app-" + tenant + ".example.com";
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();
            await InsertTenantsAsync(NewTenant("legacy-" + tenant, "grp-" + tenant, UserOf(tenant), domain: host, verified: true));
            var unset = await _fixture.Collection<BsonDocument>("Tenants").UpdateOneAsync(
                Builders<BsonDocument>.Filter.Eq("TenantId", "legacy-" + tenant),
                Builders<BsonDocument>.Update.Unset("IsDisabled"));
            unset.ModifiedCount.Should().Be(1);

            (await repo.IsCustomDomainVerifiedByAnotherProjectAsync(host, "other-" + tenant)).Should().BeTrue();
        }

        [Fact]
        public async Task UpdateProjectAsync_ReplacesDocument()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();
            var project = NewTenant("u-" + tenant, "grp-" + tenant, UserOf(tenant), name: "Before");
            await repo.InsertProjectAsync(project);

            project.Name = "After";
            await repo.UpdateProjectAsync(project);

            var loaded = await repo.GetByIdAsync(project.ItemId);
            loaded.Name.Should().Be("After");
        }

        private async Task<string> StoredConnectionAsync(string itemId) =>
            (await _fixture.Collection<BsonDocument>("Tenants").Find(new BsonDocument("_id", itemId)).SingleAsync())
                [nameof(Tenant.DbConnectionString)].AsString;

        [Fact]
        public async Task InsertProjectAsync_WithKey_StoresEncrypted_AndLeavesCallerObjectPlain()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository(_fixture.DbContextProvider, connectionProtector: Blocks.TestSupport.TestTenantDbKeys.Protector());
            var project = NewTenant("enc-" + tenant, "grp-" + tenant, UserOf(tenant));

            await repo.InsertProjectAsync(project);

            var stored = await StoredConnectionAsync(project.ItemId);
            stored.Should().StartWith("enc:v1:t1:");
            Blocks.TestSupport.TestTenantDbKeys.Protector().Decrypt(project.TenantId, stored).Should().Be(PlainConnection);
            project.DbConnectionString.Should().Be(PlainConnection, "the caller's object may be the cached tenant and must stay plain");
        }

        // DisableProject and domain verification save a tenant taken from the Genesis cache, which holds the plain string.
        [Fact]
        public async Task UpdateProjectAsync_PlainTenantFromCache_IsStoredEncrypted()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            using var _ = new IntegrationContext(tenant);
            var project = NewTenant("cache-" + tenant, "grp-" + tenant, UserOf(tenant));
            await InsertTenantsAsync(project);

            await NewRepository(_fixture.DbContextProvider, connectionProtector: Blocks.TestSupport.TestTenantDbKeys.Protector())
                .UpdateProjectAsync(project);

            (await StoredConnectionAsync(project.ItemId)).Should().StartWith("enc:v1:");
        }

        [Fact]
        public async Task UpdateProjectAsync_AlreadyEncryptedValue_IsKeptAsStored()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            using var _ = new IntegrationContext(tenant);
            var project = NewTenant("kept-" + tenant, "grp-" + tenant, UserOf(tenant));
            project.DbConnectionString = Blocks.TestSupport.TestTenantDbKeys.Encrypt(project.TenantId, PlainConnection);
            var encrypted = project.DbConnectionString;
            await InsertTenantsAsync(project);
            project.Name = "Renamed";

            await NewRepository(_fixture.DbContextProvider, connectionProtector: Blocks.TestSupport.TestTenantDbKeys.Protector())
                .UpdateProjectAsync(project);

            (await StoredConnectionAsync(project.ItemId)).Should().Be(encrypted);
        }

        // Before the key is configured (rollout), writes stay exactly as they were.
        [Fact]
        public async Task UpdateProjectAsync_NoKey_KeepsPlainValue()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            using var _ = new IntegrationContext(tenant);
            var project = NewTenant("nokey-" + tenant, "grp-" + tenant, UserOf(tenant));
            await InsertTenantsAsync(project);

            await NewRepository().UpdateProjectAsync(project);

            (await StoredConnectionAsync(project.ItemId)).Should().Be(PlainConnection);
        }

        [Fact]
        public async Task SaveRepoInfoAsync_EncryptedStoredValue_OpensProjectDbWithPlainConnection()
        {
            var provider = new Mock<IDbContextProvider>();
            provider.Setup(p => p.GetDatabase(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>())).Returns(Mock.Of<IMongoDatabase>());
            var project = NewTenant("repo-info", "grp-repo-info", "creator");
            project.DbConnectionString = Blocks.TestSupport.TestTenantDbKeys.Encrypt(project.TenantId, "mongodb://project-host");

            await NewRepository(provider.Object, connectionProtector: Blocks.TestSupport.TestTenantDbKeys.Protector())
                .SaveRepoInfoAsync(project, resources: null);

            provider.Verify(p => p.GetDatabase("mongodb://project-host", project.DBName, false), Times.Once);
        }

        [Fact]
        public async Task GetByTenantIdAsync_ReturnsNonDisabledTenant()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();
            var project = NewTenant("t-" + tenant, "grp-" + tenant, UserOf(tenant), tenantId: "tid-" + tenant);
            await repo.InsertProjectAsync(project);

            var loaded = await repo.GetByTenantIdAsync("tid-" + tenant);

            loaded.Should().NotBeNull();
            loaded.TenantId.Should().Be("tid-" + tenant);
        }

        [Fact]
        public async Task StatusTracer_SaveUpsertAndQueries()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();
            var pid = "proj-" + tenant;
            var tracer = new ProjectStatusTracer { ProjectId = pid, IsProjectCreationSuccess = false };

            await repo.SaveStatusTracerAsync(tracer);
            var byId = await repo.GetUnfinishedProjectByIdAsync(pid);
            var all = await repo.GetAllUnfinishedProjectAsync();

            byId.Should().NotBeNull();
            all.Should().Contain(t => t.ProjectId == pid);

            // Upsert flips it to success and it should no longer be unfinished.
            await repo.SaveStatusTracerAsync(new ProjectStatusTracer { ProjectId = pid, IsProjectCreationSuccess = true });
            var afterAll = await repo.GetAllUnfinishedProjectAsync();
            afterAll.Should().NotContain(t => t.ProjectId == pid);
        }

        [Fact]
        public async Task GetOwnedProjectGroupCountAsync_CountsOwnNonDisabledGroups()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var user = UserOf(tenant);
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();
            await InsertProjectsAsync(
                // g1: two live environments — one project.
                new Project { ItemId = "p1-" + tenant, CreatedBy = user, IsDisabled = false, TenantGroupId = "g1-" + tenant, TenantId = "t1-" + tenant },
                new Project { ItemId = "p2-" + tenant, CreatedBy = user, IsDisabled = false, TenantGroupId = "g1-" + tenant, TenantId = "t2-" + tenant },
                // g2: one live environment.
                new Project { ItemId = "p3-" + tenant, CreatedBy = user, IsDisabled = false, TenantGroupId = "g2-" + tenant, TenantId = "t3-" + tenant },
                // g3: only disabled environments — not counted.
                new Project { ItemId = "p4-" + tenant, CreatedBy = user, IsDisabled = true, TenantGroupId = "g3-" + tenant, TenantId = "t4-" + tenant },
                // g4: shared with the user, owned by someone else — not counted.
                new Project { ItemId = "p5-" + tenant, CreatedBy = "other", IsDisabled = false, TenantGroupId = "g4-" + tenant, TenantId = "t5-" + tenant });
            await repo.InsertPeopleAsync(new ProjectPeople { ItemId = "pp1-" + tenant, UserId = user, TenantId = "t1-" + tenant, IsCreator = true });
            await repo.InsertPeopleAsync(new ProjectPeople { ItemId = "pp2-" + tenant, UserId = user, TenantId = "t2-" + tenant, IsCreator = true });
            await repo.InsertPeopleAsync(new ProjectPeople { ItemId = "pp3-" + tenant, UserId = user, TenantId = "t3-" + tenant, IsCreator = true });
            await repo.InsertPeopleAsync(new ProjectPeople { ItemId = "pp4-" + tenant, UserId = user, TenantId = "t4-" + tenant, IsCreator = true });
            await repo.InsertPeopleAsync(new ProjectPeople { ItemId = "pp5-" + tenant, UserId = user, TenantId = "t5-" + tenant, IsCreator = false, IsInvitationConfirmed = true });

            var count = await repo.GetOwnedProjectGroupCountAsync();

            count.Should().Be(2);
        }

        [Fact]
        public async Task IsExistingEnviroment_DetectsMatchingEnvironment()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var group = "grp-" + tenant;
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();
            await InsertProjectsAsync(new Project
            {
                ItemId = "e-" + tenant,
                CreatedBy = UserOf(tenant),
                IsDisabled = false,
                TenantGroupId = group,
                TenantId = "t",
                Environment = "prod"
            });

            (await repo.IsExistingEnviroment(new List<string> { "prod" }, group)).Should().BeTrue();
            (await repo.IsExistingEnviroment(new List<string> { "staging" }, group)).Should().BeFalse();
        }

        [Fact]
        public async Task ProjectPeople_InsertAndGetProjectPeoples()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var user = UserOf(tenant);
            var group = "grp-" + tenant;
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();

            await repo.InsertPeopleAsync(new ProjectPeople
            {
                ItemId = "pp-" + tenant,
                UserId = user,
                TenantId = "tid-" + tenant,
                IsInvitationConfirmed = true
            });
            await InsertProjectsAsync(new Project
            {
                ItemId = "pj-" + tenant,
                CreatedBy = user,
                IsDisabled = false,
                TenantGroupId = group,
                TenantId = "tid-" + tenant
            });

            var projects = await repo.GetProjectPeoplesAsync(group);

            projects.Should().ContainSingle(p => p.TenantId == "tid-" + tenant);
        }

        [Fact]
        public async Task GetTenantAssetAsync_ReturnsFilteredPagedResources()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var user = UserOf(tenant);
            var group = "grp-" + tenant;
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();

            // GetProjectPeoplesAsync must find a shared project first.
            await repo.InsertPeopleAsync(new ProjectPeople
            {
                ItemId = "pp-" + tenant,
                UserId = user,
                TenantId = "tid-" + tenant,
                IsInvitationConfirmed = true
            });
            await InsertProjectsAsync(new Project
            {
                ItemId = "pj-" + tenant,
                CreatedBy = user,
                IsDisabled = false,
                TenantGroupId = group,
                TenantId = "tid-" + tenant
            });
            await _fixture.Collection<TenantAsset>("TenantAssets").InsertOneAsync(new TenantAsset
            {
                ItemId = "ta-" + tenant,
                TenantGroupId = group,
                Resources = new List<Resource>
                {
                    new() { ResourceId = "r1", Name = "Alpha repo", Link = "https://x/alpha" },
                    new() { ResourceId = "r2", Name = "Beta repo", Link = "https://x/beta" }
                }
            });

            var (asset, total) = await repo.GetTenantAssetAsync(new GetAssetRequest
            {
                TenantGroupId = group,
                Page = 0,
                PageSize = 10,
                Filter = new GetAssetFilter { Name = "Alpha" }
            });

            total.Should().Be(1);
            asset!.Resources.Should().ContainSingle(r => r.Name == "Alpha repo");
        }

        // The repositories page has a single search box covering both columns, so Search has to
        // match either one and the count has to describe the whole match, not the page.
        [Fact]
        public async Task GetTenantAssetAsync_SearchMatchesNameOrLinkAndCountsBeyondThePage()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var user = UserOf(tenant);
            var group = "grp-" + tenant;
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();

            await repo.InsertPeopleAsync(new ProjectPeople
            {
                ItemId = "pp-" + tenant,
                UserId = user,
                TenantId = "tid-" + tenant,
                IsInvitationConfirmed = true
            });
            await InsertProjectsAsync(new Project
            {
                ItemId = "pj-" + tenant,
                CreatedBy = user,
                IsDisabled = false,
                TenantGroupId = group,
                TenantId = "tid-" + tenant
            });

            var resources = Enumerable.Range(0, 5)
                .Select(i => new Resource
                {
                    ResourceId = "r" + i,
                    Name = "acme/service-" + i,
                    Link = "https://github.com/acme/service-" + i
                })
                .ToList();
            resources.Add(new Resource
            {
                ResourceId = "r-link",
                Name = "unrelated",
                Link = "https://github.com/acme/hidden"
            });
            await _fixture.Collection<TenantAsset>("TenantAssets").InsertOneAsync(new TenantAsset
            {
                ItemId = "ta-" + tenant,
                TenantGroupId = group,
                Resources = resources
            });

            var (firstPage, total) = await repo.GetTenantAssetAsync(new GetAssetRequest
            {
                TenantGroupId = group,
                Page = 0,
                PageSize = 2,
                Filter = new GetAssetFilter { Search = "acme" }
            });

            // Five by name plus the one that only matches on its link.
            total.Should().Be(6);
            firstPage!.Resources.Should().HaveCount(2);

            var (lastPage, _) = await repo.GetTenantAssetAsync(new GetAssetRequest
            {
                TenantGroupId = group,
                Page = 2,
                PageSize = 2,
                Filter = new GetAssetFilter { Search = "acme" }
            });

            lastPage!.Resources.Should().Contain(r => r.ResourceId == "r-link");
        }

        // Deleting a repository archives its row, and every read has to hide it — including the
        // count the pager is built from.
        [Fact]
        public async Task GetTenantAssetAsync_ExcludesArchivedResources()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var user = UserOf(tenant);
            var group = "grp-" + tenant;
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();

            await repo.InsertPeopleAsync(new ProjectPeople
            {
                ItemId = "pp-" + tenant,
                UserId = user,
                TenantId = "tid-" + tenant,
                IsInvitationConfirmed = true
            });
            await InsertProjectsAsync(new Project
            {
                ItemId = "pj-" + tenant,
                CreatedBy = user,
                IsDisabled = false,
                TenantGroupId = group,
                TenantId = "tid-" + tenant
            });
            await _fixture.Collection<TenantAsset>("TenantAssets").InsertOneAsync(new TenantAsset
            {
                ItemId = "ta-" + tenant,
                TenantGroupId = group,
                Resources = new List<Resource>
                {
                    new() { ResourceId = "live", Name = "acme/live", Link = "https://github.com/acme/live" },
                    new() { ResourceId = "gone", Name = "acme/gone", Link = "https://github.com/acme/gone", IsArchived = true }
                }
            });

            var (asset, total) = await repo.GetTenantAssetAsync(new GetAssetRequest
            {
                TenantGroupId = group,
                Page = 0,
                PageSize = 10
            });

            total.Should().Be(1);
            asset!.Resources.Should().ContainSingle(r => r.ResourceId == "live");

            // Nor should an archived row be reachable by searching for it.
            var (searched, searchTotal) = await repo.GetTenantAssetAsync(new GetAssetRequest
            {
                TenantGroupId = group,
                Page = 0,
                PageSize = 10,
                Filter = new GetAssetFilter { Search = "gone" }
            });

            searchTotal.Should().Be(0);
            searched!.Resources.Should().BeEmpty();
        }

        [Fact]
        public async Task GetTenantAssetAsync_NoSharedProjects_ReturnsNull()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();

            var (asset, total) = await repo.GetTenantAssetAsync(new GetAssetRequest
            {
                TenantGroupId = "grp-" + tenant,
                Page = 0,
                PageSize = 10
            });

            asset.Should().BeNull();
            total.Should().Be(0);
        }

        [Fact]
        public async Task GetTenantAssetByGroupIdAsync_ReturnsEveryResourceUnpaged()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var group = "grp-" + tenant;
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();

            // More than one default page (10) so truncation would be visible.
            var resources = Enumerable.Range(0, 15)
                .Select(i => new Resource { ResourceId = "r" + i, Name = "repo-" + i, Link = "https://x/" + i })
                .ToList();
            await _fixture.Collection<TenantAsset>("TenantAssets").InsertOneAsync(new TenantAsset
            {
                ItemId = "ta-" + tenant,
                TenantGroupId = group,
                Resources = resources
            });

            var asset = await repo.GetTenantAssetByGroupIdAsync(group);

            asset!.Resources.Should().HaveCount(15);
        }

        [Fact]
        public async Task SyncRepoResourceAsync_RewritesNameAndLinkForEveryTenantInTheGroup()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var group = "grp-" + tenant;
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();

            await InsertTenantsAsync(
                NewTenant("dev-" + tenant, group, UserOf(tenant), tenantId: "DEV" + tenant),
                NewTenant("prod-" + tenant, group, UserOf(tenant), tenantId: "PROD" + tenant));

            var repos = _fixture.Collection<BsonDocument>("Repos");
            await repos.InsertManyAsync(new[]
            {
                new BsonDocument
                {
                    ["_id"] = "repo-dev-" + tenant,
                    ["SourceRepoId"] = "1271072719",
                    ["RepoName"] = "owner/old-name",
                    ["RepoUrl"] = "https://github.com/owner/old-name",
                    ["ProjectId"] = "DEV" + tenant,
                    ["DefaultDeploymentUrl"] = "https://dev-abcde-abcde.blocks.dev"
                },
                new BsonDocument
                {
                    ["_id"] = "repo-prod-" + tenant,
                    ["SourceRepoId"] = "1271072719",
                    ["RepoName"] = "owner/old-name",
                    ["RepoUrl"] = "https://github.com/owner/old-name",
                    ["ProjectId"] = "PROD" + tenant,
                    ["DefaultDeploymentUrl"] = "https://abcde-abcde.blocks.dev"
                },
                new BsonDocument
                {
                    ["_id"] = "repo-other-" + tenant,
                    ["SourceRepoId"] = "9999",
                    ["RepoName"] = "owner/untouched",
                    ["RepoUrl"] = "https://github.com/owner/untouched",
                    ["ProjectId"] = "DEV" + tenant
                }
            });

            await repo.SyncRepoResourceAsync(new AddAssetRequest
            {
                TenantGroupId = group,
                Resource = new Resource
                {
                    ResourceId = "1271072719",
                    Name = "owner/new-name",
                    Link = "https://github.com/owner/new-name"
                }
            });

            var renamed = await repos
                .Find(Builders<BsonDocument>.Filter.Eq("SourceRepoId", "1271072719")).ToListAsync();
            renamed.Should().HaveCount(2);
            renamed.Should().OnlyContain(d => d["RepoName"].AsString == "owner/new-name"
                                           && d["RepoUrl"].AsString == "https://github.com/owner/new-name");
            // The deployment url is derived from the resource id, so a rename must not move it.
            renamed.Single(d => d["ProjectId"].AsString == "DEV" + tenant)["DefaultDeploymentUrl"]
                .AsString.Should().Be("https://dev-abcde-abcde.blocks.dev");

            var untouched = await repos
                .Find(Builders<BsonDocument>.Filter.Eq("SourceRepoId", "9999")).FirstAsync();
            untouched["RepoName"].AsString.Should().Be("owner/untouched");
        }

        // Deleting archives the tenant copies instead of dropping them, and re-adding the same
        // repository clears the flag again.
        [Fact]
        public async Task ArchiveRepoResourceAsync_FlagsEveryTenantCopyAndRestoreClearsIt()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var group = "grp-" + tenant;
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();

            await InsertTenantsAsync(
                NewTenant("dev-" + tenant, group, UserOf(tenant), tenantId: "DEV" + tenant),
                NewTenant("prod-" + tenant, group, UserOf(tenant), tenantId: "PROD" + tenant));

            var repos = _fixture.Collection<BsonDocument>("Repos");
            await repos.InsertManyAsync(new[]
            {
                new BsonDocument
                {
                    ["_id"] = "arc-dev-" + tenant,
                    ["SourceRepoId"] = "1210631964",
                    ["RepoName"] = "owner/repo",
                    ["RepoUrl"] = "https://github.com/owner/repo",
                    ["IsArchived"] = false,
                    ["ProjectId"] = "DEV" + tenant
                },
                new BsonDocument
                {
                    ["_id"] = "arc-prod-" + tenant,
                    ["SourceRepoId"] = "1210631964",
                    ["RepoName"] = "owner/repo",
                    ["RepoUrl"] = "https://github.com/owner/repo",
                    ["IsArchived"] = false,
                    ["ProjectId"] = "PROD" + tenant
                },
                // A row that predates the flag: the update has to add the field, not skip it.
                new BsonDocument
                {
                    ["_id"] = "arc-legacy-" + tenant,
                    ["SourceRepoId"] = "1210631964",
                    ["RepoName"] = "owner/repo",
                    ["ProjectId"] = "DEV" + tenant
                },
                new BsonDocument
                {
                    ["_id"] = "arc-other-" + tenant,
                    ["SourceRepoId"] = "8888",
                    ["RepoName"] = "owner/other",
                    ["IsArchived"] = false,
                    ["ProjectId"] = "DEV" + tenant
                }
            });

            await repo.ArchiveRepoResourceAsync(new DeleteAssetRequest
            {
                TenantGroupId = group,
                ResourceId = "1210631964"
            });

            var archived = await repos
                .Find(Builders<BsonDocument>.Filter.Eq("SourceRepoId", "1210631964")).ToListAsync();
            archived.Should().HaveCount(3);
            archived.Should().OnlyContain(d => d["IsArchived"].AsBoolean);

            var other = await repos
                .Find(Builders<BsonDocument>.Filter.Eq("SourceRepoId", "8888")).FirstAsync();
            other["IsArchived"].AsBoolean.Should().BeFalse();

            // Re-adding the repository puts the tenant copies back in play.
            await repo.SyncRepoResourceAsync(new AddAssetRequest
            {
                TenantGroupId = group,
                Resource = new Resource
                {
                    ResourceId = "1210631964",
                    Name = "owner/repo",
                    Link = "https://github.com/owner/repo"
                }
            });

            var restored = await repos
                .Find(Builders<BsonDocument>.Filter.Eq("SourceRepoId", "1210631964")).ToListAsync();
            restored.Should().OnlyContain(d => !d["IsArchived"].AsBoolean);
        }

        // Prod, group 6ca5156e…: the repository was deleted while the group had only dev, stg and
        // prod were created afterwards (a new environment inherits only live repositories), and
        // adding the repository back revived dev's row and gave stg and prod nothing.
        [Fact]
        public async Task SyncRepoResourceAsync_RestoreInsertsIntoEnvironmentsCreatedWhileTheRepositoryWasDeleted()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var group = "grp-" + tenant;
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();
            await InsertTenantsAsync(
                NewTenant("dev-" + tenant, group, UserOf(tenant), tenantId: "DEV" + tenant),
                NewTenant("stg-" + tenant, group, UserOf(tenant), tenantId: "STG" + tenant),
                NewTenant("prod-" + tenant, group, UserOf(tenant), tenantId: "PROD" + tenant));

            var resourceId = "r-" + tenant;
            await _fixture.Collection<BsonDocument>("Repos").InsertOneAsync(new BsonDocument
            {
                ["_id"] = "kept-dev-" + tenant,
                ["SourceRepoId"] = resourceId,
                ["RepoName"] = "owner/repo",
                ["RepoUrl"] = "https://github.com/owner/repo",
                ["IsArchived"] = true,
                ["ProjectId"] = "DEV" + tenant
            });

            var written = await repo.SyncRepoResourceAsync(AddRepository(group, resourceId));

            written.Should().Be(3, "dev's row is revived and stg and prod each get one");
            (await ProjectsHoldingAsync(resourceId)).Should().BeEquivalentTo(new[] { "DEV" + tenant, "STG" + tenant, "PROD" + tenant });
            var copies = await _fixture.Collection<BsonDocument>("Repos")
                .Find(Builders<BsonDocument>.Filter.Eq("SourceRepoId", resourceId)).ToListAsync();
            copies.Should().OnlyContain(d => !d["IsArchived"].AsBoolean);
            // blocks-release keys builds and deployments on the row id, so dev keeps its own.
            copies.Single(d => d["ProjectId"].AsString == "DEV" + tenant)["_id"].AsString.Should().Be("kept-dev-" + tenant);
        }

        [Fact]
        public async Task SyncRepoResourceAsync_RepeatedCall_WritesNothing()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var group = "grp-" + tenant;
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();
            await InsertTenantsAsync(
                NewTenant("dev-" + tenant, group, UserOf(tenant), tenantId: "DEV" + tenant),
                NewTenant("prod-" + tenant, group, UserOf(tenant), tenantId: "PROD" + tenant));

            var first = await repo.SyncRepoResourceAsync(AddRepository(group, "r-" + tenant));
            var second = await repo.SyncRepoResourceAsync(AddRepository(group, "r-" + tenant));

            first.Should().Be(2);
            second.Should().Be(0);
            (await ProjectsHoldingAsync("r-" + tenant)).Should().BeEquivalentTo(new[] { "DEV" + tenant, "PROD" + tenant });
        }

        // One environment whose database cannot be reached must not keep the repository from the
        // environments after it, and adding the repository again has to fill in the one it missed.
        [Fact]
        public async Task SyncRepoResourceAsync_AnEnvironmentThatFails_DoesNotStopTheOthersAndARetryFillsIt()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var group = "grp-" + tenant;
            using var _ = new IntegrationContext(tenant);
            var stgDown = true;
            var provider = new Mock<IDbContextProvider>();
            provider.Setup(p => p.GetDatabase(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>()))
                    .Returns((string connection, string name, bool refreshed) => _fixture.DbContextProvider.GetDatabase(connection, name, refreshed));
            provider.Setup(p => p.GetDatabase(It.IsAny<string>()))
                    .Returns((string tenantId) => stgDown && tenantId == "STG" + tenant
                        ? throw new InvalidOperationException($"Could not initialize database for tenant '{tenantId}'")
                        : _fixture.DbContextProvider.GetDatabase(tenantId));
            var repo = NewRepository(provider.Object);
            await InsertTenantsAsync(
                NewTenant("dev-" + tenant, group, UserOf(tenant), tenantId: "DEV" + tenant),
                NewTenant("stg-" + tenant, group, UserOf(tenant), tenantId: "STG" + tenant),
                NewTenant("prod-" + tenant, group, UserOf(tenant), tenantId: "PROD" + tenant));

            var firstAttempt = () => repo.SyncRepoResourceAsync(AddRepository(group, "r-" + tenant));

            (await firstAttempt.Should().ThrowAsync<AggregateException>())
                .Which.InnerExceptions.Should().ContainSingle(e => e.Message.Contains("STG" + tenant));
            (await ProjectsHoldingAsync("r-" + tenant)).Should().BeEquivalentTo(new[] { "DEV" + tenant, "PROD" + tenant });

            stgDown = false;
            var retried = await repo.SyncRepoResourceAsync(AddRepository(group, "r-" + tenant));

            retried.Should().Be(1);
            (await ProjectsHoldingAsync("r-" + tenant)).Should().BeEquivalentTo(new[] { "DEV" + tenant, "STG" + tenant, "PROD" + tenant });
        }

        private static AddAssetRequest AddRepository(string group, string resourceId) => new()
        {
            TenantGroupId = group,
            Resource = new Resource { ResourceId = resourceId, Name = "owner/repo", Link = "https://github.com/owner/repo" }
        };

        private async Task<List<string>> ProjectsHoldingAsync(string resourceId)
        {
            var copies = await _fixture.Collection<BsonDocument>("Repos")
                .Find(Builders<BsonDocument>.Filter.Eq("SourceRepoId", resourceId)).ToListAsync();
            return copies.Select(d => d["ProjectId"].AsString).ToList();
        }

        // Prod was deleted and added back, leaving a disabled and a live row under one TenantId.
        // Adding a repository then wrote two copies into prod.
        [Fact]
        public async Task SyncRepoResourceAsync_WritesOneCopyWhenADeletedEnvironmentWasAddedBack()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var group = "grp-" + tenant;
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();
            var deletedProd = NewTenant("prod-old-" + tenant, group, UserOf(tenant), tenantId: "PROD" + tenant);
            deletedProd.IsDisabled = true;
            await InsertTenantsAsync(
                NewTenant("dev-" + tenant, group, UserOf(tenant), tenantId: "DEV" + tenant),
                deletedProd,
                NewTenant("prod-new-" + tenant, group, UserOf(tenant), tenantId: "PROD" + tenant));

            await repo.SyncRepoResourceAsync(AddRepository(group, "r-" + tenant));

            (await ProjectsHoldingAsync("r-" + tenant)).Should().BeEquivalentTo(new[] { "DEV" + tenant, "PROD" + tenant });
        }

        [Fact]
        public async Task SyncRepoResourceAsync_WritesOneCopyWhenAnEnvironmentIsRegisteredTwice()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var group = "grp-" + tenant;
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();
            await InsertTenantsAsync(
                NewTenant("test-1-" + tenant, group, UserOf(tenant), tenantId: "TEST" + tenant),
                NewTenant("test-2-" + tenant, group, UserOf(tenant), tenantId: "TEST" + tenant));

            await repo.SyncRepoResourceAsync(AddRepository(group, "r-" + tenant));

            (await ProjectsHoldingAsync("r-" + tenant)).Should().Equal("TEST" + tenant);
        }

        // Genesis refuses a disabled tenant, so reaching for a deleted environment's database threw
        // and every environment after it in the loop went without the repository.
        [Fact]
        public async Task SyncRepoResourceAsync_SkipsADeletedEnvironmentAndReachesTheOnesAfterIt()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var group = "grp-" + tenant;
            using var _ = new IntegrationContext(tenant);
            var provider = new Mock<IDbContextProvider>();
            provider.Setup(p => p.GetDatabase(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>()))
                    .Returns((string connection, string name, bool refreshed) => _fixture.DbContextProvider.GetDatabase(connection, name, refreshed));
            provider.Setup(p => p.GetDatabase(It.IsAny<string>()))
                    .Returns((string tenantId) => tenantId == "STG" + tenant
                        ? throw new InvalidOperationException($"Could not initialize database for tenant '{tenantId}'")
                        : _fixture.DbContextProvider.GetDatabase(tenantId));
            var repo = NewRepository(provider.Object);
            var deletedStg = NewTenant("stg-" + tenant, group, UserOf(tenant), tenantId: "STG" + tenant);
            deletedStg.IsDisabled = true;
            await InsertTenantsAsync(
                NewTenant("dev-" + tenant, group, UserOf(tenant), tenantId: "DEV" + tenant),
                deletedStg,
                NewTenant("prod-" + tenant, group, UserOf(tenant), tenantId: "PROD" + tenant));

            await repo.SyncRepoResourceAsync(AddRepository(group, "r-" + tenant));

            (await ProjectsHoldingAsync("r-" + tenant)).Should().BeEquivalentTo(new[] { "DEV" + tenant, "PROD" + tenant });
        }

        // Repositories created close together get GitHub ids whose first five base-26 letters
        // match (1350000000 and 1350000300 both start ejqfh). The deployment url is built from
        // those letters, so both repositories of the project used to get the same one.
        [Fact]
        public async Task SyncRepoResourceAsync_RepositoriesWithNeighbouringIds_GetDistinctDeploymentUrls()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var group = "grp-" + tenant;
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository(_fixture.DbContextProvider, RealEncoding());
            await InsertTenantsAsync(NewTenant("dev-" + tenant, group, UserOf(tenant), tenantId: "DEV" + tenant));

            await repo.SyncRepoResourceAsync(AddRepository(group, "1350000000"));
            await repo.SyncRepoResourceAsync(AddRepository(group, "1350000300"));

            var copies = await _fixture.Collection<BsonDocument>("Repos")
                .Find(Builders<BsonDocument>.Filter.Eq("ProjectId", "DEV" + tenant)).ToListAsync();
            var urls = copies.Select(d => d["DefaultDeploymentUrl"].AsString).ToList();
            urls.Should().HaveCount(2).And.OnlyHaveUniqueItems();
            urls.Should().ContainSingle(u => u.EndsWith("-ejqfh.blocks.dev", StringComparison.Ordinal),
                "the repository added first keeps the code its id encodes to");
        }

        [Fact]
        public async Task UpdateTenantAssetAsync_InsertsAsset()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var group = "uta-" + tenant;
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();

            await repo.UpdateTenantAssetAsync(new TenantAsset
            {
                ItemId = "asset-" + tenant,
                TenantGroupId = group,
                Resources = new List<Resource> { new() { ResourceId = "r1", Name = "Repo" } }
            });

            var stored = await _fixture.Collection<TenantAsset>("TenantAssets")
                .Find(Builders<TenantAsset>.Filter.Eq(x => x.TenantGroupId, group)).ToListAsync();
            stored.Should().ContainSingle();
        }

        [Fact]
        public async Task SaveTenantAssetAsync_UpsertsByGroup()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var group = "grp-" + tenant;
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();

            var assetId = "a-" + tenant;
            await repo.SaveTenantAssetAsync(new TenantAsset { ItemId = assetId, TenantGroupId = group, Resources = new List<Resource>() });
            await repo.SaveTenantAssetAsync(new TenantAsset { ItemId = assetId, TenantGroupId = group, Resources = new List<Resource> { new() { ResourceId = "r" } } });

            var stored = await _fixture.Collection<TenantAsset>("TenantAssets")
                .Find(Builders<TenantAsset>.Filter.Eq(x => x.TenantGroupId, group)).ToListAsync();
            stored.Should().ContainSingle();
            stored.Single().Resources.Should().ContainSingle();
        }

        [Fact]
        public async Task GetBlocksGuidAsync_ReturnsByGroup()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var group = "grp-" + tenant;
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();
            await _fixture.Collection<BlocksGuid>("BlocksGuids").InsertOneAsync(new BlocksGuid
            {
                ItemId = "bg-" + tenant,
                TenantGroupId = group,
                EncodedValue = "enc"
            });

            var result = await repo.GetBlocksGuidAsync(group);

            result.EncodedValue.Should().Be("enc");
        }

        [Fact]
        public async Task GetSsoInfoAsync_ReturnsNonDisabled()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();
            await _fixture.Collection<SsoInfo>("SocialLoginCredentials").InsertOneAsync(new SsoInfo
            {
                ItemId = "sso-" + tenant,
                IsDisabled = false,
                Provider = "google-" + tenant
            });

            var result = await repo.GetSsoInfoAsync();

            result.Should().Contain(s => s.Provider == "google-" + tenant);
        }

        [Fact]
        public async Task SaveTenantCertificateAsync_UpsertsByItemId()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();
            var cert = new TenantCertificate { ItemId = "cert-" + tenant, Key = "k", Value = "v1" };

            (await repo.SaveTenantCertificateAsync(cert)).Should().BeTrue();
            cert.Value = "v2";
            await repo.SaveTenantCertificateAsync(cert);

            var stored = await _fixture.Collection<TenantCertificate>("TenantCertificates")
                .Find(Builders<TenantCertificate>.Filter.Eq(x => x.ItemId, cert.ItemId)).ToListAsync();
            stored.Should().ContainSingle();
            stored.Single().Value.Should().Be("v2");
        }

        [Fact]
        public async Task JWTClaims_SaveAndGet()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();
            var claims = new ThirdPartyJWTClaims { ItemId = "jc-" + tenant, UserId = "u", Email = "e@x.com" };

            var save = await repo.SaveJWTClaimsAsync(claims);
            var loaded = await repo.GetThirdPartyJWTClaimsAsync(claims.ItemId);

            save.IsSuccess.Should().BeTrue();
            loaded.Email.Should().Be("e@x.com");
        }

        [Fact]
        public async Task GetProjectIdsByGroupId_And_UpdateTenantGroup()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var group = "grp-" + tenant;
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();
            await repo.InsertProjectAsync(NewTenant("g1-" + tenant, group, UserOf(tenant), tenantId: "tg1-" + tenant, name: "Old"));
            await repo.InsertProjectAsync(NewTenant("g2-" + tenant, group, UserOf(tenant), tenantId: "tg2-" + tenant, name: "Old"));

            var ids = await repo.GetProjectIdsByGroupId(group);
            ids.Should().BeEquivalentTo(new[] { "tg1-" + tenant, "tg2-" + tenant });

            await repo.UpdateTenantGroupAsync(new UpdateTenantGroupRequest { TenantGroupId = group, Name = "Renamed" });

            var renamed = await repo.GetByGroupIdAsync(group);
            renamed.Should().OnlyContain(t => t.Name == "Renamed");
        }

        [Fact]
        public async Task DeletePrjectPeopleAsync_RemovesByTenant()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();
            await repo.InsertPeopleAsync(new ProjectPeople { ItemId = "d-" + tenant, TenantId = "tid-" + tenant, UserId = UserOf(tenant) });

            await repo.DeletePrjectPeopleAsync("tid-" + tenant);

            var remaining = await _fixture.Collection<ProjectPeople>("ProjectPeoples")
                .Find(Builders<ProjectPeople>.Filter.Eq(x => x.TenantId, "tid-" + tenant)).ToListAsync();
            remaining.Should().BeEmpty();
        }

        [Fact]
        public async Task DeletePrjectPeopleAsync_WhenImpersonating_RemovesFromTheClientDb()
        {
            // Project/Disable always runs impersonated: the controller hands DisableProjectAsync the
            // impersonated TenantId as the project to disable. `ResolvedClientDb` therefore pins
            // every ProjectPeoples read and write to BlocksRootDb, while the raw
            // `IDbContextProvider.GetCollection` resolves to the impersonated project's own tenant
            // database instead -- a database these rows have never been written to. The delete used
            // the latter, so it matched nothing and still reported success, leaving each disabled
            // project's people behind (they surface in the People list with a blank Environment,
            // because the tenant lookup that fills that column no longer resolves).
            //
            // The shared fixture cannot catch this: its provider resolves BlocksRootDb, every
            // tenant db and every GetCollection call to one throwaway database, so the two handles
            // are indistinguishable there. This provider keeps them apart, which is the only way
            // the regression is visible.
            var tenant = MongoIntegrationFixture.NewTenantId();
            var provider = new SplitDatabaseContextProvider(_fixture.Client, _fixture.Database, "tenantdb_" + tenant);

            // The context has to exist before the repository is built -- `_clientDb` is resolved
            // once, in the constructor.
            using var _ = new BlocksTestContext(tenantId: tenant, impersonated: true, originalTenantId: "root-" + tenant);
            var repo = NewRepository(provider);

            await repo.InsertPeopleAsync(new ProjectPeople { ItemId = "imp-" + tenant, TenantId = "tid-" + tenant, UserId = UserOf(tenant) });

            await repo.DeletePrjectPeopleAsync("tid-" + tenant);

            var remaining = await _fixture.Collection<ProjectPeople>("ProjectPeoples")
                .Find(Builders<ProjectPeople>.Filter.Eq(x => x.TenantId, "tid-" + tenant)).ToListAsync();
            remaining.Should().BeEmpty();

            provider.Drop();
        }

        [Fact]
        public async Task GetAllByLastModifiedDateAsync_GroupsSelfProjects()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var user = UserOf(tenant);
            var group = "grp-" + tenant;
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();
            await InsertProjectsAsync(
                new Project { ItemId = "s1-" + tenant, CreatedBy = user, IsDisabled = false, TenantGroupId = group, TenantId = "st1-" + tenant },
                new Project { ItemId = "s2-" + tenant, CreatedBy = user, IsDisabled = false, TenantGroupId = group, TenantId = "st2-" + tenant });
            await repo.InsertPeopleAsync(new ProjectPeople { ItemId = "spp1-" + tenant, UserId = user, TenantId = "st1-" + tenant, IsCreator = true });
            await repo.InsertPeopleAsync(new ProjectPeople { ItemId = "spp2-" + tenant, UserId = user, TenantId = "st2-" + tenant, IsCreator = true });

            var grouped = await repo.GetAllByLastModifiedDateAsync(new GetProjectsRequest
            {
                TenantGroupId = group,
                Page = 0,
                PageSize = 10
            });

            grouped.Should().Contain(g => g.TenantGroupId == group && !g.IsShared);
            grouped.First(g => g.TenantGroupId == group && !g.IsShared).Projects.Should().HaveCount(2);
        }

        [Fact]
        public async Task GetAllByLastModifiedDateAsync_IncludesSharedProjectsFromOtherOwners()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var user = UserOf(tenant);
            var group = "shared-grp-" + tenant;
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();

            // A project owned by someone else, that this user has a confirmed
            // membership in, so it surfaces as a shared (not self) project.
            await InsertProjectsAsync(new Project
            {
                ItemId = "sp-" + tenant,
                CreatedBy = "another-owner",
                IsDisabled = false,
                TenantGroupId = group,
                TenantId = "shared-tid-" + tenant
            });
            await repo.InsertPeopleAsync(new ProjectPeople
            {
                ItemId = "spp-" + tenant,
                UserId = user,
                TenantId = "shared-tid-" + tenant,
                IsInvitationConfirmed = true
            });

            var grouped = await repo.GetAllByLastModifiedDateAsync(new GetProjectsRequest
            {
                TenantGroupId = group,
                Page = 0,
                PageSize = 10
            });

            grouped.Should().Contain(g => g.TenantGroupId == group && g.IsShared);
        }

        [Fact]
        public async Task GetSharedProjectsAsync_ReturnsProjectsSharedWithCurrentUser()
        {
            var tenant = MongoIntegrationFixture.NewTenantId();
            var user = UserOf(tenant);
            var group = "gs-" + tenant;
            using var _ = new IntegrationContext(tenant);
            var repo = NewRepository();

            await InsertProjectsAsync(new Project
            {
                ItemId = "gsp-" + tenant,
                CreatedBy = "owner-else",
                IsDisabled = false,
                TenantGroupId = group,
                TenantId = "gs-tid-" + tenant
            });
            await repo.InsertPeopleAsync(new ProjectPeople
            {
                ItemId = "gspp-" + tenant,
                UserId = user,
                TenantId = "gs-tid-" + tenant,
                IsInvitationConfirmed = true
            });

            var shared = await repo.GetSharedProjectsAsync(group);

            shared.Should().Contain(p => p.TenantId == "gs-tid-" + tenant);
        }
    }
}
