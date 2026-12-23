using Blocks.Genesis;
using DomainService.Configuration;
using DomainService.Storage;
using FluentAssertions;
using FluentValidation;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using Storage.DomainService.Dtos;
using Storage.DomainService.Entities;
using Storage.DomainService.Enums;
using Storage.DomainService.Services;
using Storage.DomainService.Storage;
using DataGateway.DomainService.Tests.Infrastructure;
using Blocks.Genesis.Entities.Data;
using File = Blocks.Genesis.Entities.Data.File;
using FileDirectory = Blocks.Genesis.Entities.Data.FileDirectory;

namespace Storage.DomainService.Tests;

/// <summary>
/// blocks-os-net-react#229: get-file, get-files and get-files-info return the file's real parent directory.
/// Every write path stores it as <c>DirectoryId</c>; documents written before the 2026-08-03 rename may still
/// carry only the legacy <c>ParentDirectoryID</c> element. These tests run against a real (ephemeral) MongoDB so
/// the driver performs the element-name matching a mock would skip, and they insert raw documents for the
/// legacy shapes the API can no longer create.
/// </summary>
[Collection("Mongo")]
public sealed class FileParentDirectoryReadTests : IDisposable
{
    private const string Legacy = "ParentDirectoryID";

    private readonly IMongoDatabase _db;
    private readonly IMongoDatabase _otherDb;
    private readonly FileRepository _repository;
    private readonly FileService _files;
    private readonly FileManagementService _management;

    public FileParentDirectoryReadTests(MongoFixture fixture)
    {
        _db = fixture.CreateDatabase();
        _otherDb = fixture.CreateDatabase();

        var provider = new Mock<IDbContextProvider>();
        provider.Setup(p => p.GetCollection<File>(It.IsAny<string>())).Returns((string n) => _db.GetCollection<File>(n));
        provider.Setup(p => p.GetCollection<FileDirectory>(It.IsAny<string>())).Returns((string n) => _db.GetCollection<FileDirectory>(n));
        provider.Setup(p => p.GetCollection<FileVersion>(It.IsAny<string>())).Returns((string n) => _db.GetCollection<FileVersion>(n));
        provider.Setup(p => p.GetCollection<ObjectAccessPolicy>(It.IsAny<string>())).Returns((string n) => _db.GetCollection<ObjectAccessPolicy>(n));
        provider.Setup(p => p.GetCollection<ObjectAuditLog>(It.IsAny<string>())).Returns((string n) => _db.GetCollection<ObjectAuditLog>(n));
        provider.Setup(p => p.GetDatabase()).Returns(_db);

        _repository = new FileRepository(provider.Object);
        _files = new FileService(provider.Object, new ObjectAccessRepository(provider.Object));
        _management = new FileManagementService(
            _repository,
            Mock.Of<IStorageServiceFactory>(),
            Mock.Of<IFileVersionRepository>(),
            Mock.Of<IStorageConfigurationProvider>(),
            Mock.Of<IFileDirectoryRepository>(),
            Mock.Of<IValidator<GetPreSignedUrlForUploadRequest>>(),
            Mock.Of<IValidator<LocalStorageUploadRequest>>(),
            Mock.Of<IValidator<UpdateFileRequest>>(),
            Mock.Of<IMessageClient>(),
            new ObjectAccessResolver(new ObjectAccessRepository(provider.Object)),
            Mock.Of<IObjectAccessRepository>(),
            Mock.Of<IUploadKeyRouter>(),
            Mock.Of<IUploadVerificationService>(),
            NullLogger<FileManagementService>.Instance,
            Mock.Of<IObjectItemWriter>());

        BlocksTestContext.Set(userId: "user-1", tenantId: "tenant-1");
    }

    public void Dispose()
    {
        BlocksTestContext.Clear();
        GC.SuppressFinalize(this);
    }

    // Helpers

