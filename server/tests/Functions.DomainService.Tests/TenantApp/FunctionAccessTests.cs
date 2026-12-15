using Blocks.Genesis;
using Blocks.Genesis.Entities.Iam;
using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Access;
using Functions.DomainService.TenantApp.Workspace;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>
    /// Function permissions (access.resource) in the project's IAM <c>Permissions</c>, on a real Mongo with one database
    /// per project: the settings check, saves never writing IAM (the OS console creates the permission through IAM) and the
    /// panel reads.
    /// </summary>
    public sealed class FunctionAccessTests : IClassFixture<MongoIntegrationFixture>, IDisposable
    {
        private const string Orders = "orders";
        private const string Create = "fn::orders::create";
        private const string Renamed = "fn::orders::place";
        private const string SettingsPath = ".blocks/functions/orders.json";
        private const string Admin = "admin";
        private const string Sales = "sales";
        private const string OrgA = "org-a";
        private const string User = "u1";

        private readonly PerProjectDatabases _db;
        private readonly FunctionPermissionRepository _repository;
        private readonly string _tenant = "T" + Guid.NewGuid().ToString("N")[..8];

        public FunctionAccessTests(MongoIntegrationFixture mongo)
        {
            _db = new PerProjectDatabases(mongo.Client);
            _repository = new FunctionPermissionRepository(_db);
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

        /// <summary>The permission as IAM's <c>permissions/create</c> leaves it in one organization (no roles yet).</summary>
        private async Task<string> SeedPermissionAsync(string resource, string tenant = "")
        {
            var id = Guid.NewGuid().ToString();
            await Permissions(tenant.Length > 0 ? tenant : null)
                .InsertOneAsync(new Permission { ItemId = id, Name = resource, Resource = resource, OrganizationId = "default", Roles = [], Tags = [] });
            return id;
        }

        private async Task<List<Permission>> CopiesAsync(string resource) => await Permissions().Find(p => p.Resource == resource).ToListAsync();

        private Task GiveRoleAsync(string resource, string organizationId, string slug)
            => Permissions().UpdateOneAsync(p => p.Resource == resource && p.OrganizationId == organizationId, Builders<Permission>.Update.AddToSet(p => p.Roles, slug));

        // ---- Settings validation ----

        [Fact]
        public void AccessResource_OnAPrivateFunction_IsAccepted_AndPassedToTheBuildUnchanged()
        {
            WorkspaceSettings.Problem(".blocks/functions/orders.json", Settings(Create)).Should().BeNull();
            WorkspaceSettings.FunctionEntry(Orders, "functions/orders.ts", Settings(Create))["access"]!["resource"]!.GetValue<string>().Should().Be(Create);
        }

        [Fact]
        public void AccessResource_OnAPublicFunction_IsAccepted_AndPassedToTheBuild()
        {
            const string settings = """{ "visibility": "public", "access": { "resource": "fn::a::b" } }""";
            WorkspaceSettings.Problem(".blocks/functions/orders.json", settings).Should().BeNull();
            WorkspaceSettings.FunctionEntry(Orders, "functions/orders.ts", settings)["access"]!["resource"]!.GetValue<string>().Should().Be("fn::a::b");
        }

        [Theory]
        [InlineData("""{ "resource": "fn::a::b", "roles": ["admin"] }""")]
        [InlineData("""{ "roles": ["admin"] }""")]
        public void AccessOnAPublicFunction_BeyondTheResource_IsRefused(string access)
            => WorkspaceSettings.Problem(".blocks/functions/orders.json", $$"""{ "visibility": "public", "access": {{access}} }""")
                .Should().NotBeNull();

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

        [Fact]
        public void NewPermissionName_FnNameAndRandomSuffix_IsAccepted()
            => WorkspaceSettings.Problem(SettingsPath, Settings("fn::orders::k3f9x2ab")).Should().BeNull();

        // ---- One path: the OS console creates the permission through IAM, a save never does ----

        [Fact]
        public async Task WorkspaceSave_OfSettingsWithAResource_WritesNoIamPermission()
        {
            var workspace = new WorkspaceService(new WorkspaceBlobRepository(_db), new WorkspaceCommitRepository(_db), new WorkingCopyRepository(_db), new NoWorkspaceFileChecker());
            var copy = await workspace.GetWorkingCopyAsync(_tenant, User);

            await workspace.SaveFileAsync(_tenant, User, SettingsPath, Settings(Create), copy.Version);

            (await CopiesAsync(Create)).Should().BeEmpty();
            (await workspace.GetWorkingCopyAsync(_tenant, User)).Files.Should().Contain(f => f.Path == SettingsPath);
        }

        // ---- Resource of the caller's working copy ----

        [Fact]
        public async Task DraftResource_IsTheCallersWorkingCopy_ElseTheHead()
        {
            var blobs = new WorkspaceBlobRepository(_db);
            var commits = new WorkspaceCommitRepository(_db);
            var copies = new WorkingCopyRepository(_db);
            var workspace = new WorkspaceService(blobs, commits, copies, new NoWorkspaceFileChecker());
            var committer = new WorkspaceCommitService(blobs, commits, copies, NullLogger<WorkspaceCommitService>.Instance);
            var path = SettingsPath;
            await workspace.SaveFileAsync(_tenant, User, path, Settings(Create), (await workspace.GetWorkingCopyAsync(_tenant, User)).Version);
            await committer.CommitAsync(_tenant, User, null, "c1", (await workspace.GetWorkingCopyAsync(_tenant, User)).Version);
            await workspace.SaveFileAsync(_tenant, "u2", path, Settings(Renamed), (await workspace.GetWorkingCopyAsync(_tenant, "u2")).Version);
            var usage = new FunctionResourceUsage(commits, copies, blobs);

            (await usage.DraftResourceAsync(_tenant, "u2", Orders)).Should().Be(Renamed);
            (await usage.DraftResourceAsync(_tenant, "u3", Orders)).Should().Be(Create);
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
            var permissionId = await SeedPermissionAsync(Create);
            await AddRoleAsync(_tenant, Admin, "default", "Admin");
            await AddRoleAsync(_tenant, Sales, "default", "Sales");
            await AddRoleAsync(_tenant, "viewer", "default", "Viewer");
            await GiveRoleAsync(Create, "default", Admin);
            await AddDirectUserAsync(_tenant, "user-1", "default", Create, "Rahim");

            var view = await Panel(_tenant, Create).GetAsync(_tenant, User, Orders, null);

            view.Registered.Should().BeTrue();
            view.PermissionId.Should().Be(permissionId);
            view.RolesWithAccess.Should().ContainSingle().Which.Name.Should().Be("Admin");
            view.RoleTotal.Should().Be(3);
            view.DirectUserTotal.Should().Be(1);
        }

        [Fact]
        public async Task Panel_RoleSearch_IsPaged_AndMarksAccess()
        {
            await SeedPermissionAsync(Create);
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
            await SeedPermissionAsync(Create);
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
            await SeedPermissionAsync(Create, other);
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
