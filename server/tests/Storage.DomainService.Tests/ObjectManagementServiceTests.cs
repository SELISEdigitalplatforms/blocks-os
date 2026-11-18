using DomainService.Storage.Dms;
using Blocks.Genesis;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using Storage.DomainService.Entities;
using Storage.DomainService.Enums;
using Storage.DomainService.Services;
using DataGateway.DomainService.Tests.Infrastructure;
using Blocks.Genesis.Entities.Data;
using FileDirectory = Blocks.Genesis.Entities.Data.FileDirectory;
using File = Blocks.Genesis.Entities.Data.File;

namespace Storage.DomainService.Tests;

/// <summary>
/// Covers access administration. These are the writes that decide who can reach content,
/// so each case states the outcome it protects: the two rules enforced here exist to stop
/// an administrator storing an entry that either does nothing or locks everyone out.
/// </summary>
[Collection("Mongo")]
public class ObjectManagementServiceTests : IDisposable
{
    private readonly IMongoDatabase _db;
    private readonly ObjectAccessRepository _accessRepository;
    private readonly ObjectManagementService _management;

    public ObjectManagementServiceTests(MongoFixture fixture)
    {
        _db = fixture.CreateDatabase();

        var provider = new Mock<IDbContextProvider>();
        provider.Setup(p => p.GetCollection<FileDirectory>(It.IsAny<string>())).Returns((string n) => _db.GetCollection<FileDirectory>(n));
        provider.Setup(p => p.GetCollection<File>(It.IsAny<string>())).Returns((string n) => _db.GetCollection<File>(n));
        provider.Setup(p => p.GetCollection<ObjectAccessPolicy>(It.IsAny<string>())).Returns((string n) => _db.GetCollection<ObjectAccessPolicy>(n));
        provider.Setup(p => p.GetCollection<ObjectAuditLog>(It.IsAny<string>())).Returns((string n) => _db.GetCollection<ObjectAuditLog>(n));

        _accessRepository = new ObjectAccessRepository(provider.Object);
        _management = new ObjectManagementService(provider.Object, _accessRepository, new ObjectAccessResolver(_accessRepository));

        BlocksTestContext.Set(userId: "user-1", tenantId: "tenant-1", organizationId: "org-1", roles: new[] { "editor" });
    }

    public void Dispose()
    {
        BlocksTestContext.Clear();
        GC.SuppressFinalize(this);
    }

    /// <summary>A directory the caller created, so they hold Manage through ownership.</summary>
    private Task OwnedDirectory(string id = "dir-1", string createdBy = "user-1", bool inherits = true)
        => _db.GetCollection<FileDirectory>("FileDirectories").InsertOneAsync(new FileDirectory
        {
            ItemId = id,
            TenantId = "tenant-1",
            Name = id,
            SystemName = id,
            Type = StructureType.Directory,
            AncestorIds = new List<string>(),
            InheritsParentAccess = inherits,
            CreatedBy = createdBy,
            CreatedDate = DateTime.UtcNow,
        });

    private Task FileDoc(string id = "file-1", string createdBy = "user-1", bool inherits = true)
        => _db.GetCollection<File>("Files").InsertOneAsync(new File
        {
            ItemId = id,
            TenantId = "tenant-1",
            Name = id,
            SystemName = id,
            Type = StructureType.File,
            DirectoryId = "dir-1",
            AncestorIds = new List<string> { "dir-1" },
            InheritsParentAccess = inherits,
            CreatedBy = createdBy,
            CreatedDate = DateTime.UtcNow,
        });

    private static ObjectAccessPolicy Policy(
        string resourceId = "dir-1",
        ObjectPrincipalType principalType = ObjectPrincipalType.Role,
        string? principalId = "auditors",
        ObjectPermission permission = ObjectPermission.View,
        ObjectEffect effect = ObjectEffect.Allow) => new()
        {
            ResourceId = resourceId,
            ResourceType = ObjectResourceType.Directory,
            PrincipalType = principalType,
            PrincipalId = principalId,
            Permission = permission,
            Effect = effect,
        };