    private static File NewFile(string id, string? directoryId, DateTime? created = null) => new()
    {
        ItemId = id,
        TenantId = "tenant-1",
        Name = $"{id}.txt",
        SystemName = $"{id}.txt",
        DirectoryId = directoryId,
        AncestorIds = string.IsNullOrEmpty(directoryId) ? new List<string>() : new List<string> { directoryId },
        Type = StructureType.File,
        Extension = "txt",
        SizeInBytes = 42,
        CurrentVersion = 1,
        CreatedBy = "author",
        CreatedDate = created ?? DateTime.UtcNow,
    };

    /// <summary>
    /// Stores <paramref name="id"/> as raw BSON. <c>missing</c> leaves an element out of the document entirely;
    /// any other value (including null) is written as is. The legacy element is the pre-rename name.
    /// </summary>
    private async Task<BsonDocument> RawFile(string id, string? directoryId, string? legacy, bool directoryIdMissing = false, bool legacyMissing = false, DateTime? created = null)
    {
        var doc = NewFile(id, directoryId, created).ToBsonDocument();
        if (directoryIdMissing) doc.Remove("DirectoryId");
        if (!legacyMissing) doc[Legacy] = legacy is null ? BsonNull.Value : new BsonString(legacy);
        await _db.GetCollection<BsonDocument>("Files").InsertOneAsync(doc);
        return doc;
    }

    private Task<BsonDocument> ReadRaw(string id) =>
        _db.GetCollection<BsonDocument>("Files").Find(new BsonDocument("_id", id)).SingleAsync();

    private Task Directory(string id) =>
        _db.GetCollection<FileDirectory>("FileDirectories").InsertOneAsync(new FileDirectory
        {
            ItemId = id,
            TenantId = "tenant-1",
            Name = id,
            SystemName = id,
            Type = StructureType.Directory,
            AncestorIds = new List<string>(),
            CreatedBy = "user-1",
            CreatedDate = DateTime.UtcNow,
        });

    private string? GetFileParent(string id)
    {
        var (_, files) = _repository.GetRequiredFiles([id], null);
        files.Should().ContainSingle();
        return files[0].ParentDirectoryID;
    }

    private async Task<List<GetFile>> FilesInfo(int page = 0, int pageSize = 10, string? name = null)
    {
        var response = await _management.GetFilesInfoAsync(new GetFilesInfoRequest
        {
            Page = page,
            PageSize = pageSize,
            Filter = name is null ? null : new GetFilesInfoFilter { Name = name },
        });
        response.Data.Should().NotBeNull();
        return response.Data!.ToList();
    }

    // get-file / get-files (GetRequiredFiles): spec 6.1, examples E1-E7

    [Fact]
    public async Task GetRequiredFiles_returns_the_stored_directory_of_a_new_upload_H1_E1()
    {
        await _db.GetCollection<File>("Files").InsertOneAsync(NewFile("file-1", "dir-A"));

        GetFileParent("file-1").Should().Be("dir-A");
    }

    [Fact]
    public async Task GetRequiredFiles_returns_each_files_own_directory_in_one_call_H2()
    {
        await _db.GetCollection<File>("Files").InsertManyAsync([NewFile("file-1", "dir-A"), NewFile("file-2", "dir-B")]);

        var (_, files) = _repository.GetRequiredFiles(["file-1", "file-2"], null);

        files.Should().HaveCount(2);
        files.Single(f => f.ItemId == "file-1").ParentDirectoryID.Should().Be("dir-A");
        files.Single(f => f.ItemId == "file-2").ParentDirectoryID.Should().Be("dir-B");
    }

    [Fact]
    public async Task GetRequiredFiles_falls_back_to_the_legacy_element_when_only_it_is_stored_H7_E2()
    {
        await RawFile("file-1", directoryId: null, legacy: "dir-L", directoryIdMissing: true);

        GetFileParent("file-1").Should().Be("dir-L");
    }

    [Fact]
    public async Task GetRequiredFiles_prefers_DirectoryId_over_a_different_legacy_value_C1_E3()
    {
        await RawFile("file-1", directoryId: "dir-B", legacy: "dir-L");

        GetFileParent("file-1").Should().Be("dir-B");
    }

