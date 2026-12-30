using Blocks.Genesis;
using DomainService.Storage;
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
/// Covers search and the trash. Both are reads that cross the whole tenant rather than
/// one directory, so the case that matters most is that a match the caller may not view
/// never reaches them: a search that leaked names would be a directory listing of
/// everything, which is exactly what the access model exists to prevent.
/// </summary>
[Collection("Mongo")]
public class ObjectDiscoveryServiceTests : IDisposable
{
    private readonly IMongoDatabase _db;
    private readonly ObjectAccessRepository _accessRepository;
    private readonly ObjectItemRepository _objectItems;
    private readonly Mock<IFileManagementService> _fileManagement = new();
    private readonly ObjectDiscoveryService _discovery;

    public ObjectDiscoveryServiceTests(MongoFixture fixture)
    {
        _db = fixture.CreateDatabase();

        var provider = new Mock<IDbContextProvider>();
        provider.Setup(p => p.GetCollection<FileDirectory>(It.IsAny<string>())).Returns((string n) => _db.GetCollection<FileDirectory>(n));
        provider.Setup(p => p.GetCollection<File>(It.IsAny<string>())).Returns((string n) => _db.GetCollection<File>(n));
        provider.Setup(p => p.GetCollection<ObjectAccessPolicy>(It.IsAny<string>())).Returns((string n) => _db.GetCollection<ObjectAccessPolicy>(n));
        provider.Setup(p => p.GetCollection<ObjectAuditLog>(It.IsAny<string>())).Returns((string n) => _db.GetCollection<ObjectAuditLog>(n));
        provider.Setup(p => p.GetCollection<ObjectItem>(It.IsAny<string>())).Returns((string n) => _db.GetCollection<ObjectItem>(n));

        _accessRepository = new ObjectAccessRepository(provider.Object);
        _objectItems = new ObjectItemRepository(provider.Object);
        _fileManagement
            .Setup(f => f.DeleteFileAsync(It.IsAny<DeleteFileRequest>()))
            .ReturnsAsync((DeleteFileRequest request) =>
            {
                Files.DeleteOneAsync(f => f.ItemId == request.FileId).GetAwaiter().GetResult();
                _accessRepository.RevokeAllForResourceAsync(request.FileId).GetAwaiter().GetResult();
                return new BaseResponse { IsSuccess = true };
            });
        _fileManagement
            .Setup(f => f.DeleteFileForDirectoryCascadeAsync(It.IsAny<DeleteFileRequest>()))
            .ReturnsAsync((DeleteFileRequest request) =>
            {
                Files.DeleteOneAsync(f => f.ItemId == request.FileId).GetAwaiter().GetResult();
                _accessRepository.RevokeAllForResourceAsync(request.FileId).GetAwaiter().GetResult();
                return new BaseResponse { IsSuccess = true };
            });
        var resolver = new ObjectAccessResolver(_accessRepository);
        var directoryManagement = new FileDirectoryManagementService(
            provider.Object, resolver, _accessRepository, _fileManagement.Object);
        _discovery = new ObjectDiscoveryService(
            provider.Object, resolver, _accessRepository, _fileManagement.Object, directoryManagement, _objectItems);

        BlocksTestContext.Set(userId: "user-1", tenantId: "tenant-1", organizationId: "org-1", roles: new[] { "editor" });
    }

    public void Dispose()
    {
        BlocksTestContext.Clear();
        GC.SuppressFinalize(this);
    }

    private IMongoCollection<FileDirectory> Directories => _db.GetCollection<FileDirectory>("FileDirectories");
    private IMongoCollection<File> Files => _db.GetCollection<File>("Files");

    private async Task SeedDirectory(
        string id, string name, string createdBy = "user-1", bool archived = false,
        List<string>? ancestorIds = null, string organizationId = "org-1")
    {
        var directory = new FileDirectory
        {
            ItemId = id,
            TenantId = "tenant-1",
            OrganizationId = organizationId,
            Name = name,
            SystemName = name.ToLowerInvariant(),
            Type = StructureType.Directory,
            AncestorIds = ancestorIds ?? new List<string>(),
            InheritsParentAccess = true,
            IsArchived = archived,
            CreatedBy = createdBy,
            CreatedDate = DateTime.UtcNow,
        };
        await Directories.InsertOneAsync(directory);
        await _objectItems.UpsertAsync(ObjectItem.From(directory));
    }

