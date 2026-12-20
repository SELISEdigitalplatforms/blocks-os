using Blocks.Genesis;
using Blocks.Genesis.Entities.Iam;
using FluentAssertions;
using Identifier.DomainService.Access.Transfer;
using MongoDB.Driver;
using Moq;

namespace Identifier.DomainService.Tests.Access;

/// <summary>Roles and permissions read and written in the project's database, with IAM's rules (no IAM call).</summary>
public sealed class IamTransferDatabaseTests : IDisposable
{
    private readonly Mock<IMongoCollection<Role>> _roles = new();
    private readonly Mock<IMongoCollection<Permission>> _permissions = new();
    private readonly List<Role> _insertedRoles = [];
    private readonly List<Permission> _insertedPermissions = [];

    public IamTransferDatabaseTests()
    {
        Context("default");
        _roles.Setup(c => c.InsertOneAsync(It.IsAny<Role>(), It.IsAny<InsertOneOptions>(), It.IsAny<CancellationToken>()))
            .Callback<Role, InsertOneOptions, CancellationToken>((r, _, _) => _insertedRoles.Add(r))
            .Returns(Task.CompletedTask);
        _permissions.Setup(c => c.InsertOneAsync(It.IsAny<Permission>(), It.IsAny<InsertOneOptions>(), It.IsAny<CancellationToken>()))
            .Callback<Permission, InsertOneOptions, CancellationToken>((p, _, _) => _insertedPermissions.Add(p))
            .Returns(Task.CompletedTask);
        RolesFound();
        PermissionsFound();
    }

    public void Dispose() => BlocksContext.SetContext(null);

    private IamTransferDatabase Sut()
    {
        var db = new Mock<IDbContextProvider>();
        db.Setup(d => d.GetCollection<Role>(IamTransferDatabase.RolesCollection)).Returns(_roles.Object);
        db.Setup(d => d.GetCollection<Permission>(IamTransferDatabase.PermissionsCollection)).Returns(_permissions.Object);
        return new IamTransferDatabase(db.Object);
    }

    private static void Context(string organizationId) =>
        BlocksContext.SetContext(BlocksContext.Create(
            tenantId: "tenant-1", roles: [], userId: "user-1", isAuthenticated: true, requestUri: "https://console.test",
            organizationId: organizationId, expireOn: DateTime.UtcNow.AddHours(1), email: "a@b.c", permissions: [],
            userName: "a@b.c", phoneNumber: string.Empty, displayName: "A", oauthToken: string.Empty, originalTenantId: "tenant-1"));

    /// <summary>Each find on Roles answers the next list (the last one again after that).</summary>
    private void RolesFound(params List<Role>[] answers) => Found(_roles, answers);

    private void PermissionsFound(params List<Permission>[] answers) => Found(_permissions, answers);