    [Fact]
    public async Task GetRequiredFiles_uses_the_legacy_value_when_DirectoryId_is_empty_C2_E7()
    {
        await RawFile("file-1", directoryId: "", legacy: "dir-L");

        GetFileParent("file-1").Should().Be("dir-L");
    }

    [Fact]
    public async Task GetRequiredFiles_uses_the_legacy_value_when_DirectoryId_is_whitespace_C13()
    {
        await RawFile("file-1", directoryId: "   ", legacy: "dir-L");

        GetFileParent("file-1").Should().Be("dir-L");
    }

    [Fact]
    public async Task GetRequiredFiles_returns_null_for_a_root_file_C3_E4()
    {
        await _db.GetCollection<File>("Files").InsertOneAsync(NewFile("file-1", ""));

        GetFileParent("file-1").Should().BeNull();
    }

    [Fact]
    public async Task GetRequiredFiles_returns_null_when_both_values_are_blank_C3_E5()
    {
        await RawFile("file-1", directoryId: "   ", legacy: "");

        GetFileParent("file-1").Should().BeNull();
    }

    [Fact]
    public async Task GetRequiredFiles_returns_null_when_neither_element_exists_C4_E6()
    {
        await RawFile("file-1", directoryId: null, legacy: null, directoryIdMissing: true, legacyMissing: true);

        var read = () => GetFileParent("file-1");

        read.Should().NotThrow().Which.Should().BeNull();
    }

    [Fact]
    public async Task GetRequiredFiles_with_a_version_returns_the_same_parent_H11()
    {
        await _db.GetCollection<File>("Files").InsertOneAsync(NewFile("file-1", "dir-A"));

        var (_, files) = _repository.GetRequiredFiles(["file-1"], 1);

        files.Should().ContainSingle().Which.ParentDirectoryID.Should().Be("dir-A");
    }

    [Fact]
    public async Task GetRequiredFiles_reads_the_callers_tenant_database_only_C9()
    {
        await _db.GetCollection<File>("Files").InsertOneAsync(NewFile("file-1", "dir-own"));
        await _otherDb.GetCollection<File>("Files").InsertOneAsync(NewFile("file-1", "dir-other"));
        await _otherDb.GetCollection<File>("Files").InsertOneAsync(NewFile("file-2", "dir-other"));

        var (_, files) = _repository.GetRequiredFiles(["file-1", "file-2"], null);

        // file-1 comes from the caller's own database; file-2 exists only in the other tenant's and is not returned.
        files.Should().ContainSingle().Which.ParentDirectoryID.Should().Be("dir-own");
    }

    [Fact]
    public async Task Reading_a_legacy_document_leaves_it_unchanged_C8()
    {
        var stored = await RawFile("file-1", directoryId: null, legacy: "dir-L", directoryIdMissing: true);

        GetFileParent("file-1").Should().Be("dir-L");
        (await FilesInfo()).Single().ParentDirectoryID.Should().Be("dir-L");

        // Same elements, values and order: nothing was written back or migrated.
        (await ReadRaw("file-1")).ToBson().Should().Equal(stored.ToBson());
    }

    // get-files-info (FileManagementService.GetFilesInfoAsync over FileRepository.GetFilesInfoAsync)

    [Fact]
    public async Task GetFilesInfo_returns_the_stored_directory_of_a_new_upload_H3()
    {
        await _db.GetCollection<File>("Files").InsertOneAsync(NewFile("file-1", "dir-A"));

        var items = await FilesInfo(name: "file-1.txt");

        items.Should().ContainSingle().Which.ParentDirectoryID.Should().Be("dir-A");
    }