    private async Task<List<ObjectAuditLog>> Audit(string resourceId) =>
        await _accessRepository.GetAuditForResourceAsync(resourceId);

    private Task RestrictToAnotherUser(string resourceId = "dir-1") =>
        _accessRepository.GrantAsync(new ObjectAccessPolicy
        {
            ItemId = Guid.NewGuid().ToString(),
            TenantId = "tenant-1",
            ResourceId = resourceId,
            ResourceType = ObjectResourceType.Directory,
            PrincipalType = ObjectPrincipalType.User,
            PrincipalId = "user-2",
            Permission = ObjectPermission.Owner,
            Effect = ObjectEffect.Allow,
        });

    // Authorisation

    [Fact]
    public async Task Granting_on_a_resource_that_does_not_exist_is_refused()
    {
        var result = await _management.GrantAccessAsync(Policy("nope"));

        result.Status.Should().Be(ObjectAccessOperationStatus.ResourceNotFound);
    }

    [Fact]
    public async Task A_caller_without_manage_cannot_grant_and_the_attempt_is_audited()
    {
        await OwnedDirectory(createdBy: "someone-else");
        await RestrictToAnotherUser();

        var result = await _management.GrantAccessAsync(Policy());

        result.Status.Should().Be(ObjectAccessOperationStatus.NotPermitted);
        (await _accessRepository.GetByResourceAsync("dir-1"))
            .Should().ContainSingle(p => p.PrincipalId == "user-2");

        var audit = await Audit("dir-1");
        audit.Should().ContainSingle();
        audit[0].Granted.Should().BeFalse("a refused attempt still belongs in the log");
        audit[0].UserId.Should().Be("user-1");
    }

    [Fact]
    public async Task The_owner_of_a_resource_holds_manage_without_an_explicit_entry()
    {
        await OwnedDirectory();

        var result = await _management.GrantAccessAsync(Policy());

        result.Status.Should().Be(ObjectAccessOperationStatus.Succeeded);
    }

    [Fact]
    public async Task Granting_with_an_omitted_organization_uses_the_active_context_organization()
    {
        await OwnedDirectory();
        var policy = Policy();
        policy.OrganizationId = string.Empty;

        await _management.GrantAccessAsync(policy);

        (await _accessRepository.GetByResourceAsync("dir-1")).Single()
            .OrganizationId.Should().Be("org-1");
    }

    [Fact]
    public async Task An_explicit_manage_grant_is_enough_to_administer_a_resource_owned_by_someone_else()
    {
        await OwnedDirectory(createdBy: "someone-else");
        await _accessRepository.GrantAsync(new ObjectAccessPolicy
        {
            ItemId = Guid.NewGuid().ToString(),
            TenantId = "tenant-1",
            ResourceId = "dir-1",
            ResourceType = ObjectResourceType.Directory,
            PrincipalType = ObjectPrincipalType.User,
            PrincipalId = "user-1",
            Permission = ObjectPermission.Manage,
            Effect = ObjectEffect.Allow,
        });

        (await _management.GrantAccessAsync(Policy())).Status.Should().Be(ObjectAccessOperationStatus.Succeeded);
    }

    // Validation

    [Fact]
    public async Task A_deny_aimed_at_the_owner_is_refused_rather_than_stored()
    {
        // Resolution treats such an entry as void, so storing it would leave something
        // that looks like it restricts the owner and does not.
        await OwnedDirectory(createdBy: "user-1");

        var result = await _management.GrantAccessAsync(
            Policy(principalType: ObjectPrincipalType.User, principalId: "user-1", effect: ObjectEffect.Deny));

        result.Status.Should().Be(ObjectAccessOperationStatus.SelfDenyRejected);
        (await _accessRepository.GetByResourceAsync("dir-1")).Should().BeEmpty();
    }

