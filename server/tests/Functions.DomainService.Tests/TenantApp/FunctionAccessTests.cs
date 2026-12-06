using Blocks.Genesis;
using Blocks.Genesis.Entities.Iam;
using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Access;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.Scans;
using Functions.DomainService.TenantApp.Tenants;
using Functions.DomainService.TenantApp.Workspace;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>
    /// Function permissions (access.resource) in the project's IAM <c>Permissions</c>, on a real Mongo with one database
    /// per project: create once per organization, rename, archive after deploy, restore, the save hook and the panel reads.
    /// </summary>
    public sealed class FunctionAccessTests : IClassFixture<MongoIntegrationFixture>, IDisposable
    {
        private const string Orders = "orders";
        private const string Create = "fn::orders::create";
        private const string Renamed = "fn::orders::place";
        private const string Admin = "admin";
        private const string Sales = "sales";
        private const string OrgA = "org-a";
        private const string OrgB = "org-b";
        private const string User = "u1";

        private readonly PerProjectDatabases _db;
        private readonly FunctionPermissionRepository _repository;
        private readonly Mock<IFunctionResourceUsage> _usage = new();
        private readonly Mock<IFunctionAppAuditWriter> _audit = new();
        private readonly FunctionPermissionService _service;
        private readonly string _tenant = "T" + Guid.NewGuid().ToString("N")[..8];

        public FunctionAccessTests(MongoIntegrationFixture mongo)
        {
            _db = new PerProjectDatabases(mongo.Client);
            _repository = new FunctionPermissionRepository(_db);
            _service = new FunctionPermissionService(_repository, _usage.Object, _audit.Object, NullLogger<FunctionPermissionService>.Instance);
            _usage.Setup(u => u.LiveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(new Dictionary<string, string>());
            _usage.Setup(u => u.InUseAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(new HashSet<string>());
        }

        public void Dispose() => _db.DropAll();

        private static string Settings(string resource) => $$"""{ "visibility": "private", "access": { "resource": "{{resource}}" } }""";

        private IMongoCollection<Permission> Permissions(string? tenant = null) => _db.GetCollection<Permission>(tenant ?? _tenant, FunctionAccessCatalog.PermissionsCollection);

        private async Task AddOrganizationsAsync(string tenant, params string[] ids)
        {
            foreach (var id in ids)
                await _db.GetCollection<BsonDocument>(tenant, FunctionAccessCatalog.OrganizationsCollection).InsertOneAsync(new BsonDocument { ["_id"] = id, ["Name"] = id });
        }

        private async Task AddRoleAsync(string tenant, string slug, string organizationId, string? name = null)
            => await _db.GetCollection<BsonDocument>(tenant, FunctionAccessCatalog.RolesCollection).InsertOneAsync(new BsonDocument
            {
                ["_id"] = Guid.NewGuid().ToString(), ["Slug"] = slug, ["Name"] = name ?? slug, ["OrganizationId"] = organizationId, ["IsArchived"] = false, ["Count"] = 0L,
            });

        private Task SaveAsync(string resource, string? oldResource = null, string tenant = "")
            => _service.RegisterAsync(new FunctionSettingsSave(tenant.Length > 0 ? tenant : _tenant, User, Orders, oldResource is null ? null : Settings(oldResource), Settings(resource)));

        private async Task<List<Permission>> CopiesAsync(string resource) => await Permissions().Find(p => p.Resource == resource).ToListAsync();

        private Task GiveRoleAsync(string resource, string organizationId, string slug)
            => Permissions().UpdateOneAsync(p => p.Resource == resource && p.OrganizationId == organizationId, Builders<Permission>.Update.AddToSet(p => p.Roles, slug));

        private void InUse(params string[] resources)
            => _usage.Setup(u => u.InUseAsync(_tenant, It.IsAny<CancellationToken>())).ReturnsAsync(new HashSet<string>(resources));

        // ---- Settings validation ----

        [Fact]
        public void AccessResource_OnAPrivateFunction_IsAccepted_AndPassedToTheBuildUnchanged()
        {
            WorkspaceSettings.Problem(".blocks/functions/orders.json", Settings(Create)).Should().BeNull();
            WorkspaceSettings.FunctionEntry(Orders, "functions/orders.ts", Settings(Create))["access"]!["resource"]!.GetValue<string>().Should().Be(Create);
        }

        [Fact]
        public void AccessResource_OnAPublicFunction_IsRefused()
            => WorkspaceSettings.Problem(".blocks/functions/orders.json", """{ "visibility": "public", "access": { "resource": "fn::a::b" } }""")
                .Should().Be(WorkspaceAccessRules.PublicProblem);

        [Theory]
        [InlineData("""{ "resource": "fn::a::b", "roles": ["admin"] }""")]
        [InlineData("""{ "resource": "fn::a::b", "combine": "or" }""")]
        public void AccessResource_WithTheRoleOrPermissionRules_IsRefused_WithTheBuildText(string access)
            => WorkspaceSettings.Problem(".blocks/functions/orders.json", $$"""{ "access": {{access}} }""")
                .Should().Be("access.resource cannot be combined with roles, permissions, roleMatch, permissionMatch or combine. Fix: keep only access.resource, or remove it and keep the role / permission lists.");

        [Theory]
        [InlineData("\"\"")]
        [InlineData("\"   \"")]
        [InlineData("12")]
        public void BlankOrNonTextResource_IsRefused(string value)
            => WorkspaceSettings.Problem(".blocks/functions/orders.json", $$"""{ "access": { "resource": {{value}} } }""").Should().StartWith("access.resource is a text");

        [Fact]
        public void UpperCaseResource_IsRefused_BecauseIamStoresItLowerCase()
            => WorkspaceSettings.Problem(".blocks/functions/orders.json", Settings("fn::Orders::Create"))
                .Should().Be("access.resource must be lower case (IAM stores resources in lower case). Fix: use fn::orders::create, not fn::Orders::Create.");

        [Fact]
        public void ResourceLongerThan256_IsRefused()
            => WorkspaceSettings.Problem(".blocks/functions/orders.json", Settings(new string('r', 257))).Should().StartWith("access.resource is a text");

        // ---- Register on save ----

        [Fact]
        public async Task FirstSave_CreatesOneCopyPerOrganization_WithNoRoles_AsIamWritesIt()
        {
            await AddOrganizationsAsync(_tenant, OrgA, OrgB);

            await SaveAsync(Create);

            var copies = await CopiesAsync(Create);
            copies.Select(p => p.OrganizationId).Should().BeEquivalentTo("default", OrgA, OrgB);
            copies.Should().OnlyContain(p => p.Roles.Count == 0 && !p.IsArchived && p.ResourceGroup == "functions" && p.Tags.Contains("function-app")
                && p.Name == Orders && p.Type == ResourceType.Endpoint && p.CreatedBy == User);
            copies.Should().OnlyContain(p => p.ItemId == FunctionAccessCatalog.PermissionId(p.OrganizationId, Create));
            var raw = await _db.GetCollection<BsonDocument>(_tenant, FunctionAccessCatalog.PermissionsCollection).Find(FilterDefinition<BsonDocument>.Empty).FirstAsync();
            raw["Type"].BsonType.Should().Be(BsonType.Int32, "Genesis reads the enum as its int value");
            raw["CreatedDate"].BsonType.Should().Be(BsonType.DateTime);
        }

        [Fact]
        public async Task SecondSave_MakesNoDuplicate()
        {
            await SaveAsync(Create);
            await SaveAsync(Create);

            (await CopiesAsync(Create)).Should().ContainSingle();
            _audit.Verify(a => a.WriteAsync(_tenant, FunctionPermissionService.CreatedEvent, User, It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task ConcurrentSaves_LeaveExactlyOneCopyPerOrganization()
        {
            await AddOrganizationsAsync(_tenant, OrgA);

            await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => SaveAsync(Create)));

            (await CopiesAsync(Create)).GroupBy(p => p.OrganizationId).Should().OnlyContain(g => g.Count() == 1).And.HaveCount(2);
        }

        [Fact]
        public async Task ExistingIamPermission_ForTheResource_IsLeftAsItIs()
        {
            await Permissions().InsertOneAsync(new Permission { ItemId = "iam-made", Resource = Create, OrganizationId = "default", Roles = [Admin], Name = "Made in IAM" });

            await SaveAsync(Create);

            (await CopiesAsync(Create)).Should().ContainSingle().Which.Name.Should().Be("Made in IAM");
        }

        [Fact]
        public async Task Rename_CopiesTheRolesPerOrganization_AndKeepsTheOldPermission()
        {
            await AddOrganizationsAsync(_tenant, OrgA);
            await AddRoleAsync(_tenant, Admin, OrgA);
            await SaveAsync(Create);
            await GiveRoleAsync(Create, "default", Sales);
            await GiveRoleAsync(Create, OrgA, Admin);

            await SaveAsync(Renamed, oldResource: Create);

            var renamed = await CopiesAsync(Renamed);
            renamed.Single(p => p.OrganizationId == "default").Roles.Should().Equal(Sales);
            renamed.Single(p => p.OrganizationId == OrgA).Roles.Should().Equal(Admin);
            (await CopiesAsync(Create)).Should().HaveCount(2).And.OnlyContain(p => !p.IsArchived && p.Roles.Count == 1);
            var role = await _db.GetCollection<Role>(_tenant, FunctionAccessCatalog.RolesCollection).Find(r => r.Slug == Admin).FirstAsync();
            role.Count.Should().Be(2, "IAM's Role.Count counts the active permissions that name the role");
        }

        [Fact]
        public async Task OrganizationAddedLater_GetsItsCopy_OnTheNextSave()
        {
            await SaveAsync(Create);
            await AddOrganizationsAsync(_tenant, OrgB);

            await SaveAsync(Create);

            (await CopiesAsync(Create)).Select(p => p.OrganizationId).Should().BeEquivalentTo("default", OrgB);
        }

        [Fact]
        public async Task PublicOrRoleOnlySettings_CreateNothing()
        {
            await _service.RegisterAsync(new FunctionSettingsSave(_tenant, User, Orders, null, """{ "visibility": "public" }"""));
            await _service.RegisterAsync(new FunctionSettingsSave(_tenant, User, Orders, null, """{ "access": { "roles": ["admin"] } }"""));

            (await Permissions().CountDocumentsAsync(FilterDefinition<Permission>.Empty)).Should().Be(0);
        }

        // ---- Archive after deploy, restore ----

        [Fact]
        public async Task Reconcile_ArchivesOnlyResourcesNoSnapshotUses_AndKeepsTheirRoles()
        {
            await SaveAsync(Create);
            await SaveAsync(Renamed);
            await GiveRoleAsync(Create, "default", Admin);
            InUse(Renamed);

            await _service.ReconcileAsync(_tenant, User);

            var create = (await CopiesAsync(Create)).Single();
            create.IsArchived.Should().BeTrue();
            create.Roles.Should().Equal(Admin);
            (await CopiesAsync(Renamed)).Single().IsArchived.Should().BeFalse();
            (await Permissions().CountDocumentsAsync(FilterDefinition<Permission>.Empty)).Should().Be(2, "never a hard delete");
        }

        [Fact]
        public async Task Reconcile_NeverArchivesAPermissionMadeInIam()
        {
            await Permissions().InsertOneAsync(new Permission { ItemId = "iam-made", Resource = "blocks-x::y::z", OrganizationId = "default" });

            await _service.ReconcileAsync(_tenant, User);

            (await CopiesAsync("blocks-x::y::z")).Single().IsArchived.Should().BeFalse();
        }

        [Fact]
        public async Task Reconcile_CreatesTheCopiesOfALiveResource_ThatNoSaveRegistered()
        {
            _usage.Setup(u => u.LiveAsync(_tenant, It.IsAny<CancellationToken>())).ReturnsAsync(new Dictionary<string, string> { [Orders] = Create });
            InUse(Create);

            await _service.ReconcileAsync(_tenant, User);

            (await CopiesAsync(Create)).Should().ContainSingle().Which.IsArchived.Should().BeFalse();
        }

        [Fact]
        public async Task ArchivedResource_SavedAgain_IsRestoredWithItsRoles()
        {
            await SaveAsync(Create);
            await GiveRoleAsync(Create, "default", Admin);
            await _service.ReconcileAsync(_tenant, User);

            await SaveAsync(Create);

            var copy = (await CopiesAsync(Create)).Single();
            copy.IsArchived.Should().BeFalse();
            copy.Roles.Should().Equal(Admin);
            _audit.Verify(a => a.WriteAsync(_tenant, FunctionPermissionService.RestoredEvent, User, It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        // ---- Save hook ----

        [Fact]
        public async Task WorkspaceSave_OfSettingsWithAResource_RegistersThePermission()
        {
            var workspace = Workspace(_service);
            var copy = await workspace.GetWorkingCopyAsync(_tenant, User);

            await workspace.SaveFileAsync(_tenant, User, ".blocks/functions/orders.json", Settings(Create), copy.Version);

            (await CopiesAsync(Create)).Should().ContainSingle();
        }

        [Fact]
        public async Task WorkspaceSave_WhenThePermissionCannotBeWritten_IsRefused_AndTheFileIsNotSaved()
        {
            var failing = new Mock<IFunctionPermissionService>();
            failing.Setup(p => p.RegisterAsync(It.IsAny<FunctionSettingsSave>(), It.IsAny<CancellationToken>())).ThrowsAsync(FunctionAppException.Unavailable("down"));
            var workspace = Workspace(failing.Object);
            var copy = await workspace.GetWorkingCopyAsync(_tenant, User);

            var act = () => workspace.SaveFileAsync(_tenant, User, ".blocks/functions/orders.json", Settings(Create), copy.Version);

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(503);
            (await workspace.GetWorkingCopyAsync(_tenant, User)).Files.Should().NotContain(f => f.Path == ".blocks/functions/orders.json");
        }

        private WorkspaceService Workspace(IFunctionPermissionService permissions)
            => new(new WorkspaceBlobRepository(_db), new WorkspaceCommitRepository(_db), new WorkingCopyRepository(_db), new NoWorkspaceFileChecker(), permissions);

        // ---- Resource usage (live, head, working copies) ----

        [Fact]
        public async Task Usage_CountsLiveHeadAndEveryWorkingCopy()
        {
            var blobs = new WorkspaceBlobRepository(_db);
            var commits = new WorkspaceCommitRepository(_db);
            var copies = new WorkingCopyRepository(_db);
            var workspace = new WorkspaceService(blobs, commits, copies, new NoWorkspaceFileChecker());
            var committer = new WorkspaceCommitService(blobs, commits, copies, new NoCodeScans(), NullLogger<WorkspaceCommitService>.Instance);
            var path = ".blocks/functions/orders.json";
            await workspace.SaveFileAsync(_tenant, User, path, Settings(Create), (await workspace.GetWorkingCopyAsync(_tenant, User)).Version);
            var commit = await committer.CommitAsync(_tenant, User, null, "c1", (await workspace.GetWorkingCopyAsync(_tenant, User)).Version);
            await workspace.SaveFileAsync(_tenant, "u2", path, Settings(Renamed), (await workspace.GetWorkingCopyAsync(_tenant, "u2")).Version);
            var tenants = new Mock<IFunctionAppTenantRepository>();
            tenants.Setup(t => t.GetAsync(_tenant, It.IsAny<CancellationToken>())).ReturnsAsync(new FunctionAppTenantEntity { TenantId = _tenant, DeployedCommitId = commit.Commit!.Id });
            var usage = new FunctionResourceUsage(tenants.Object, commits, copies, blobs);

            (await usage.LiveAsync(_tenant)).Should().Equal(new Dictionary<string, string> { [Orders] = Create });
            (await usage.InUseAsync(_tenant)).Should().BeEquivalentTo(Create, Renamed);
            (await usage.DraftResourceAsync(_tenant, "u2", Orders)).Should().Be(Renamed);
        }

        // ---- Panel reads ----

        private FunctionAccessQueryService Panel(string tenant, string? resource)
        {
            var usage = new Mock<IFunctionResourceUsage>();
            usage.Setup(u => u.DraftResourceAsync(tenant, User, Orders, It.IsAny<CancellationToken>())).ReturnsAsync(resource);
            return new FunctionAccessQueryService(usage.Object, _repository, new FunctionAccessQueryRepository(_db));
        }

        private async Task AddDirectUserAsync(string tenant, string id, string organizationId, string resource, string first)
            => await _db.GetCollection<BsonDocument>(tenant, FunctionAccessCatalog.UsersCollection).InsertOneAsync(new BsonDocument
            {
                ["_id"] = id, ["FirstName"] = first, ["LastName"] = "Test", ["Email"] = $"{id}@example.com", ["Password"] = "hash-not-read",
                ["Permissions"] = new BsonDocument { [organizationId] = new BsonArray { resource } },
            });

        [Fact]
        public async Task Panel_ShowsRolesWithAccess_Counts_AndTheCopyId()
        {
            await SaveAsync(Create);
            await AddRoleAsync(_tenant, Admin, "default", "Admin");
            await AddRoleAsync(_tenant, Sales, "default", "Sales");
            await AddRoleAsync(_tenant, "viewer", "default", "Viewer");
            await GiveRoleAsync(Create, "default", Admin);
            await AddDirectUserAsync(_tenant, "user-1", "default", Create, "Rahim");

            var view = await Panel(_tenant, Create).GetAsync(_tenant, User, Orders, null);

            view.Registered.Should().BeTrue();
            view.PermissionId.Should().Be(FunctionAccessCatalog.PermissionId("default", Create));
            view.RolesWithAccess.Should().ContainSingle().Which.Name.Should().Be("Admin");
            view.RoleTotal.Should().Be(3);
            view.DirectUserTotal.Should().Be(1);
        }

        [Fact]
        public async Task Panel_RoleSearch_IsPaged_AndMarksAccess()
        {
            await SaveAsync(Create);
            for (var i = 0; i < 7; i++) await AddRoleAsync(_tenant, $"finance-{i}", "default", $"Finance {i}");
            await AddRoleAsync(_tenant, Admin, "default", "Admin");
            await GiveRoleAsync(Create, "default", "finance-0");

            var page = await Panel(_tenant, Create).SearchRolesAsync(_tenant, User, new FunctionAccessQuery(Orders, null, "FIN", 1, 5));

            page.Total.Should().Be(7);
            page.Items.Should().HaveCount(2);
            var first = await Panel(_tenant, Create).SearchRolesAsync(_tenant, User, new FunctionAccessQuery(Orders, null, "fin", 0, 5));
            first.Items.Single(r => r.Slug == "finance-0").HasAccess.Should().BeTrue();
        }

        [Fact]
        public async Task Panel_UserSearch_ReturnsOnlyDirectHoldersOfThisResource_InThatOrganization()
        {
            await SaveAsync(Create);
            await AddOrganizationsAsync(_tenant, OrgA);
            await AddDirectUserAsync(_tenant, "user-1", "default", Create, "Rahim");
            await AddDirectUserAsync(_tenant, "user-2", "default", "fn::other::x", "Nadia");
            await AddDirectUserAsync(_tenant, "user-3", OrgA, Create, "Karim");

            var page = await Panel(_tenant, Create).SearchUsersAsync(_tenant, User, new FunctionAccessQuery(Orders, null));

            page.Items.Should().ContainSingle().Which.Should().Be(new AccessUserView("user-1", "Rahim Test", "user-1@example.com"));
        }

        [Fact]
        public async Task Panel_NeverReadsAnotherProject()
        {
            var other = "T" + Guid.NewGuid().ToString("N")[..8];
            await SaveAsync(Create, tenant: other);
            await AddRoleAsync(other, Admin, "default");
            await AddDirectUserAsync(other, "user-x", "default", Create, "Other");

            var view = await Panel(_tenant, Create).GetAsync(_tenant, User, Orders, null);
            var users = await Panel(_tenant, Create).SearchUsersAsync(_tenant, User, new FunctionAccessQuery(Orders, null));

            view.Registered.Should().BeFalse();
            view.RoleTotal.Should().Be(0);
            users.Total.Should().Be(0);
        }

        [Theory]
        [InlineData("org-missing")]
        [InlineData("x.y")]
        [InlineData("$where")]
        public async Task Panel_UnknownOrUnsafeOrganization_Is404(string organizationId)
        {
            var act = () => Panel(_tenant, Create).GetAsync(_tenant, User, Orders, organizationId);

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(404);
        }

        [Theory]
        [InlineData("../x", 0, 20)]
        [InlineData(Orders, -1, 20)]
        [InlineData(Orders, 0, 51)]
        public async Task Panel_BadFunctionIdOrPage_Is400(string functionId, int page, int size)
        {
            var act = () => Panel(_tenant, Create).SearchRolesAsync(_tenant, User, new FunctionAccessQuery(functionId, null, null, page, size));

            (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode.Should().Be(400);
        }

        [Fact]
        public async Task Panel_WithoutAResource_ShowsNotRegistered_AndNoUsers()
        {
            var view = await Panel(_tenant, null).GetAsync(_tenant, User, Orders, null);
            var users = await Panel(_tenant, null).SearchUsersAsync(_tenant, User, new FunctionAccessQuery(Orders, null));

            view.Resource.Should().BeNull();
            view.Registered.Should().BeFalse();
            users.Total.Should().Be(0);
        }

        /// <summary>One database per project (the Permissions collection has no tenant field), dropped after the test class.</summary>
        private sealed class PerProjectDatabases(IMongoClient client) : IDbContextProvider
        {
            private readonly string _run = Guid.NewGuid().ToString("N")[..8];
            private readonly HashSet<string> _names = [];

            private IMongoDatabase Db(string tenantId)
            {
                var name = $"fnaccess_{_run}_{tenantId}";
                lock (_names) _names.Add(name);
                return client.GetDatabase(name);
            }

            public void DropAll()
            {
                lock (_names)
                {
                    foreach (var name in _names) client.DropDatabase(name);
                }
            }

            public IMongoDatabase GetDatabase(string tenantId) => Db(tenantId);
            public IMongoDatabase GetDatabase() => Db("root");
            public IMongoDatabase GetDatabase(string connectionString, string databaseName, bool isCacheRefreshed = false) => Db(databaseName);
            public IMongoCollection<T> GetCollection<T>(string collectionName) => Db("root").GetCollection<T>(collectionName);
            public IMongoCollection<T> GetCollection<T>(string tenantId, string collectionName) => Db(tenantId).GetCollection<T>(collectionName);
        }
    }
}