    private async Task SeedFile(
        string id, string name, string createdBy = "user-1", bool archived = false,
        List<string>? ancestorIds = null, string organizationId = "org-1",
        ObjectAccessLevel? objectAccessLevel = null)
    {
        var file = new File
        {
            ItemId = id,
            TenantId = "tenant-1",
            OrganizationId = organizationId,
            Name = name,
            Type = StructureType.File,
            AncestorIds = ancestorIds ?? new List<string>(),
            InheritsParentAccess = true,
            IsArchived = archived,
            CreatedBy = createdBy,
            CreatedDate = DateTime.UtcNow,
            ObjectAccessLevel = objectAccessLevel,
        };
        await Files.InsertOneAsync(file);
        await _objectItems.UpsertAsync(ObjectItem.From(file));
    }

    // ---------- Search ----------

    [Fact]
    public async Task Search_returns_only_objects_in_the_callers_organization()
    {
        await SeedFile("org-1-file", "report-one.pdf");
        await SeedFile("org-2-file", "report-two.pdf", organizationId: "org-2");

        var page = await _discovery.SearchAsync("report");

        page.Items.Select(item => item.ItemId).Should().Equal("org-1-file");
    }

    [Fact]
    public async Task Get_objects_returns_only_objects_in_the_callers_organization()
    {
        await SeedFile("org-1-file", "one.pdf");
        await SeedFile("org-2-file", "two.pdf", organizationId: "org-2");

        var page = await _discovery.GetObjectAsync(null);

        page.Items.Select(item => item.ItemId).Should().Equal("org-1-file");
    }

    [Fact]
    public async Task Get_objects_hides_a_Creator_scoped_file_from_someone_other_than_its_creator()
    {
        // Regression: the listing path resolves access against the ObjectItem projection,
        // not the source File directly, so ObjectAccessLevel has to survive that mapping
        // (ObjectItem.From) and reach the descriptor ObjectDiscoveryService.Describe builds
        // from it — this is exactly the seam that let a Creator-scoped file stay visible to
        // the whole organization in listings despite the field being set correctly on the file.
        await SeedFile("other-creator-file", "private.pdf", createdBy: "user-2", objectAccessLevel: ObjectAccessLevel.Creator);

        var page = await _discovery.GetObjectAsync(null);

        page.Items.Select(item => item.ItemId).Should().NotContain("other-creator-file");
    }

    [Fact]
    public async Task Get_objects_still_shows_a_Creator_scoped_file_to_its_own_creator()
    {
        await SeedFile("own-file", "private.pdf", createdBy: "user-1", objectAccessLevel: ObjectAccessLevel.Creator);

        var page = await _discovery.GetObjectAsync(null);

        page.Items.Select(item => item.ItemId).Should().Contain("own-file");
    }

    [Fact]
    public async Task Get_objects_shows_an_Organization_scoped_file_to_a_caller_in_the_same_organization()
    {
        await SeedFile("org-scoped-file", "shared.pdf", createdBy: "user-2", objectAccessLevel: ObjectAccessLevel.Organization);

        var page = await _discovery.GetObjectAsync(null);

        page.Items.Select(item => item.ItemId).Should().Contain("org-scoped-file");
    }

    [Fact]
    public async Task Trash_returns_only_objects_in_the_callers_organization()
    {
        await SeedFile("org-1-file", "one.pdf", archived: true);
        await SeedFile("org-2-file", "two.pdf", archived: true, organizationId: "org-2");

        var page = await _discovery.GetTrashAsync();

        page.Items.Select(item => item.ItemId).Should().Equal("org-1-file");
    }