    [Fact]
    public async Task A_deny_aimed_at_someone_who_is_not_the_owner_is_allowed()
    {
        await OwnedDirectory();

        var result = await _management.GrantAccessAsync(
            Policy(principalType: ObjectPrincipalType.User, principalId: "user-2", effect: ObjectEffect.Deny));

        result.Status.Should().Be(ObjectAccessOperationStatus.Succeeded);
    }

    [Theory]
    [InlineData(ObjectPrincipalType.User)]
    [InlineData(ObjectPrincipalType.Role)]
    [InlineData(ObjectPrincipalType.Organization)]
    public async Task A_grant_without_a_principal_is_refused_for_every_kind_that_needs_one(ObjectPrincipalType principalType)
    {
        await OwnedDirectory();

        var result = await _management.GrantAccessAsync(Policy(principalType: principalType, principalId: null));

        result.Status.Should().Be(ObjectAccessOperationStatus.PrincipalRequired);
    }

    [Fact]
    public async Task An_everyone_grant_needs_no_principal()
    {
        await OwnedDirectory();

        var result = await _management.GrantAccessAsync(
            Policy(principalType: ObjectPrincipalType.Everyone, principalId: null));

        result.Status.Should().Be(ObjectAccessOperationStatus.Succeeded);
    }

    // Grant, update, revoke

    [Fact]
    public async Task A_grant_is_stamped_with_the_tenant_and_the_caller_and_audited()
    {
        await OwnedDirectory();

        var result = await _management.GrantAccessAsync(Policy());

        var stored = (await _accessRepository.GetByResourceAsync("dir-1")).Single();
        stored.TenantId.Should().Be("tenant-1");
        stored.GrantedBy.Should().Be("user-1");
        stored.ItemId.Should().Be(result.PolicyItemId);

        var audit = await Audit("dir-1");
        audit.Should().ContainSingle();
        audit[0].Action.Should().Be("Grant");
        audit[0].Granted.Should().BeTrue();
        audit[0].Detail.Should().Contain("auditors");
    }

    [Fact]
    public async Task Updating_an_entry_replaces_it_and_keeps_its_creation_time()
    {
        await OwnedDirectory();
        var created = await _management.GrantAccessAsync(Policy());
        var original = (await _accessRepository.GetByResourceAsync("dir-1")).Single();

        var edit = Policy(permission: ObjectPermission.Edit);
        edit.ItemId = created.PolicyItemId!;

        var result = await _management.UpdateAccessAsync(edit);

        result.Status.Should().Be(ObjectAccessOperationStatus.Succeeded);
        var stored = (await _accessRepository.GetByResourceAsync("dir-1")).Single();
        stored.Permission.Should().Be(ObjectPermission.Edit);
        stored.CreatedDate.Should().BeCloseTo(original.CreatedDate, TimeSpan.FromSeconds(1));
        stored.LastUpdatedBy.Should().Be("user-1");
    }

    [Fact]
    public async Task Updating_an_entry_that_does_not_exist_is_refused()
    {
        await OwnedDirectory();
        var edit = Policy();
        edit.ItemId = Guid.NewGuid().ToString();

        (await _management.UpdateAccessAsync(edit)).Status.Should().Be(ObjectAccessOperationStatus.PolicyNotFound);
    }

    [Fact]
    public async Task Revoking_removes_the_entry_and_records_it()
    {
        await OwnedDirectory();
        var created = await _management.GrantAccessAsync(Policy());

        var result = await _management.RevokeAccessAsync("dir-1", created.PolicyItemId!);

        result.Status.Should().Be(ObjectAccessOperationStatus.Succeeded);
        (await _accessRepository.GetByResourceAsync("dir-1")).Should().BeEmpty();
        (await Audit("dir-1")).Should().Contain(a => a.Action == "Revoke");
    }

    [Fact]
    public async Task Revoking_an_entry_that_does_not_exist_is_refused()
    {
        await OwnedDirectory();

        (await _management.RevokeAccessAsync("dir-1", Guid.NewGuid().ToString()))
            .Status.Should().Be(ObjectAccessOperationStatus.PolicyNotFound);
    }