    private static void Found<T>(Mock<IMongoCollection<T>> collection, List<T>[] answers)
    {
        var queue = new Queue<List<T>>(answers.Length == 0 ? [[]] : answers);
        var last = queue.Last();
        collection.Setup(c => c.FindAsync(It.IsAny<FilterDefinition<T>>(), It.IsAny<FindOptions<T, T>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Cursor(queue.Count > 0 ? queue.Dequeue() : last));
        // AnyAsync reads a projection of the found documents.
        collection.Setup(c => c.FindAsync(It.IsAny<FilterDefinition<T>>(), It.IsAny<FindOptions<T, MongoDB.Bson.BsonDocument>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Cursor((queue.Count > 0 ? queue.Dequeue() : last).Select(_ => new MongoDB.Bson.BsonDocument())));
    }

    private static IAsyncCursor<T> Cursor<T>(IEnumerable<T> items)
    {
        var cursor = new Mock<IAsyncCursor<T>>();
        cursor.SetupGet(c => c.Current).Returns(items);
        cursor.SetupSequence(c => c.MoveNext(It.IsAny<CancellationToken>())).Returns(true).Returns(false);
        cursor.SetupSequence(c => c.MoveNextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true).ReturnsAsync(false);
        return cursor.Object;
    }

    private static IamTransferPermission Permission(string name = "Read orders", string resource = "Shop::Orders::Read", int type = (int)ResourceType.Endpoint, string group = "shop") =>
        new(string.Empty, name, resource, group, type, "d", ["t"], (int)PermissionSeverity.High, IsBuiltIn: false);

    [Fact]
    public async Task Reads_map_the_stored_roles_and_permissions()
    {
        RolesFound([new Role { ItemId = "r1", Name = "Admin", Slug = "admin", Description = "d", CreatedFromDefault = true, OrganizationId = "default" }]);
        PermissionsFound([new Permission { ItemId = "p1", Name = "Read", Resource = "a::b::c", ResourceGroup = "g", Type = ResourceType.Endpoint, PermissionSeverity = PermissionSeverity.Low }]);

        (await Sut().GetRolesAsync(CancellationToken.None)).Should().ContainSingle()
            .Which.Should().Be(new IamTransferRole("r1", "Admin", "admin", "d", true, "default"));
        var permission = (await Sut().GetPermissionsAsync("admin", CancellationToken.None)).Should().ContainSingle().Subject;
        permission.Type.Should().Be((int)ResourceType.Endpoint);
        permission.Severity.Should().Be((int)PermissionSeverity.Low);
    }

    [Theory]
    [InlineData("", "Shop::Orders::Read", (int)ResourceType.Endpoint, "shop", "Name")]
    [InlineData("Read", "Shop::Orders::Read", (int)ResourceType.None, "shop", "Type")]
    [InlineData("Read", "shop orders", (int)ResourceType.FrontendAction, "shop", "Resource")]
    [InlineData("Read", "orders-read", (int)ResourceType.Endpoint, "shop", "Resource")]
    [InlineData("Read", "Shop::Orders::Read", (int)ResourceType.Endpoint, "shop group", "ResourceGroup")]
    public async Task A_permission_iam_would_refuse_is_refused_and_not_written(string name, string resource, int type, string group, string field)
    {
        var result = await Sut().CreatePermissionAsync(Permission(name, resource, type, group), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Errors.Should().ContainKey(field);
        _insertedPermissions.Should().BeEmpty();
    }

    [Fact]
    public async Task A_permission_whose_resource_is_taken_is_refused()
    {
        PermissionsFound([new Permission { ItemId = "p1", Resource = "shop::orders::read" }]);

        (await Sut().CreatePermissionAsync(Permission(), CancellationToken.None)).Errors.Should().ContainKey("Resource");
        _insertedPermissions.Should().BeEmpty();
    }

    [Fact]
    public async Task A_new_permission_is_written_as_iam_makes_it()
    {
        Context("org-1");

        var result = await Sut().CreatePermissionAsync(Permission(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var stored = _insertedPermissions.Should().ContainSingle().Subject;
        result.ItemId.Should().Be(stored.ItemId);
        stored.Resource.Should().Be("shop::orders::read");
        stored.OrganizationId.Should().Be("default");
        stored.IsBuiltIn.Should().BeFalse();
        stored.PermissionSeverity.Should().Be(PermissionSeverity.High);
        stored.CreatedBy.Should().Be("user-1");
    }

    [Fact]
    public async Task A_role_whose_name_is_taken_in_the_organization_is_refused()
    {
        RolesFound([new Role { ItemId = "r1", Name = "Manager", Slug = "manager" }]);

        (await Sut().CreateRoleAsync("manager", "manager-2", null, CancellationToken.None)).Errors.Should().ContainKey("Name");
        _insertedRoles.Should().BeEmpty();
    }

    [Fact]
    public async Task In_the_default_organization_a_taken_slug_is_refused_and_a_free_one_is_stored_lowercase()
    {
        RolesFound([], [new Role { ItemId = "old", Slug = "manager", IsArchived = true }]);
        (await Sut().CreateRoleAsync("Manager", "manager", null, CancellationToken.None)).Errors.Should().ContainKey("Slug");

        RolesFound([], []);
        var result = await Sut().CreateRoleAsync("Manager", " Manager ", "d", CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var role = _insertedRoles.Should().ContainSingle().Subject;
        (role.Slug, role.OrganizationId, role.Name, role.Description).Should().Be(("manager", "default", "Manager", "d"));
    }

    [Fact]
    public async Task In_another_organization_the_slug_gets_the_organizations_fragment_as_iam_derives_it()
    {
        Context("ab12cd34-ef56-7890-abcd-ef1234567890");
        RolesFound([], [new Role { Slug = "manager_ab12cd34", OrganizationId = "someone-else" }], []);

        await Sut().CreateRoleAsync("Manager", "manager", null, CancellationToken.None);

        _insertedRoles.Should().ContainSingle().Which.Slug.Should().Be("manager_ab12cd34ef56");
    }

    [Fact]
    public async Task Adding_permissions_adds_the_slug_and_recounts_the_role()
    {
        RolesFound([new Role { ItemId = "r1", Slug = "manager", OrganizationId = "default" }]);
        _permissions.Setup(c => c.CountDocumentsAsync(It.IsAny<FilterDefinition<Permission>>(), It.IsAny<CountOptions>(), It.IsAny<CancellationToken>())).ReturnsAsync(3);

        var result = await Sut().AddPermissionsAsync("manager", ["p1", "p2"], null, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _permissions.Verify(c => c.UpdateManyAsync(It.IsAny<FilterDefinition<Permission>>(), It.IsAny<UpdateDefinition<Permission>>(), It.IsAny<UpdateOptions>(), It.IsAny<CancellationToken>()), Times.Once);
        _roles.Verify(c => c.UpdateOneAsync(It.IsAny<FilterDefinition<Role>>(), It.IsAny<UpdateDefinition<Role>>(), It.IsAny<UpdateOptions>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Adding_to_an_archived_or_missing_role_is_refused_and_writes_nothing()
    {
        RolesFound([new Role { ItemId = "r1", Slug = "manager", IsArchived = true }]);
        (await Sut().AddPermissionsAsync("manager", ["p1"], null, CancellationToken.None)).Errors.Should().ContainKey("Role");

        RolesFound([]);
        (await Sut().AddPermissionsAsync("manager", ["p1"], null, CancellationToken.None)).IsSuccess.Should().BeFalse();
        _permissions.Verify(c => c.UpdateManyAsync(It.IsAny<FilterDefinition<Permission>>(), It.IsAny<UpdateDefinition<Permission>>(), It.IsAny<UpdateOptions>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Updating_a_role_checks_its_name_and_writes_name_and_description()
    {
        RolesFound([new Role { ItemId = "r1", Name = "Old", Slug = "old", OrganizationId = "default" }], []);

        (await Sut().UpdateRoleAsync("r1", "New", "d", CancellationToken.None)).IsSuccess.Should().BeTrue();
        _roles.Verify(c => c.UpdateOneAsync(It.IsAny<FilterDefinition<Role>>(), It.IsAny<UpdateDefinition<Role>>(), It.IsAny<UpdateOptions>(), It.IsAny<CancellationToken>()), Times.Once);
    }
}