    [Fact]
    public async Task Search_does_not_apply_an_organization_filter_while_impersonating()
    {
        await SeedFile("org-1-file", "report-one.pdf");
        await SeedFile("org-2-file", "report-two.pdf", organizationId: "org-2");
        BlocksContext.SetContext(BlocksContext.Create(
            tenantId: "tenant-1", roles: new[] { "editor" }, userId: "user-1",
            isAuthenticated: true, requestUri: "/graphql", organizationId: "org-1",
            expireOn: DateTime.UtcNow.AddHours(1), email: "user@example.com",
            permissions: Array.Empty<string>(), userName: "user", phoneNumber: "",
            displayName: "User", oauthToken: "", originalTenantId: "tenant-1",
            impersonated: true));

        var page = await _discovery.SearchAsync("report");

        page.Items.Select(item => item.ItemId)
            .Should().BeEquivalentTo("org-1-file", "org-2-file");
    }

    [Fact]
    public async Task Search_matches_a_substring_of_the_name()
    {
        await SeedDirectory("dir-1", "Quarterly Reports");
        await SeedFile("file-1", "budget.xlsx");

        var page = await _discovery.SearchAsync("report");

        page.Items.Should().ContainSingle().Which.ItemId.Should().Be("dir-1");
    }

    [Fact]
    public async Task Search_ignores_case()
    {
        await SeedDirectory("dir-1", "Quarterly Reports");

        (await _discovery.SearchAsync("QUARTERLY")).Items.Should().ContainSingle();
    }

    [Fact]
    public async Task Search_returns_both_directorys_and_files()
    {
        await SeedDirectory("dir-1", "report archive");
        await SeedFile("file-1", "report.pdf");

        var page = await _discovery.SearchAsync("report");

        page.Items.Should().HaveCount(2);
        page.Items.Select(i => i.Type).Should().Contain(new[] { StructureType.Directory, StructureType.File });
    }

    [Fact]
    public async Task Search_can_be_narrowed_to_one_kind()
    {
        await SeedDirectory("dir-1", "report archive");
        await SeedFile("file-1", "report.pdf");

        var directorys = await _discovery.SearchAsync("report", type: StructureType.Directory);
        var files = await _discovery.SearchAsync("report", type: StructureType.File);

        directorys.Items.Should().ContainSingle().Which.ItemId.Should().Be("dir-1");
        files.Items.Should().ContainSingle().Which.ItemId.Should().Be("file-1");
    }

    [Fact]
    public async Task Search_treats_regex_metacharacters_as_literal_text()
    {
        // Without escaping, "report(1)" would compile as a group and match "report",
        // and a caller could supply a pattern that runs against every name in the tenant.
        await SeedFile("file-1", "report(1).pdf");
        await SeedFile("file-2", "report.pdf");

        var page = await _discovery.SearchAsync("report(1)");

        page.Items.Should().ContainSingle().Which.ItemId.Should().Be("file-1");
    }

    [Fact]
    public async Task Search_can_be_scoped_to_a_subtree()
    {
        await SeedDirectory("root", "Root");
        await SeedFile("inside", "report-inside.pdf", ancestorIds: new List<string> { "root" });
        await SeedFile("outside", "report-outside.pdf");

        var page = await _discovery.SearchAsync("report", directoryId: "root");

        page.Items.Should().ContainSingle().Which.ItemId.Should().Be("inside");
    }

    [Fact]
    public async Task Search_skips_archived_objects()
    {
        await SeedFile("file-1", "report.pdf", archived: true);

        (await _discovery.SearchAsync("report")).Items.Should().BeEmpty(
            "trashed objects are found through the trash, not through search");
    }

    [Fact]
    public async Task Search_returns_unrestricted_objects_to_everyone()
    {
        await SeedFile("mine", "report-mine.pdf");
        await SeedFile("theirs", "report-theirs.pdf", createdBy: "someone-else");

        var page = await _discovery.SearchAsync("report");

        page.Items.Select(item => item.ItemId).Should().BeEquivalentTo("mine", "theirs");
    }