    [Fact]
    public async Task GetFilesInfo_resolves_every_stored_shape_by_the_same_rule_H7_C1_C2_C3_C4_C13()
    {
        var t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await RawFile("legacy-only", directoryId: null, legacy: "dir-L", directoryIdMissing: true, created: t.AddMinutes(1));
        await RawFile("moved", directoryId: "dir-B", legacy: "dir-L", created: t.AddMinutes(2));
        await RawFile("empty-new", directoryId: "", legacy: "dir-L", created: t.AddMinutes(3));
        await RawFile("blank-new", directoryId: "   ", legacy: "dir-L", created: t.AddMinutes(4));
        await RawFile("root", directoryId: "", legacy: null, legacyMissing: true, created: t.AddMinutes(5));
        await RawFile("neither", directoryId: null, legacy: null, directoryIdMissing: true, legacyMissing: true, created: t.AddMinutes(6));

        var items = (await FilesInfo()).ToDictionary(i => i.ItemId, i => i.ParentDirectoryID);

        items.Should().Equal(new Dictionary<string, string?>
        {
            ["legacy-only"] = "dir-L",
            ["moved"] = "dir-B",
            ["empty-new"] = "dir-L",
            ["blank-new"] = "dir-L",
            ["root"] = null,
            ["neither"] = null,
        });
    }

    [Fact]
    public async Task GetFilesInfo_paging_keeps_items_order_and_total_count_C12()
    {
        var t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (var i = 1; i <= 3; i++)
            await _db.GetCollection<File>("Files").InsertOneAsync(NewFile($"file-{i}", $"dir-{i}", t.AddMinutes(i)));

        var first = await _management.GetFilesInfoAsync(new GetFilesInfoRequest { Page = 0, PageSize = 2 });
        var second = await _management.GetFilesInfoAsync(new GetFilesInfoRequest { Page = 1, PageSize = 2 });

        first.TotalCount.Should().Be(3);
        second.TotalCount.Should().Be(3);
        // Default sort is CreatedDate descending, unchanged.
        first.Data!.Select(f => f.ItemId).Should().Equal("file-3", "file-2");
        second.Data!.Select(f => f.ItemId).Should().Equal("file-1");
        first.Data!.Select(f => f.ParentDirectoryID).Should().Equal("dir-3", "dir-2");
        second.Data!.Select(f => f.ParentDirectoryID).Should().Equal("dir-1");
    }

    // Write paths (FileService) followed by the read model, on the same database

    [Fact]
    public async Task After_a_move_get_file_and_get_files_info_return_the_target_H4_H5()
    {
        await Directory("dir-A");
        await Directory("dir-B");
        await _db.GetCollection<File>("Files").InsertOneAsync(NewFile("file-1", "dir-A"));

        (await _files.MoveFileAsync("file-1", "dir-B")).Status.Should().Be(FileOperationStatus.Succeeded);

        GetFileParent("file-1").Should().Be("dir-B");
        (await FilesInfo()).Single().ParentDirectoryID.Should().Be("dir-B");
    }

    [Fact]
    public async Task After_moving_a_legacy_file_its_new_directory_wins_over_the_legacy_value_H4_C1()
    {
        await Directory("dir-A");
        await Directory("dir-B");
        await RawFile("file-1", directoryId: "dir-A", legacy: "dir-L");

        (await _files.MoveFileAsync("file-1", "dir-B")).Status.Should().Be(FileOperationStatus.Succeeded);

        GetFileParent("file-1").Should().Be("dir-B");
        (await FilesInfo()).Single().ParentDirectoryID.Should().Be("dir-B");
    }

    [Fact]
    public async Task A_copy_reports_its_target_and_the_source_keeps_its_own_directory_H6()
    {
        await Directory("dir-A");
        await Directory("dir-C");
        await _db.GetCollection<File>("Files").InsertOneAsync(NewFile("file-1", "dir-A"));

        var copy = await _files.CopyFileAsync("file-1", "dir-C");

        copy.Status.Should().Be(FileOperationStatus.Succeeded);
        GetFileParent(copy.NewFileId!).Should().Be("dir-C");
        GetFileParent("file-1").Should().Be("dir-A");
    }
}
