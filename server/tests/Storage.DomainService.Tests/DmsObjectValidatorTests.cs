using DomainService.Storage.Dms;
using FluentAssertions;
using Storage.DomainService.Entities;
using Storage.DomainService.Enums;
using Storage.DomainService.Services;
using Storage.DomainService.Storage.Validators;
using Blocks.Genesis.Entities.Data;

namespace Storage.DomainService.Tests;

/// <summary>
/// Rejection rules for the DMS request contracts. These validators only cover shape and
/// range: anything needing a database read, such as whether a name is already taken or
/// whether the caller may act on a resource, belongs to the service and is tested there.
/// </summary>
public class DmsObjectValidatorTests
{
    private static string ValidCursor() =>
        new ObjectCursor { Type = StructureType.File, Name = "doc.txt", ItemId = "file-1" }.Encode();

    // Create directory

    [Fact]
    public void A_directory_name_is_required()
    {
        var result = new CreateDirectoryRequestValidator().Validate(new CreateDirectoryRequest { Name = "" });

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.PropertyName == nameof(CreateDirectoryRequest.Name));
    }

    [Theory]
    [InlineData("reports/2026")]
    [InlineData("reports\\2026")]
    [InlineData(" leading")]
    [InlineData("trailing ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("   ")]
    public void A_directory_name_that_would_break_a_path_is_rejected(string name)
    {
        // Path separators and the relative-path names would corrupt FullPath, and
        // surrounding whitespace produces two directorys that look identical in a tree.
        new CreateDirectoryRequestValidator()
            .Validate(new CreateDirectoryRequest { Name = name })
            .IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("Quarterly Reports")]
    [InlineData("2026-07")]
    [InlineData("naïve café")]
    [InlineData("a.b.c")]
    public void An_ordinary_directory_name_is_accepted(string name)
    {
        new CreateDirectoryRequestValidator()
            .Validate(new CreateDirectoryRequest { Name = name })
            .IsValid.Should().BeTrue();
    }

    [Fact]
    public void A_directory_name_longer_than_the_limit_is_rejected()
    {
        new CreateDirectoryRequestValidator()
            .Validate(new CreateDirectoryRequest { Name = new string('a', 256) })
            .IsValid.Should().BeFalse();
    }

    [Fact]
    public void A_directory_may_be_created_at_the_top_level()
    {
        new CreateDirectoryRequestValidator()
            .Validate(new CreateDirectoryRequest { Name = "Root level", ParentDirectoryId = null })
            .IsValid.Should().BeTrue();
    }

    [Fact]
    public void A_directory_update_may_omit_the_name_but_not_supply_a_bad_one()
    {
        var validator = new UpdateDirectoryRequestValidator();

        validator.Validate(new UpdateDirectoryRequest { DirectoryId = "dir-1" }).IsValid.Should().BeTrue();
        validator.Validate(new UpdateDirectoryRequest { DirectoryId = "dir-1", Name = "ok" }).IsValid.Should().BeTrue();
        validator.Validate(new UpdateDirectoryRequest { DirectoryId = "dir-1", Name = "bad/name" }).IsValid.Should().BeFalse();
        validator.Validate(new UpdateDirectoryRequest { DirectoryId = "", Name = "ok" }).IsValid.Should().BeFalse();
    }

    [Fact]
    public void A_directory_access_level_must_be_creator_or_organization()
    {
        var create = new CreateDirectoryRequestValidator();

        create.Validate(new CreateDirectoryRequest { Name = "Reports", ObjectAccessLevel = "Everyone" }).IsValid.Should().BeFalse();
        create.Validate(new CreateDirectoryRequest { Name = "Reports", ObjectAccessLevel = "organization" }).IsValid.Should().BeTrue();
        create.Validate(new CreateDirectoryRequest { Name = "Reports", ObjectAccessLevel = null }).IsValid.Should().BeTrue();
    }

    [Fact]
    public void A_directory_update_checks_the_access_level_only_when_it_changes_it()
    {
        var validator = new UpdateDirectoryRequestValidator();

        validator.Validate(new UpdateDirectoryRequest { DirectoryId = "dir-1", ObjectAccessLevel = "Everyone", UpdateObjectAccessLevel = true })
            .IsValid.Should().BeFalse();
        validator.Validate(new UpdateDirectoryRequest { DirectoryId = "dir-1", ObjectAccessLevel = "Everyone", UpdateObjectAccessLevel = false })
            .IsValid.Should().BeTrue("the level is ignored unless the update asks to change it");
    }

    [Fact]
    public void A_directory_description_longer_than_the_limit_is_rejected()
    {
        new CreateDirectoryRequestValidator()
            .Validate(new CreateDirectoryRequest { Name = "Reports", Description = new string('a', 2001) })
            .IsValid.Should().BeFalse();
        new UpdateDirectoryRequestValidator()
            .Validate(new UpdateDirectoryRequest { DirectoryId = "dir-1", Description = new string('a', 2001) })
            .IsValid.Should().BeFalse();
    }

    // Listing

    [Fact]
    public void A_children_request_accepts_an_empty_directory_for_root_listings()
    {
        var validator = new GetObjectRequestValidator();

        // An empty parent directory id selects the root listing rather than being rejected,
        // so the storage page can call the same endpoint before any directory has been opened.
        validator.Validate(new GetObjectRequest { ParentDirectoryId = "" }).IsValid.Should().BeTrue();
        validator.Validate(new GetObjectRequest { ParentDirectoryId = "dir-1", Limit = 0 }).IsValid.Should().BeFalse();
        validator.Validate(new GetObjectRequest { ParentDirectoryId = "dir-1", Limit = 201 }).IsValid.Should().BeFalse();
        validator.Validate(new GetObjectRequest { ParentDirectoryId = "dir-1", Limit = 50 }).IsValid.Should().BeTrue();
    }

    [Fact]
    public void A_cursor_is_accepted_when_it_decodes_and_rejected_when_it_does_not()
    {
        var validator = new GetObjectRequestValidator();

        validator.Validate(new GetObjectRequest { ParentDirectoryId = "dir-1", Cursor = null }).IsValid.Should().BeTrue();
        validator.Validate(new GetObjectRequest { ParentDirectoryId = "dir-1", Cursor = ValidCursor() }).IsValid.Should().BeTrue();
        validator.Validate(new GetObjectRequest { ParentDirectoryId = "dir-1", Cursor = "obviously not base64 !!" }).IsValid.Should().BeFalse();
    }

    [Fact]
    public void A_children_search_longer_than_a_name_is_rejected()
    {
        var validator = new GetObjectRequestValidator();

        validator.Validate(new GetObjectRequest { Search = new string('a', 256) }).IsValid.Should().BeFalse();
        validator.Validate(new GetObjectRequest { Search = new string('a', 255) }).IsValid.Should().BeTrue();
    }

    [Fact]
    public void A_shared_listing_validates_its_page_size_and_cursor()
    {
        var validator = new SharedObjectRequestValidator();

        validator.Validate(new SharedObjectRequest { Limit = 0 }).IsValid.Should().BeFalse();
        validator.Validate(new SharedObjectRequest { Limit = 201 }).IsValid.Should().BeFalse();
        validator.Validate(new SharedObjectRequest { Cursor = "bad!" }).IsValid.Should().BeFalse();
        validator.Validate(new SharedObjectRequest { Limit = 200, Cursor = ValidCursor() }).IsValid.Should().BeTrue();
    }

    // Copy and move

    [Fact]
    public void Copy_and_move_both_need_a_source_and_a_target()
    {
        new CopyFileRequestValidator().Validate(new CopyFileRequest { FileId = "", TargetDirectoryId = "dir-1" }).IsValid.Should().BeFalse();
        new CopyFileRequestValidator().Validate(new CopyFileRequest { FileId = "file-1", TargetDirectoryId = "" }).IsValid.Should().BeFalse();
        new CopyFileRequestValidator().Validate(new CopyFileRequest { FileId = "file-1", TargetDirectoryId = "dir-1" }).IsValid.Should().BeTrue();

        new MoveFileRequestValidator().Validate(new MoveFileRequest { FileId = "file-1", TargetDirectoryId = "" }).IsValid.Should().BeFalse();
        new MoveFileRequestValidator().Validate(new MoveFileRequest { FileId = "file-1", TargetDirectoryId = "dir-1" }).IsValid.Should().BeTrue();
    }

    [Fact]
    public void A_rename_needs_the_file_and_a_name_within_the_limit()
    {
        var validator = new RenameFileRequestValidator();

        validator.Validate(new RenameFileRequest { FileId = "", Name = "report.pdf" }).IsValid.Should().BeFalse();
        validator.Validate(new RenameFileRequest { FileId = "file-1", Name = "" }).IsValid.Should().BeFalse();
        validator.Validate(new RenameFileRequest { FileId = "file-1", Name = new string('a', 256) }).IsValid.Should().BeFalse();
        validator.Validate(new RenameFileRequest { FileId = "file-1", Name = "report.pdf" }).IsValid.Should().BeTrue();
    }

    [Fact]
    public void A_directory_move_needs_the_directory()
    {
        new MoveDirectoryRequestValidator()
            .Validate(new MoveDirectoryRequest { DirectoryId = "", TargetDirectoryId = "dir-2" })
            .IsValid.Should().BeFalse();
    }

    [Fact]
    public void A_directory_cannot_be_moved_into_itself()
    {
        var validator = new MoveDirectoryRequestValidator();

        validator.Validate(new MoveDirectoryRequest { DirectoryId = "dir-1", TargetDirectoryId = "dir-1" }).IsValid.Should().BeFalse();
        validator.Validate(new MoveDirectoryRequest { DirectoryId = "dir-1", TargetDirectoryId = "dir-2" }).IsValid.Should().BeTrue();
    }

    [Fact]
    public void A_directory_may_be_moved_to_the_top_level()
    {
        // An empty target means the top level, which is legitimate. Only the descendant
        // case needs the stored hierarchy, so the service checks that rather than this.
        new MoveDirectoryRequestValidator()
            .Validate(new MoveDirectoryRequest { DirectoryId = "dir-1", TargetDirectoryId = null })
            .IsValid.Should().BeTrue();
    }

    // Access

    [Theory]
    [InlineData(ObjectPrincipalType.User)]
    [InlineData(ObjectPrincipalType.Role)]
    [InlineData(ObjectPrincipalType.Organization)]
    public void A_grant_needs_a_principal_for_every_kind_except_everyone(ObjectPrincipalType principalType)
    {
        var result = new GrantAccessRequestValidator().Validate(new GrantAccessRequest
        {
            ResourceId = "dir-1",
            ResourceType = ObjectResourceType.Directory,
            PrincipalType = principalType,
            PrincipalId = null,
            Permission = ObjectPermission.View,
        });

        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void An_everyone_grant_needs_no_principal()
    {
        new GrantAccessRequestValidator().Validate(new GrantAccessRequest
        {
            ResourceId = "dir-1",
            ResourceType = ObjectResourceType.Directory,
            PrincipalType = ObjectPrincipalType.Everyone,
            PrincipalId = null,
            Permission = ObjectPermission.View,
        }).IsValid.Should().BeTrue();
    }

    [Fact]
    public void An_organization_scope_is_valid_only_for_a_role_principal()
    {
        var validator = new GrantAccessRequestValidator();
        var roleGrant = new GrantAccessRequest
        {
            ResourceId = "dir-1", ResourceType = ObjectResourceType.Directory,
            PrincipalType = ObjectPrincipalType.Role, PrincipalId = "r2",
            OrganizationId = "o2", Permission = ObjectPermission.View,
        };

        validator.Validate(roleGrant).IsValid.Should().BeTrue();
        roleGrant.PrincipalType = ObjectPrincipalType.User;
        validator.Validate(roleGrant).IsValid.Should().BeFalse();
    }

    [Fact]
    public void A_share_accepts_an_organization_scoped_role()
    {
        new ShareObjectRequestValidator().Validate(new ShareObjectRequest
        {
            ResourceId = "file-5", ResourceType = ObjectResourceType.File,
            PrincipalType = ObjectPrincipalType.Role, PrincipalId = "r2",
            OrganizationId = "o2", Permission = ObjectPermission.View,
        }).IsValid.Should().BeTrue();
    }

    private static ShareObjectRequest ValidShare() => new()
    {
        ResourceId = "file-5", ResourceType = ObjectResourceType.File,
        PrincipalType = ObjectPrincipalType.User, PrincipalId = "user-9",
        Permission = ObjectPermission.View,
    };

    [Theory]
    [InlineData(ObjectPrincipalType.User)]
    [InlineData(ObjectPrincipalType.Role)]
    [InlineData(ObjectPrincipalType.Organization)]
    public void A_share_needs_a_principal_for_every_kind_except_everyone(ObjectPrincipalType principalType)
    {
        var share = ValidShare();
        share.PrincipalType = principalType;
        share.PrincipalId = "";

        new ShareObjectRequestValidator().Validate(share).IsValid.Should().BeFalse();
    }

    [Fact]
    public void A_share_with_everyone_needs_no_principal()
    {
        var share = ValidShare();
        share.PrincipalType = ObjectPrincipalType.Everyone;
        share.PrincipalId = null;

        new ShareObjectRequestValidator().Validate(share).IsValid.Should().BeTrue();
    }

    [Fact]
    public void A_share_rejects_an_organization_scope_on_a_non_role_principal()
    {
        var share = ValidShare();
        share.OrganizationId = "o2";

        new ShareObjectRequestValidator().Validate(share).IsValid.Should().BeFalse();
    }

    [Fact]
    public void A_share_rejects_a_past_expiry()
    {
        var validator = new ShareObjectRequestValidator();
        var share = ValidShare();

        share.ExpiresAt = DateTime.UtcNow.AddMinutes(-1);
        validator.Validate(share).IsValid.Should().BeFalse();
        share.ExpiresAt = DateTime.UtcNow.AddHours(1);
        validator.Validate(share).IsValid.Should().BeTrue();
    }

    [Fact]
    public void A_share_needs_a_resource_and_defined_enum_values()
    {
        var validator = new ShareObjectRequestValidator();

        var share = ValidShare();
        share.ResourceId = "";
        validator.Validate(share).IsValid.Should().BeFalse();

        share = ValidShare();
        share.ResourceType = default;
        validator.Validate(share).IsValid.Should().BeFalse();

        share = ValidShare();
        share.Permission = (ObjectPermission)99;
        validator.Validate(share).IsValid.Should().BeFalse();
    }

    [Fact]
    public void A_grant_with_an_undefined_enum_value_is_rejected()
    {
        // Guards against a client posting a number outside the contract, which would
        // otherwise land in storage as an unrecognised permission.
        new GrantAccessRequestValidator().Validate(new GrantAccessRequest
        {
            ResourceId = "dir-1",
            ResourceType = ObjectResourceType.Directory,
            PrincipalType = ObjectPrincipalType.Everyone,
            Permission = (ObjectPermission)99,
        }).IsValid.Should().BeFalse();
    }

    [Fact]
    public void An_expiry_in_the_past_is_rejected()
    {
        var validator = new GrantAccessRequestValidator();

        GrantAccessRequest WithExpiry(DateTime? expiry) => new()
        {
            ResourceId = "dir-1",
            ResourceType = ObjectResourceType.Directory,
            PrincipalType = ObjectPrincipalType.Everyone,
            Permission = ObjectPermission.View,
            ExpiresAt = expiry,
        };

        validator.Validate(WithExpiry(DateTime.UtcNow.AddMinutes(-1))).IsValid.Should().BeFalse();
        validator.Validate(WithExpiry(DateTime.UtcNow.AddHours(1))).IsValid.Should().BeTrue();
        validator.Validate(WithExpiry(null)).IsValid.Should().BeTrue("no expiry means a permanent grant");
    }

    [Fact]
    public void A_grant_that_omits_the_resource_type_is_rejected()
    {
        // The Object enums deliberately start at 1, so an omitted value lands on 0 and
        // fails the enum check rather than defaulting silently to Directory.
        new GrantAccessRequestValidator().Validate(new GrantAccessRequest
        {
            ResourceId = "dir-1",
            PrincipalType = ObjectPrincipalType.Everyone,
            Permission = ObjectPermission.View,
        }).IsValid.Should().BeFalse();
    }

    [Fact]
    public void A_negative_priority_is_rejected()
    {
        new GrantAccessRequestValidator().Validate(new GrantAccessRequest
        {
            ResourceId = "dir-1",
            ResourceType = ObjectResourceType.Directory,
            PrincipalType = ObjectPrincipalType.Everyone,
            Permission = ObjectPermission.View,
            Priority = -1,
        }).IsValid.Should().BeFalse();
    }

    [Fact]
    public void Revoke_needs_both_the_resource_and_the_entry()
    {
        var validator = new RevokeAccessRequestValidator();

        validator.Validate(new RevokeAccessRequest { ResourceId = "dir-1", PolicyItemId = "" }).IsValid.Should().BeFalse();
        validator.Validate(new RevokeAccessRequest { ResourceId = "", PolicyItemId = "p-1" }).IsValid.Should().BeFalse();
        validator.Validate(new RevokeAccessRequest { ResourceId = "dir-1", PolicyItemId = "p-1" }).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Toggling_inheritance_needs_a_resource_and_accepts_either_setting()
    {
        var validator = new ToggleInheritanceRequestValidator();

        validator.Validate(new ToggleInheritanceRequest { ResourceId = "" }).IsValid.Should().BeFalse();
        validator.Validate(new ToggleInheritanceRequest { ResourceId = "dir-1", InheritsParentAccess = false }).IsValid.Should().BeTrue(
            "whether switching it off is safe depends on stored entries, so the service decides that");
        validator.Validate(new ToggleInheritanceRequest { ResourceId = "dir-1", InheritsParentAccess = true }).IsValid.Should().BeTrue();
    }

    // Search, trash and versions

    [Fact]
    public void A_search_needs_a_query_and_a_sane_page_size()
    {
        var validator = new ObjectSearchRequestValidator();

        validator.Validate(new ObjectSearchRequest { Query = "" }).IsValid.Should().BeFalse();
        validator.Validate(new ObjectSearchRequest { Query = "report", Limit = 0 }).IsValid.Should().BeFalse();
        validator.Validate(new ObjectSearchRequest { Query = "report", Limit = 20 }).IsValid.Should().BeTrue();
        validator.Validate(new ObjectSearchRequest { Query = "report", Cursor = "bad!" }).IsValid.Should().BeFalse();
    }

    [Fact]
    public void A_trash_listing_validates_its_page_size_and_cursor()
    {
        var validator = new TrashRequestValidator();

        validator.Validate(new TrashRequest { Limit = 0 }).IsValid.Should().BeFalse();
        validator.Validate(new TrashRequest { Limit = 201 }).IsValid.Should().BeFalse();
        validator.Validate(new TrashRequest { Limit = 50, Cursor = ValidCursor() }).IsValid.Should().BeTrue();

        new RestoreFromTrashRequestValidator().Validate(new RestoreFromTrashRequest { ResourceId = "" }).IsValid.Should().BeFalse();
    }

    [Fact]
    public void A_version_listing_uses_a_version_number_as_its_cursor()
    {
        // Deliberately different from the encoded listing cursor, so it is validated
        // differently rather than being run through the base64 decoder.
        var validator = new GetFileVersionsRequestValidator();

        validator.Validate(new GetFileVersionsRequest { FileId = "file-1", Cursor = "12" }).IsValid.Should().BeTrue();
        validator.Validate(new GetFileVersionsRequest { FileId = "file-1", Cursor = null }).IsValid.Should().BeTrue();
        validator.Validate(new GetFileVersionsRequest { FileId = "file-1", Cursor = ValidCursor() }).IsValid.Should().BeFalse();
        validator.Validate(new GetFileVersionsRequest { FileId = "file-1", Limit = 101 }).IsValid.Should().BeFalse();
        validator.Validate(new GetFileVersionsRequest { FileId = "" }).IsValid.Should().BeFalse();
    }

    [Fact]
    public void Creating_a_version_needs_the_file()
    {
        new CreateFileVersionRequestValidator().Validate(new CreateFileVersionRequest { FileId = "" }).IsValid.Should().BeFalse();
        new CreateFileVersionRequestValidator().Validate(new CreateFileVersionRequest { FileId = "file-1" }).IsValid.Should().BeTrue();
    }

    // Bulk share

    private static ShareObjectsRequest ValidBulkShare() => new()
    {
        ResourceIds = ["dir-1", "file-5"],
        Principals = [new SharePrincipal { PrincipalType = ObjectPrincipalType.User, PrincipalId = "user-9" }],
        Permission = ObjectPermission.View,
    };

    [Fact]
    public void A_bulk_share_with_resources_and_principals_is_valid()
    {
        new ShareObjectsRequestValidator().Validate(ValidBulkShare()).IsValid.Should().BeTrue();
    }

    [Fact]
    public void A_bulk_share_needs_at_least_one_resource_and_one_principal()
    {
        var validator = new ShareObjectsRequestValidator();

        var noResources = ValidBulkShare();
        noResources.ResourceIds = [];
        validator.Validate(noResources).IsValid.Should().BeFalse();

        var noPrincipals = ValidBulkShare();
        noPrincipals.Principals = [];
        validator.Validate(noPrincipals).IsValid.Should().BeFalse();
    }

    [Fact]
    public void A_bulk_share_rejects_more_than_fifty_resources_or_principals()
    {
        var validator = new ShareObjectsRequestValidator();
        static List<SharePrincipal> Users(int count) => Enumerable.Range(0, count)
            .Select(i => new SharePrincipal { PrincipalType = ObjectPrincipalType.User, PrincipalId = $"user-{i}" }).ToList();

        var request = ValidBulkShare();
        request.ResourceIds = Enumerable.Range(0, 51).Select(i => $"dir-{i}").ToList();
        validator.Validate(request).IsValid.Should().BeFalse();
        request.ResourceIds = Enumerable.Range(0, 50).Select(i => $"dir-{i}").ToList();
        validator.Validate(request).IsValid.Should().BeTrue();

        request.Principals = Users(51);
        validator.Validate(request).IsValid.Should().BeFalse();
        request.Principals = Users(50);
        validator.Validate(request).IsValid.Should().BeTrue();
    }

    [Fact]
    public void A_bulk_share_rejects_a_blank_resource_id()
    {
        var request = ValidBulkShare();
        request.ResourceIds = ["dir-1", " "];

        new ShareObjectsRequestValidator().Validate(request).IsValid.Should().BeFalse();
    }

    [Fact]
    public void A_bulk_share_principal_follows_the_single_share_rules()
    {
        var validator = new ShareObjectsRequestValidator();
        bool Valid(SharePrincipal principal)
        {
            var request = ValidBulkShare();
            request.Principals = [principal];
            return validator.Validate(request).IsValid;
        }

        Valid(new SharePrincipal { PrincipalType = ObjectPrincipalType.User }).Should().BeFalse();
        Valid(new SharePrincipal { PrincipalType = ObjectPrincipalType.Everyone }).Should().BeTrue();
        Valid(new SharePrincipal { PrincipalType = ObjectPrincipalType.User, PrincipalId = "user-9", OrganizationId = "o2" }).Should().BeFalse();
        Valid(new SharePrincipal { PrincipalType = ObjectPrincipalType.Role, PrincipalId = "r2", OrganizationId = "o2" }).Should().BeTrue();
        Valid(new SharePrincipal { PrincipalType = (ObjectPrincipalType)99, PrincipalId = "x" }).Should().BeFalse();
    }

    [Fact]
    public void A_bulk_share_rejects_a_past_expiry_and_an_undefined_permission()
    {
        var validator = new ShareObjectsRequestValidator();

        var expired = ValidBulkShare();
        expired.ExpiresAt = DateTime.UtcNow.AddMinutes(-1);
        validator.Validate(expired).IsValid.Should().BeFalse();

        var undefined = ValidBulkShare();
        undefined.Permission = (ObjectPermission)99;
        validator.Validate(undefined).IsValid.Should().BeFalse();
    }
}

/// <summary>
/// The name rules of blocks-data#418 (spec §6.5): directory create/update, rename and new-file uploads reject
/// control characters, path separators, surrounding whitespace, "." and "..", with one message per property.
/// </summary>
public class DmsNameRuleTests
{
    private const string NameError =
        "Name must not be blank, contain a path separator or control characters, or have leading or trailing whitespace.";

    public static TheoryData<string> ControlCharacterNames => new()
    {
        "Icon\r", "a\u0000b.txt", "tab\there.txt", "line\nbreak.txt", "bell\u0007.pdf", "del\u007F.txt", "c1\u0085.txt", "c1\u009F.txt",
    };

    public static TheoryData<string> UnusableNames => new()
    {
        "a/b.txt", "a\\b.txt", " leading.txt", "trailing.txt ", ".", "..",
    };

    [Fact]
    public void The_shared_message_is_the_one_the_spec_prescribes()
    {
        DmsValidationRules.UnusableNameMessage.Should().Be(NameError);
    }

    // C6

    [Theory]
    [MemberData(nameof(ControlCharacterNames))]
    public void C6_a_control_character_is_rejected_for_directories_renames_and_new_uploads(string name)
    {
        new CreateDirectoryRequestValidator().Validate(new CreateDirectoryRequest { Name = name })
            .Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be(NameError);
        new UpdateDirectoryRequestValidator().Validate(new UpdateDirectoryRequest { DirectoryId = "dir-1", Name = name })
            .Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be(NameError);
        new RenameFileRequestValidator().Validate(new RenameFileRequest { FileId = "file-1", Name = name })
            .Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be(NameError);
        DmsValidationRules.NewFileNameError(name).Should().Be(NameError);
    }

    // C7, E7, E8

    [Theory]
    [MemberData(nameof(UnusableNames))]
    public void C7_E7_E8_separators_surrounding_whitespace_and_dot_names_are_rejected_with_the_same_message(string name)
    {
        new CreateDirectoryRequestValidator().Validate(new CreateDirectoryRequest { Name = name })
            .Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be(NameError);
        new RenameFileRequestValidator().Validate(new RenameFileRequest { FileId = "file-1", Name = name })
            .Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be(NameError);
        DmsValidationRules.NewFileNameError(name).Should().Be(NameError);
    }

    [Fact]
    public void C7_a_blank_name_gets_only_the_existing_required_message()
    {
        var create = new CreateDirectoryRequestValidator().Validate(new CreateDirectoryRequest { Name = "" });
        var rename = new RenameFileRequestValidator().Validate(new RenameFileRequest { FileId = "file-1", Name = "" });

        create.Errors.Where(e => e.PropertyName == "Name").Should().ContainSingle().Which.ErrorCode.Should().Be("NotEmptyValidator");
        rename.Errors.Where(e => e.PropertyName == "Name").Should().ContainSingle().Which.ErrorCode.Should().Be("NotEmptyValidator");
        new UpdateDirectoryRequestValidator().Validate(new UpdateDirectoryRequest { DirectoryId = "dir-1", Name = "  " })
            .Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be(NameError);
    }

    // C8, H7

    [Fact]
    public void C8_a_new_upload_name_longer_than_255_characters_gets_a_length_error()
    {
        var error = DmsValidationRules.NewFileNameError(new string('a', 252) + ".txt");

        error.Should().NotBeNull().And.Contain("255").And.NotBe(NameError);
        DmsValidationRules.NewFileNameError(new string('a', 251) + ".txt").Should().BeNull();
    }

    [Theory]
    [InlineData("report.pdf")]
    [InlineData("Quarterly Report 2026.xlsx")]
    [InlineData("naïve café.txt")]
    [InlineData("a..b.txt")]
    [InlineData("e2e.bad.txt")]
    public void H7_a_valid_name_of_255_characters_or_fewer_is_accepted(string name)
    {
        DmsValidationRules.NewFileNameError(name).Should().BeNull();
        new RenameFileRequestValidator().Validate(new RenameFileRequest { FileId = "file-1", Name = name }).IsValid.Should().BeTrue();
    }

    // H9, E7

    [Fact]
    public void H9_E7_renaming_a_file_whose_stored_name_has_a_control_character_to_a_valid_name_is_accepted()
    {
        // The validator only ever sees the requested name; the stored name ("Icon\r") is not part of the request.
        new RenameFileRequestValidator().Validate(new RenameFileRequest { FileId = "file-with-icon-cr", Name = "Icon.png" })
            .IsValid.Should().BeTrue();
        new RenameFileRequestValidator().Validate(new RenameFileRequest { FileId = "file-with-icon-cr", Name = " Icon.png" })
            .Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be(NameError);
    }
}