    [Fact]
    public async Task Search_finds_another_users_object_once_it_is_shared()
    {
        await SeedFile("theirs", "report-theirs.pdf", createdBy: "someone-else");
        await _accessRepository.GrantAsync(new ObjectAccessPolicy
        {
            ItemId = "policy-1",
            TenantId = "tenant-1",
            ResourceId = "theirs",
            ResourceType = ObjectResourceType.File,
            PrincipalType = ObjectPrincipalType.User,
            PrincipalId = "user-1",
            Permission = ObjectPermission.View,
            Effect = ObjectEffect.Allow,
        });

        (await _discovery.SearchAsync("report")).Items.Should().ContainSingle();
    }

    // ---------- Shared objects ----------

    [Fact]
    public async Task Shared_objects_include_user_role_and_organization_grants_but_not_unrestricted_objects()
    {
        await SeedFile("user-share", "user.pdf", createdBy: "someone-else");
        await SeedFile("role-share", "role.pdf", createdBy: "someone-else");
        await SeedFile("org-share", "org.pdf", createdBy: "someone-else");
        await SeedFile("public", "public.pdf", createdBy: "someone-else");
        await SeedFile("own-share", "own.pdf");

        await _accessRepository.GrantAsync(new ObjectAccessPolicy
        {
            ItemId = "user-policy",
            TenantId = "tenant-1",
            ResourceId = "user-share",
            ResourceType = ObjectResourceType.File,
            PrincipalType = ObjectPrincipalType.User,
            PrincipalId = "user-1",
            Permission = ObjectPermission.View,
            Effect = ObjectEffect.Allow,
        });
        await _accessRepository.GrantAsync(new ObjectAccessPolicy
        {
            ItemId = "role-policy",
            TenantId = "tenant-1",
            ResourceId = "role-share",
            ResourceType = ObjectResourceType.File,
            PrincipalType = ObjectPrincipalType.Role,
            PrincipalId = "editor",
            Permission = ObjectPermission.View,
            Effect = ObjectEffect.Allow,
        });
        await _accessRepository.GrantAsync(new ObjectAccessPolicy
        {
            ItemId = "org-policy",
            TenantId = "tenant-1",
            ResourceId = "org-share",
            ResourceType = ObjectResourceType.File,
            PrincipalType = ObjectPrincipalType.Organization,
            PrincipalId = "org-1",
            Permission = ObjectPermission.View,
            Effect = ObjectEffect.Allow,
        });
        await _accessRepository.GrantAsync(new ObjectAccessPolicy
        {
            ItemId = "own-policy",
            TenantId = "tenant-1",
            ResourceId = "own-share",
            ResourceType = ObjectResourceType.File,
            PrincipalType = ObjectPrincipalType.User,
            PrincipalId = "user-1",
            Permission = ObjectPermission.View,
            Effect = ObjectEffect.Allow,
        });

        var page = await _discovery.GetSharedAsync();

        page.Items.Select(item => item.ItemId).Should().BeEquivalentTo("user-share", "role-share", "org-share");
        page.Items.Should().OnlyContain(item => item.Permissions.CanView);
    }

    [Fact]
    public async Task Shared_objects_behind_a_page_of_unshared_ones_are_found_546()
    {
        for (var i = 0; i < 5; i++) await SeedFile($"file-{i}", $"a-{i}.pdf", createdBy: "someone-else");
        await SeedFile("shared-1", "y.pdf", createdBy: "someone-else");
        await SeedFile("shared-2", "z.pdf", createdBy: "someone-else");
        await GrantViewToTheCallerAsync("shared-1");
        await GrantViewToTheCallerAsync("shared-2");

        var first = await _discovery.GetSharedAsync(limit: 1);

        first.Items.Select(item => item.ItemId).Should().Equal("shared-1");
        first.HasMore.Should().BeTrue();
        first.NextCursor.Should().NotBeNull();

        var second = await _discovery.GetSharedAsync(cursor: first.NextCursor, limit: 1);

        second.Items.Select(item => item.ItemId).Should().Equal("shared-2");
        second.HasMore.Should().BeFalse();
        second.NextCursor.Should().BeNull();
    }