    // Share

    [Fact]
    public async Task Sharing_creates_an_allow_entry_and_is_logged_as_a_share()
    {
        await OwnedDirectory();

        var result = await _management.ShareObjectAsync(
            "dir-1", ObjectResourceType.Directory, ObjectPrincipalType.User, "user-9", ObjectPermission.Download);

        result.Status.Should().Be(ObjectAccessOperationStatus.Succeeded);

        var stored = (await _accessRepository.GetByResourceAsync("dir-1")).Single();
        stored.Effect.Should().Be(ObjectEffect.Allow);
        stored.Permission.Should().Be(ObjectPermission.Download);
        stored.PrincipalId.Should().Be("user-9");

        // Distinguishing a share from a grant is the point: one is handing access to a
        // person, the other is an administrator adjusting policy.
        (await Audit("dir-1")).Should().Contain(a => a.Action == "Share");
    }

    [Fact]
    public async Task Sharing_honours_an_expiry()
    {
        await OwnedDirectory();
        var expires = DateTime.UtcNow.AddDays(7);

        await _management.ShareObjectAsync(
            "dir-1", ObjectResourceType.Directory, ObjectPrincipalType.User, "user-9", ObjectPermission.View, expires);

        (await _accessRepository.GetByResourceAsync("dir-1")).Single().ExpiresAt.Should().BeCloseTo(expires, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Sharing_with_a_role_and_organization_persists_the_organization_scope()
    {
        await OwnedDirectory();

        await _management.ShareObjectAsync(
            "dir-1", ObjectResourceType.Directory, ObjectPrincipalType.Role, "r2",
            ObjectPermission.View, expiresAt: null, organizationId: "o2");

        var stored = (await _accessRepository.GetByResourceAsync("dir-1")).Single();
        stored.PrincipalId.Should().Be("r2");
        stored.OrganizationId.Should().Be("o2");
    }

    [Fact]
    public async Task Sharing_with_a_role_defaults_to_the_active_context_organization()
    {
        await OwnedDirectory();

        await _management.ShareObjectAsync(
            "dir-1", ObjectResourceType.Directory, ObjectPrincipalType.Role, "r2",
            ObjectPermission.View);

        (await _accessRepository.GetByResourceAsync("dir-1")).Single()
            .OrganizationId.Should().Be("org-1");
    }

    [Fact]
    public async Task Default_organization_explicitly_keeps_a_role_share_global()
    {
        await OwnedDirectory();

        await _management.ShareObjectAsync(
            "dir-1", ObjectResourceType.Directory, ObjectPrincipalType.Role, "r2",
            ObjectPermission.View, expiresAt: null, organizationId: "default");

        (await _accessRepository.GetByResourceAsync("dir-1")).Single()
            .OrganizationId.Should().Be("default");
    }

    [Fact]
    public async Task Organization_scope_is_rejected_for_a_non_role_principal()
    {
        await OwnedDirectory();

        var result = await _management.ShareObjectAsync(
            "dir-1", ObjectResourceType.Directory, ObjectPrincipalType.User, "user-9",
            ObjectPermission.View, expiresAt: null, organizationId: "o2");

        result.Status.Should().Be(ObjectAccessOperationStatus.InvalidOrganizationScope);
    }

    [Fact]
    public async Task Sharing_without_manage_is_refused()
    {
        await OwnedDirectory(createdBy: "someone-else");
        await RestrictToAnotherUser();

        var result = await _management.ShareObjectAsync(
            "dir-1", ObjectResourceType.Directory, ObjectPrincipalType.User, "user-9", ObjectPermission.View);

        result.Status.Should().Be(ObjectAccessOperationStatus.NotPermitted);
    }

    // Bulk share

    private static SharePrincipal Principal(ObjectPrincipalType type, string? id, string? organizationId = null)
        => new() { PrincipalType = type, PrincipalId = id, OrganizationId = organizationId };

    private Task<ObjectShareBatchResult> ShareMany(
        List<string> resourceIds, List<SharePrincipal> principals, ObjectPermission permission, DateTime? expiresAt)
        => _management.ShareObjectsAsync(new ShareObjectsRequest
        {
            ResourceIds = resourceIds, Principals = principals, Permission = permission, ExpiresAt = expiresAt,
        });

    [Fact]
    public async Task Bulk_sharing_creates_one_allow_entry_per_resource_and_principal()
    {
        await OwnedDirectory();
        await FileDoc();

        var result = await ShareMany(
            ["dir-1", "file-1"],
            [Principal(ObjectPrincipalType.User, "user-9"), Principal(ObjectPrincipalType.Role, "r2")],
            ObjectPermission.Download, expiresAt: null);

        result.Status.Should().Be(ObjectAccessOperationStatus.Succeeded);
        result.Policies.Should().HaveCount(4);

        var onDirectory = await _accessRepository.GetByResourceAsync("dir-1");
        onDirectory.Should().HaveCount(2).And.OnlyContain(p =>
            p.Effect == ObjectEffect.Allow && p.Permission == ObjectPermission.Download
            && p.ResourceType == ObjectResourceType.Directory && p.GrantedBy == "user-1");

        // The type comes from the stored resource, so a mixed list needs no type per id.
        (await _accessRepository.GetByResourceAsync("file-1")).Should().HaveCount(2)
            .And.OnlyContain(p => p.ResourceType == ObjectResourceType.File);

        (await Audit("dir-1")).Where(a => a.Action == "Share").Should().HaveCount(2);
        (await Audit("file-1")).Where(a => a.Action == "Share").Should().HaveCount(2);
    }

    [Fact]
    public async Task Bulk_sharing_applies_the_expiry_and_organization_scope()
    {
        await OwnedDirectory();
        var expires = DateTime.UtcNow.AddDays(7);

        await ShareMany(
            ["dir-1"],
            [Principal(ObjectPrincipalType.Role, "r2", "o2"), Principal(ObjectPrincipalType.Role, "r3")],
            ObjectPermission.View, expires);

        var stored = await _accessRepository.GetByResourceAsync("dir-1");
        stored.Single(p => p.PrincipalId == "r2").OrganizationId.Should().Be("o2");
        stored.Single(p => p.PrincipalId == "r3").OrganizationId.Should().Be("org-1");
        stored.Should().OnlyContain(p => p.ExpiresAt!.Value > expires.AddSeconds(-1) && p.ExpiresAt!.Value < expires.AddSeconds(1));
    }

    [Fact]
    public async Task Bulk_sharing_ignores_repeated_resources_and_principals()
    {
        await OwnedDirectory();

        var result = await ShareMany(
            ["dir-1", "dir-1"],
            [Principal(ObjectPrincipalType.User, "user-9"), Principal(ObjectPrincipalType.User, "user-9")],
            ObjectPermission.View, expiresAt: null);

        result.Policies.Should().ContainSingle();
        (await _accessRepository.GetByResourceAsync("dir-1")).Should().ContainSingle();
    }

    [Fact]
    public async Task Bulk_sharing_with_everyone_needs_no_principal_id()
    {
        await OwnedDirectory();

        var result = await ShareMany(
            ["dir-1"], [Principal(ObjectPrincipalType.Everyone, null)], ObjectPermission.View, expiresAt: null);

        result.Status.Should().Be(ObjectAccessOperationStatus.Succeeded);
        (await _accessRepository.GetByResourceAsync("dir-1")).Should().ContainSingle()
            .Which.PrincipalType.Should().Be(ObjectPrincipalType.Everyone);
    }

    [Fact]
    public async Task Bulk_sharing_writes_nothing_when_one_resource_is_not_manageable()
    {
        await OwnedDirectory("dir-1");
        await OwnedDirectory("dir-2", createdBy: "someone-else");
        await RestrictToAnotherUser("dir-2");

        var result = await ShareMany(
            ["dir-1", "dir-2"], [Principal(ObjectPrincipalType.User, "user-9")], ObjectPermission.View, expiresAt: null);

        result.Status.Should().Be(ObjectAccessOperationStatus.NotPermitted);
        result.FailedResourceIds.Should().Equal("dir-2");
        result.Policies.Should().BeEmpty();
        (await _accessRepository.GetByResourceAsync("dir-1")).Should().BeEmpty("nothing is written when any resource fails");
        (await _accessRepository.GetByResourceAsync("dir-2")).Should().ContainSingle(p => p.PrincipalId == "user-2");
        (await Audit("dir-2")).Should().ContainSingle(a => a.Action == "Manage" && !a.Granted);
    }

    [Fact]
    public async Task Bulk_sharing_writes_nothing_and_names_the_missing_resources()
    {
        await OwnedDirectory();

        var result = await ShareMany(
            ["dir-1", "ghost-1", "ghost-2"], [Principal(ObjectPrincipalType.User, "user-9")], ObjectPermission.View, expiresAt: null);

        result.Status.Should().Be(ObjectAccessOperationStatus.ResourceNotFound);
        result.FailedResourceIds.Should().BeEquivalentTo("ghost-1", "ghost-2");
        (await _accessRepository.GetByResourceAsync("dir-1")).Should().BeEmpty();
        (await Audit("dir-1")).Should().BeEmpty("no Manage check runs once a resource is missing");
    }

    [Fact]
    public async Task Bulk_sharing_rejects_organization_scope_on_a_non_role_principal()
    {
        await OwnedDirectory();

        var result = await ShareMany(
            ["dir-1"], [Principal(ObjectPrincipalType.User, "user-9", "o2")], ObjectPermission.View, expiresAt: null);

        result.Status.Should().Be(ObjectAccessOperationStatus.InvalidRequest);
        (await _accessRepository.GetByResourceAsync("dir-1")).Should().BeEmpty();
    }

    [Fact]
    public async Task Bulk_sharing_rejects_a_missing_principal_id()
    {
        await OwnedDirectory();

        var result = await ShareMany(
            ["dir-1"], [Principal(ObjectPrincipalType.User, "user-9"), Principal(ObjectPrincipalType.User, null)],
            ObjectPermission.View, expiresAt: null);

        result.Status.Should().Be(ObjectAccessOperationStatus.InvalidRequest);
        (await _accessRepository.GetByResourceAsync("dir-1")).Should().BeEmpty();
    }

    [Fact]
    public async Task Bulk_sharing_rejects_an_empty_request_before_writing_anything()
    {
        await OwnedDirectory();

        var result = await ShareMany([], [Principal(ObjectPrincipalType.User, "user-9")], ObjectPermission.View, expiresAt: null);

        result.Status.Should().Be(ObjectAccessOperationStatus.InvalidRequest);
        result.Errors.Should().ContainKey("ResourceIds");
    }

    [Fact]
    public async Task Bulk_sharing_enforces_the_batch_limit()
    {
        // The cap is what keeps one call from fanning out into thousands of rows and
        // notifications, so it is enforced where the work happens, not left to the caller.
        await OwnedDirectory();
        var ids = Enumerable.Range(0, 51).Select(i => $"dir-{i}").ToList();

        var result = await ShareMany(ids, [Principal(ObjectPrincipalType.User, "user-9")], ObjectPermission.View, expiresAt: null);

        result.Status.Should().Be(ObjectAccessOperationStatus.InvalidRequest);
        (await _accessRepository.GetByResourceAsync("dir-1")).Should().BeEmpty();
        (await Audit("dir-1")).Should().BeEmpty("validation runs before any Manage check");
    }

    [Fact]
    public async Task Bulk_sharing_rejects_a_past_expiry_and_a_null_principal()
    {
        await OwnedDirectory();

        (await ShareMany(["dir-1"], [Principal(ObjectPrincipalType.User, "user-9")], ObjectPermission.View, DateTime.UtcNow.AddMinutes(-1)))
            .Status.Should().Be(ObjectAccessOperationStatus.InvalidRequest);
        (await ShareMany(["dir-1"], [null!], ObjectPermission.View, expiresAt: null))
            .Status.Should().Be(ObjectAccessOperationStatus.InvalidRequest);
        (await _accessRepository.GetByResourceAsync("dir-1")).Should().BeEmpty();
    }

    // Inheritance

    [Fact]
    public async Task Inheritance_cannot_be_switched_off_while_nothing_else_grants_access()
    {
        // Otherwise the resource becomes invisible to everyone, including the caller who
        // just made the change.
        await OwnedDirectory();

        var result = await _management.ToggleInheritanceAsync("dir-1", inherits: false);

        result.Status.Should().Be(ObjectAccessOperationStatus.WouldOrphanResource);
        var directory = await _db.GetCollection<FileDirectory>("FileDirectories").Find(d => d.ItemId == "dir-1").SingleAsync();
        directory.InheritsParentAccess.Should().BeTrue("the refused change must not be written");
    }

    [Fact]
    public async Task Inheritance_can_be_switched_off_once_an_allow_entry_exists()
    {
        await OwnedDirectory();
        await _management.GrantAccessAsync(Policy(principalType: ObjectPrincipalType.User, principalId: "user-1"));

        var result = await _management.ToggleInheritanceAsync("dir-1", inherits: false);

        result.Status.Should().Be(ObjectAccessOperationStatus.Succeeded);
        var directory = await _db.GetCollection<FileDirectory>("FileDirectories").Find(d => d.ItemId == "dir-1").SingleAsync();
        directory.InheritsParentAccess.Should().BeFalse();
        (await Audit("dir-1")).Should().Contain(a => a.Detail != null && a.Detail.Contains("InheritsParentAccess=False"));
    }

    [Fact]
    public async Task A_deny_only_entry_does_not_count_as_granting_access()
    {
        await OwnedDirectory();
        await _management.GrantAccessAsync(
            Policy(principalType: ObjectPrincipalType.User, principalId: "user-2", effect: ObjectEffect.Deny));

        (await _management.ToggleInheritanceAsync("dir-1", inherits: false))
            .Status.Should().Be(ObjectAccessOperationStatus.WouldOrphanResource);
    }

    [Fact]
    public async Task Inheritance_can_always_be_switched_back_on()
    {
        await OwnedDirectory(inherits: false);

        (await _management.ToggleInheritanceAsync("dir-1", inherits: true))
            .Status.Should().Be(ObjectAccessOperationStatus.Succeeded);
    }

    [Fact]
    public async Task Inheritance_can_be_toggled_on_a_file_as_well_as_a_directory()
    {
        await OwnedDirectory();
        await FileDoc(inherits: false);

        (await _management.ToggleInheritanceAsync("file-1", inherits: true))
            .Status.Should().Be(ObjectAccessOperationStatus.Succeeded);

        var file = await _db.GetCollection<File>("Files").Find(f => f.ItemId == "file-1").SingleAsync();
        file.InheritsParentAccess.Should().BeTrue();
    }

    // Reads

    [Fact]
    public async Task Resolving_access_reports_the_callers_permissions()
    {
        await OwnedDirectory();

        var flags = await _management.ResolveAccessAsync("dir-1");

        flags.Should().NotBeNull();
        flags!.CanOwner.Should().BeTrue();
    }

    [Fact]
    public async Task Resolving_access_on_an_unknown_resource_returns_nothing()
    {
        (await _management.ResolveAccessAsync("nope")).Should().BeNull();
    }

    [Fact]
    public async Task Listing_entries_requires_manage()
    {
        await OwnedDirectory(createdBy: "someone-else");
        await RestrictToAnotherUser();

        (await _management.GetAccessAsync("dir-1")).Should().BeEmpty();
    }

    [Fact]
    public async Task Listing_entries_returns_them_for_an_administrator()
    {
        await OwnedDirectory();
        await _management.GrantAccessAsync(Policy());

        (await _management.GetAccessAsync("dir-1")).Should().ContainSingle();
    }
}