    [Fact]
    public async Task A_shared_page_whose_reads_run_out_is_empty_but_can_be_followed_546()
    {
        // More unshared rows than one page may read (20 reads, at most 201 rows each).
        await _db.GetCollection<ObjectItem>("ObjectItems").InsertManyAsync(Enumerable.Range(0, 4100).Select(i => ObjectItem.From(new File
        {
            ItemId = $"file-{i:D4}",
            TenantId = "tenant-1",
            OrganizationId = "org-1",
            Name = $"secret-{i:D4}.pdf",
            Type = StructureType.File,
            AncestorIds = new List<string>(),
            InheritsParentAccess = true,
            CreatedBy = "someone-else",
            CreatedDate = DateTime.UtcNow,
        })));
        await SeedFile("shared", "z.pdf", createdBy: "someone-else");
        await GrantViewToTheCallerAsync("shared");

        var first = await _discovery.GetSharedAsync(limit: 10);

        first.Items.Should().BeEmpty();
        first.HasMore.Should().BeTrue();
        first.NextCursor.Should().NotBeNull();
        ObjectCursor.Decode(first.NextCursor)!.Name.Should().BeEmpty("the caller may not see the last row read");

        var second = await _discovery.GetSharedAsync(cursor: first.NextCursor, limit: 10);

        second.Items.Select(item => item.ItemId).Should().Equal("shared");
        second.HasMore.Should().BeFalse();
        second.NextCursor.Should().BeNull();
    }

    [Theory]
    [InlineData("search")]
    [InlineData("children")]
    [InlineData("trash")]
    public async Task Objects_behind_a_page_of_hidden_ones_are_found_546(string mode)
    {
        var archived = mode == "trash";
        for (var i = 0; i < 5; i++)
        {
            await SeedFile($"hidden-{i}", $"doc-a-{i}.pdf", createdBy: "someone-else", archived: archived, objectAccessLevel: ObjectAccessLevel.Creator);
        }
        await SeedFile("visible", "doc-z.pdf", archived: archived);

        var page = mode switch
        {
            "search" => await _discovery.SearchAsync("doc", limit: 2),
            "children" => await _discovery.GetObjectAsync(null, limit: 2),
            _ => await _discovery.GetTrashAsync(limit: 2),
        };

        page.Items.Select(item => item.ItemId).Should().Equal("visible");
        page.HasMore.Should().BeFalse();
        page.NextCursor.Should().BeNull();
    }

    private Task GrantViewToTheCallerAsync(string resourceId) => _accessRepository.GrantAsync(new ObjectAccessPolicy
    {
        ItemId = $"policy-{resourceId}",
        TenantId = "tenant-1",
        ResourceId = resourceId,
        ResourceType = ObjectResourceType.File,
        PrincipalType = ObjectPrincipalType.User,
        PrincipalId = "user-1",
        Permission = ObjectPermission.View,
        Effect = ObjectEffect.Allow,
    });

    [Fact]
    public async Task Shared_objects_include_an_everyone_grant()
    {
        // Regression: ObjectDiscoveryService.MatchesSharePrincipal's switch was missing a case for
        // ObjectPrincipalType.Everyone, so it fell through to `_ => false` and an Everyone-shared
        // resource never appeared in this listing for any user - even though the same resource
        // resolves as fully viewable through ObjectAccessResolver, which already handles Everyone
        // correctly. That drift between the two switches is exactly what let this regress silently.
        await SeedFile("everyone-share", "everyone.pdf", createdBy: "someone-else");

        await _accessRepository.GrantAsync(new ObjectAccessPolicy
        {
            ItemId = "everyone-policy",
            TenantId = "tenant-1",
            ResourceId = "everyone-share",
            ResourceType = ObjectResourceType.File,
            PrincipalType = ObjectPrincipalType.Everyone,
            Permission = ObjectPermission.View,
            Effect = ObjectEffect.Allow,
        });

        var page = await _discovery.GetSharedAsync();

        page.Items.Select(item => item.ItemId).Should().Equal("everyone-share");
    }

    [Fact]
    public async Task Shared_objects_exclude_an_everyone_grant_on_a_resource_the_caller_created()
    {
        // The self-exclusion rule (you don't see your own objects in "shared with me") must still
        // apply to an Everyone grant the same as any other principal type.
        await SeedFile("own-everyone-share", "own-everyone.pdf");

        await _accessRepository.GrantAsync(new ObjectAccessPolicy
        {
            ItemId = "own-everyone-policy",
            TenantId = "tenant-1",
            ResourceId = "own-everyone-share",
            ResourceType = ObjectResourceType.File,
            PrincipalType = ObjectPrincipalType.Everyone,
            Permission = ObjectPermission.View,
            Effect = ObjectEffect.Allow,
        });

        var page = await _discovery.GetSharedAsync();

        page.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Shared_objects_include_a_role_share_only_in_its_scoped_organization()
    {
        await SeedFile("matching-role-org", "matching.pdf", createdBy: "someone-else");
        await SeedFile("other-role-org", "other.pdf", createdBy: "someone-else");

        await _accessRepository.GrantAsync(new ObjectAccessPolicy
        {
            ItemId = "matching-policy", TenantId = "tenant-1",
            ResourceId = "matching-role-org", ResourceType = ObjectResourceType.File,
            PrincipalType = ObjectPrincipalType.Role, PrincipalId = "editor",
            OrganizationId = "org-1", Permission = ObjectPermission.View,
            Effect = ObjectEffect.Allow,
        });
        await _accessRepository.GrantAsync(new ObjectAccessPolicy
        {
            ItemId = "other-policy", TenantId = "tenant-1",
            ResourceId = "other-role-org", ResourceType = ObjectResourceType.File,
            PrincipalType = ObjectPrincipalType.Role, PrincipalId = "editor",
            OrganizationId = "org-2", Permission = ObjectPermission.View,
            Effect = ObjectEffect.Allow,
        });

        var page = await _discovery.GetSharedAsync();

        page.Items.Select(item => item.ItemId).Should().Equal("matching-role-org");
    }

    [Fact]
    public async Task An_empty_query_returns_nothing_rather_than_everything()
    {
        await SeedFile("file-1", "report.pdf");

        (await _discovery.SearchAsync("   ")).Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Search_carries_the_resolved_permissions_on_each_hit()
    {
        await SeedFile("file-1", "report.pdf");

        var item = (await _discovery.SearchAsync("report")).Items.Single();

        item.Permissions.CanView.Should().BeTrue();
        item.Permissions.CanManage.Should().BeTrue("the caller owns it");
    }

    [Fact]
    public async Task Search_pages_and_hands_back_a_cursor()
    {
        for (var i = 0; i < 5; i++)
        {
            await SeedFile($"file-{i}", $"report-{i}.pdf");
        }

        var first = await _discovery.SearchAsync("report", limit: 2);

        first.Items.Should().HaveCount(2);
        first.HasMore.Should().BeTrue();
        first.NextCursor.Should().NotBeNull();

        var second = await _discovery.SearchAsync("report", cursor: first.NextCursor, limit: 2);

        second.Items.Should().HaveCount(2);
        second.Items.Select(i => i.ItemId).Should().NotIntersectWith(first.Items.Select(i => i.ItemId));
    }

    // ---------- Trash ----------

    [Fact]
    public async Task The_trash_lists_only_archived_objects()
    {
        await SeedFile("live", "live.pdf");
        await SeedFile("gone", "gone.pdf", archived: true);

        var page = await _discovery.GetTrashAsync();

        page.Items.Should().ContainSingle().Which.ItemId.Should().Be("gone");
    }

    [Fact]
    public async Task The_trash_hides_other_peoples_objects()
    {
        await SeedFile("theirs", "theirs.pdf", createdBy: "someone-else", archived: true);
        await GrantViewToAnotherUserAsync("theirs");

        (await _discovery.GetTrashAsync()).Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Restoring_returns_a_file_to_the_live_listing()
    {
        await SeedFile("file-1", "report.pdf", archived: true);

        var result = await _discovery.RestoreAsync("file-1");

        result.IsSuccess.Should().BeTrue();
        (await Files.Find(f => f.ItemId == "file-1").FirstAsync()).IsArchived.Should().BeFalse();
    }

    [Fact]
    public async Task Restoring_a_directory_works_the_same_way()
    {
        await SeedDirectory("dir-1", "Reports", archived: true);

        var result = await _discovery.RestoreAsync("dir-1");

        result.IsSuccess.Should().BeTrue();
        (await Directories.Find(d => d.ItemId == "dir-1").FirstAsync()).IsArchived.Should().BeFalse();
    }

    [Theory]
    [InlineData("file-1")]
    [InlineData("dir-2")]
    public async Task Restoring_one_item_from_a_deleted_directory_brings_the_directories_above_it_back(string restoredId)
    {
        await SeedDirectory("dir-1", "Reports", archived: true);
        await SeedDirectory("dir-2", "2026", archived: true, ancestorIds: new List<string> { "dir-1" });
        await SeedFile("file-1", "report.pdf", archived: true, ancestorIds: new List<string> { "dir-1", "dir-2" });
        await SeedFile("sibling", "other.pdf", archived: true, ancestorIds: new List<string> { "dir-1" });

        (await _discovery.RestoreAsync(restoredId)).IsSuccess.Should().BeTrue();

        (await Directories.Find(d => d.ItemId == "dir-1").FirstAsync()).IsArchived.Should().BeFalse();
        (await Directories.Find(d => d.ItemId == "dir-2").FirstAsync()).IsArchived.Should().BeFalse();
        (await Files.Find(f => f.ItemId == "file-1").FirstAsync()).IsArchived.Should().BeFalse();
        (await Files.Find(f => f.ItemId == "sibling").FirstAsync()).IsArchived.Should().BeTrue("only what was asked for is restored");
    }

    [Theory]
    [InlineData("file-1")]
    [InlineData("dir-2")]
    public async Task Restoring_an_item_whose_directory_the_caller_cannot_restore_is_refused_and_changes_nothing(string restoredId)
    {
        await SeedDirectory("theirs", "Reports", createdBy: "someone-else", archived: true);
        await GrantViewToAnotherUserAsync("theirs");
        await SeedDirectory("dir-2", "2026", archived: true, ancestorIds: new List<string> { "theirs" });
        await SeedFile("file-1", "report.pdf", archived: true, ancestorIds: new List<string> { "theirs" });

        (await _discovery.RestoreAsync(restoredId)).Status.Should().Be(TrashOperationStatus.NotPermitted);

        (await Directories.CountDocumentsAsync(d => !d.IsArchived)).Should().Be(0);
        (await Files.CountDocumentsAsync(f => !f.IsArchived)).Should().Be(0);
    }

    [Fact]
    public async Task Restoring_something_that_is_not_in_the_trash_reports_not_found()
    {
        await SeedFile("file-1", "report.pdf");

        (await _discovery.RestoreAsync("file-1")).Status.Should().Be(TrashOperationStatus.NotFound);
    }

    [Fact]
    public async Task Restoring_an_object_the_caller_cannot_delete_is_refused()
    {
        await SeedFile("theirs", "theirs.pdf", createdBy: "someone-else", archived: true);
        await GrantViewToAnotherUserAsync("theirs");

        var result = await _discovery.RestoreAsync("theirs");

        result.Status.Should().Be(TrashOperationStatus.NotPermitted);
        (await Files.Find(f => f.ItemId == "theirs").FirstAsync()).IsArchived.Should().BeTrue();
    }

    [Fact]
    public async Task Emptying_an_item_from_the_trash_also_removes_its_access_entries()
    {
        await SeedFile("file-1", "report.pdf", archived: true);
        await _accessRepository.GrantAsync(new ObjectAccessPolicy
        {
            ItemId = "policy-1",
            TenantId = "tenant-1",
            ResourceId = "file-1",
            ResourceType = ObjectResourceType.File,
            PrincipalType = ObjectPrincipalType.User,
            PrincipalId = "user-2",
            Permission = ObjectPermission.View,
            Effect = ObjectEffect.Allow,
        });

        var result = await _discovery.DeleteFromTrashAsync("file-1");

        result.IsSuccess.Should().BeTrue();
        (await Files.CountDocumentsAsync(f => f.ItemId == "file-1")).Should().Be(0);
        (await _accessRepository.GetByResourceAsync("file-1")).Should().BeEmpty();
        _fileManagement.Verify(f => f.DeleteFileAsync(It.Is<DeleteFileRequest>(request =>
            request.FileId == "file-1" && request.Permanent)), Times.Once);
    }

    [Theory]
    [InlineData("SftpStorage", TrashOperationStatus.StorageDeleteFailed)]
    [InlineData("Configuration", TrashOperationStatus.NotFound)]
    public async Task Emptying_a_file_reports_when_the_storage_server_did_not_delete_it(string field, TrashOperationStatus expected)
    {
        await SeedFile("file-1", "report.pdf", archived: true);
        _fileManagement
            .Setup(f => f.DeleteFileAsync(It.IsAny<DeleteFileRequest>()))
            .ReturnsAsync(new BaseResponse { IsSuccess = false, Errors = new Dictionary<string, string> { [field] = "failed" } });

        (await _discovery.DeleteFromTrashAsync("file-1")).Status.Should().Be(expected);
    }

    [Fact]
    public async Task Emptying_a_directory_reports_when_the_storage_server_did_not_delete_a_file()
    {
        await SeedDirectory("dir-1", "Reports", archived: true);
        await SeedFile("file-1", "report.pdf", archived: true, ancestorIds: new List<string> { "dir-1" });
        _fileManagement
            .Setup(f => f.DeleteFileForDirectoryCascadeAsync(It.IsAny<DeleteFileRequest>()))
            .ReturnsAsync(new BaseResponse { IsSuccess = false, Errors = new Dictionary<string, string> { ["SftpStorage"] = "failed" } });

        (await _discovery.DeleteFromTrashAsync("dir-1")).Status.Should().Be(TrashOperationStatus.StorageDeleteFailed);
        (await Directories.CountDocumentsAsync(d => d.ItemId == "dir-1")).Should().Be(1);
    }

    [Fact]
    public async Task Emptying_an_object_the_caller_cannot_delete_is_refused()
    {
        await SeedFile("theirs", "theirs.pdf", createdBy: "someone-else", archived: true);
        await GrantViewToAnotherUserAsync("theirs");

        var result = await _discovery.DeleteFromTrashAsync("theirs");

        result.Status.Should().Be(TrashOperationStatus.NotPermitted);
        (await Files.CountDocumentsAsync(f => f.ItemId == "theirs")).Should().Be(1);
    }

    private Task GrantViewToAnotherUserAsync(string resourceId) => _accessRepository.GrantAsync(new ObjectAccessPolicy
    {
        ItemId = $"{resourceId}-other-user-policy",
        TenantId = "tenant-1",
        ResourceId = resourceId,
        ResourceType = ObjectResourceType.File,
        PrincipalType = ObjectPrincipalType.User,
        PrincipalId = "user-2",
        Permission = ObjectPermission.View,
        Effect = ObjectEffect.Allow,
    });

    [Fact]
    public async Task Trash_operations_are_audited()
    {
        await SeedFile("file-1", "report.pdf", archived: true);

        await _discovery.RestoreAsync("file-1");

        var audit = await _accessRepository.GetAuditForResourceAsync("file-1");
        audit.Should().ContainSingle().Which.Action.Should().Be("Restore");
    }

    // ---------- blocks-data#418 H10: stored names are never revalidated ----------

    [Fact]
    public async Task H10_a_file_whose_stored_name_breaks_the_new_rules_is_still_listed_trashed_and_restored()
    {
        await SeedFile("bad-live", "Icon\r");
        await SeedFile("bad-trashed", "a/b\u0007.txt", archived: true);

        (await _discovery.GetObjectAsync(null)).Items.Select(i => i.ItemId).Should().Contain("bad-live");
        (await _discovery.GetTrashAsync()).Items.Select(i => i.ItemId).Should().Equal("bad-trashed");

        var restored = await _discovery.RestoreAsync("bad-trashed");

        restored.IsSuccess.Should().BeTrue();
        (await Files.Find(f => f.ItemId == "bad-trashed").FirstAsync()).Name.Should().Be("a/b\u0007.txt");
    }
}
