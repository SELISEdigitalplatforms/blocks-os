using Blocks.Genesis;
using DomainService.Configuration;
using DomainService.Storage;
using FluentAssertions;
using FluentValidation;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using Moq;
using Storage.DomainService.Dtos;
using Storage.DomainService.Entities;
using Storage.DomainService.Services;
using Storage.DomainService.Storage;
using Storage.DomainService.Utilities;
using DataGateway.DomainService.Tests.Infrastructure;
using Blocks.Genesis.Entities.Data;
using File = Blocks.Genesis.Entities.Data.File;

namespace Storage.DomainService.Tests;

/// <summary>
/// blocks-os-net-react#315 (story #310): get-files answers every distinct requested id with exactly one entry, in
/// request order, instead of failing the whole request on the first missing or forbidden id. get-file stays as it was.
/// Repositories, the access resolver and the provider are mocked; <see cref="FileParentDirectoryTests"/> keeps its
/// own get-files test (H13).
/// </summary>
public sealed class FileManagementServiceGetFilesTests : IDisposable
{
    private const string Tenant = "tenant-1";

    private readonly Mock<IFileRepository> _fileRepository = new();
    private readonly Mock<IStorageServiceFactory> _storageServiceFactory = new();
    private readonly Mock<IStorageConfigurationProvider> _configurationProvider = new();
    private readonly Mock<IObjectAccessResolver> _accessResolver = new();
    private readonly Mock<IObjectAccessRepository> _accessRepository = new();
    private readonly Mock<IStorageService> _storageService = new();
    private readonly Mock<ILogger<FileManagementService>> _logger = new();

    /// <summary>Ids <c>GetFileByItemIdAsync</c> finds in the current project.</summary>
    private readonly HashSet<string> _existing = new(StringComparer.Ordinal);
    private readonly HashSet<string> _forbidden = new(StringComparer.Ordinal);
    /// <summary>What <c>GetRequiredFiles</c> returns per id: the latest-version aggregate and the projected file, either may be missing.</summary>
    private readonly Dictionary<string, (Func<BsonDocument>? Aggregate, Func<FileResponse>? Response)> _stored = new(StringComparer.Ordinal);
    /// <summary>Per-id provider behaviour; ids without an entry get a signed URL.</summary>
    private readonly Dictionary<string, Func<Task<SignedDownloadUrl?>>> _provider = new(StringComparer.Ordinal);

    private readonly List<List<string>> _requiredFilesCalls = [];
    private readonly List<ObjectAuditLog> _audits = [];
    private readonly List<(LogLevel Level, EventId EventId, string Message, Exception? Exception)> _logs = [];

    public FileManagementServiceGetFilesTests()
    {
        BlocksTestContext.Set(userId: "user-1", tenantId: Tenant);

        _fileRepository
            .Setup(r => r.GetFileByItemIdAsync(It.IsAny<string>()))
            .ReturnsAsync((string id) => _existing.Contains(id) ? new File { ItemId = id, Name = id + ".txt", CreatedBy = "owner-1" } : null!);
        _fileRepository
            .Setup(r => r.GetRequiredFiles(It.IsAny<IEnumerable<string>>(), It.IsAny<long?>()))
            .Returns((IEnumerable<string> ids, long? _) =>
            {
                var requested = ids.ToList();
                _requiredFilesCalls.Add(requested);
                // Reversed on purpose: the repository's order is not the request order.
                var hits = requested.Where(_stored.ContainsKey).Reverse().Select(id => _stored[id]).ToList();
                IEnumerable<BsonDocument> aggregates = hits.Where(h => h.Aggregate is not null).Select(h => h.Aggregate!()).ToList();
                var responses = hits.Where(h => h.Response is not null).Select(h => h.Response!()).ToArray();
                return (aggregates, responses);
            });
        _accessResolver
            .Setup(r => r.ResolveAsync(It.IsAny<ObjectResourceDescriptor>(), It.IsAny<ObjectPermission>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ObjectResourceDescriptor resource, ObjectPermission _, CancellationToken _) => !_forbidden.Contains(resource.ResourceId));
        _accessRepository
            .Setup(r => r.WriteAuditAsync(It.IsAny<ObjectAuditLog>(), It.IsAny<CancellationToken>()))
            .Callback((ObjectAuditLog entry, CancellationToken _) => _audits.Add(entry))
            .Returns(Task.CompletedTask);
        _configurationProvider
            .Setup(r => r.GetByNameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorageConfiguration { Name = "Default", StorageStrategy = "Azure" });
        _storageServiceFactory.Setup(f => f.GetStorageService(It.IsAny<StorageConfiguration>())).Returns(_storageService.Object);
        _storageService
            .Setup(s => s.GetDownloadUrlAsync(It.IsAny<DownloadUrlRequest>()))
            .Returns((DownloadUrlRequest request) =>
            {
                var id = request.ItemId ?? string.Empty;
                return _provider.TryGetValue(id, out var behaviour)
                    ? behaviour()
                    : Task.FromResult<SignedDownloadUrl?>(new SignedDownloadUrl { Url = SignedUrl(id), ExpiresAtUtc = Expiry });
            });

        _logger.Setup(l => l.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        _logger.Setup(l => l.Log(It.IsAny<LogLevel>(), It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()))
            .Callback(new InvocationAction(i =>
            {
                var formatter = i.Arguments[4];
                var message = (string)formatter.GetType().GetMethod("Invoke")!.Invoke(formatter, [i.Arguments[2], i.Arguments[3]])!;
                _logs.Add(((LogLevel)i.Arguments[0], (EventId)i.Arguments[1], message, (Exception?)i.Arguments[3]));
            }));
    }

    public void Dispose() => BlocksTestContext.Clear();

    private static readonly DateTime Expiry = new(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static string SignedUrl(string id) => $"https://provider/{id}?sig=1";

    private static string StorageKey(string id) => $"Private/{id}/version-{id}/secret-name-{id}.txt";

    private FileManagementService CreateSut() => new(
        _fileRepository.Object,
        _storageServiceFactory.Object,
        Mock.Of<IFileVersionRepository>(),
        _configurationProvider.Object,
        Mock.Of<IFileDirectoryRepository>(),
        Mock.Of<IValidator<GetPreSignedUrlForUploadRequest>>(),
        Mock.Of<IValidator<LocalStorageUploadRequest>>(),
        Mock.Of<IValidator<UpdateFileRequest>>(),
        Mock.Of<IMessageClient>(),
        _accessResolver.Object,
        _accessRepository.Object,
        Mock.Of<IUploadKeyRouter>(),
        Mock.Of<IUploadVerificationService>(),
        _logger.Object,
        Mock.Of<IObjectItemWriter>());

    /// <summary>A file that exists in the project, with a version row and a projected response unless told otherwise.</summary>
    private void Given(string id, string? status = null, bool forbidden = false, bool versionRow = true, bool projected = true)
    {
        _existing.Add(id);
        if (forbidden) _forbidden.Add(id);
        _stored[id] = (
            versionRow
                ? () => new BsonDocument
                {
                    { "_id", id },
                    { "VersionId", "version-" + id },
                    { "MaxVersion", 3L },
                    { "StorageKey", StorageKey(id) },
                    { "SizeInBytes", 42L },
                    { "FileVerificationStatus", status is null ? BsonNull.Value : new BsonString(status) },
                }
                : null,
            projected
                ? () => new FileResponse
                {
                    ItemId = id,
                    Name = "secret-name-" + id + ".txt",
                    ParentDirectoryID = "dir-" + id,
                    Tags = ["tag-" + id],
                    MetaData = new Dictionary<string, FileMetaDataResponse> { ["k"] = new() { Type = "string", Value = id } },
                }
                : null);
    }

    private Task<List<FileResponse>?> GetFiles(params string[] ids) =>
        CreateSut().GetMultipleUrlsForDownloadFilesAsync(new GetFilesRequest { FileIds = ids });

    private static void ShouldBeUrlEntry(FileResponse entry, string id)
    {
        entry.ItemId.Should().Be(id);
        entry.IsSuccess.Should().BeTrue();
        entry.Url.Should().Be(SignedUrl(id));
        entry.Errors.Should().BeNullOrEmpty();
    }

    private static void ShouldBeError(FileResponse entry, string? id, string key, string value)
    {
        entry.ItemId.Should().Be(id);
        entry.IsSuccess.Should().BeFalse();
        entry.Errors.Should().Equal(new Dictionary<string, string> { [key] = value });
        entry.Url.Should().BeNull();
        entry.DownloadUrlExpiresAtUtc.Should().BeNull();
        entry.Name.Should().BeNull();
        entry.MetaData.Should().BeNull();
        entry.Tags.Should().BeNull();
        entry.ParentDirectoryID.Should().BeNull();
        entry.VerificationStatus.Should().BeNull();
        entry.SizeInBytes.Should().Be(0);
    }

    private void VerifyProviderCalledFor(params string[] ids)
    {
        _storageService.Verify(s => s.GetDownloadUrlAsync(It.IsAny<DownloadUrlRequest>()), Times.Exactly(ids.Length));
        foreach (var id in ids)
            _storageService.Verify(s => s.GetDownloadUrlAsync(It.Is<DownloadUrlRequest>(r => r.ItemId == id)), Times.Once);
    }

    private void VerifyGetRequiredFilesNeverCalled() =>
        _fileRepository.Verify(r => r.GetRequiredFiles(It.IsAny<IEnumerable<string>>(), It.IsAny<long?>()), Times.Never);

    // Happy path

    [Fact]
    public async Task MixedBatch_ThreeValidOneMissing_FourEntriesInRequestOrder_H1_H9_H10()
    {
        Given("f-a"); Given("f-b"); Given("f-c");

        var result = await GetFiles("f-a", "f-b", "f-gone", "f-c");

        result.Should().HaveCount(4);
        result!.Select(e => e.ItemId).Should().Equal("f-a", "f-b", "f-gone", "f-c");
        ShouldBeUrlEntry(result[0], "f-a");
        ShouldBeUrlEntry(result[1], "f-b");
        ShouldBeError(result[2], "f-gone", "file", "not_found");
        ShouldBeUrlEntry(result[3], "f-c");
    }

    [Fact]
    public async Task AllValid_SameFieldsAsToday_InRequestOrder_H2()
    {
        Given("f-a"); Given("f-b"); Given("f-c", status: "Verified");

        var result = await GetFiles("f-c", "f-a", "f-b");

        result!.Select(e => e.ItemId).Should().Equal("f-c", "f-a", "f-b");
        foreach (var entry in result!)
        {
            var id = entry.ItemId;
            ShouldBeUrlEntry(entry, id);
            entry.DownloadUrlExpiresAtUtc.Should().Be(Expiry);
            entry.ParentDirectoryID.Should().Be("dir-" + id);
            entry.SizeInBytes.Should().Be(42);
            entry.Name.Should().Be("secret-name-" + id + ".txt");
            entry.Tags.Should().Equal("tag-" + id);
            entry.MetaData.Should().ContainKey("k").WhoseValue.Value.Should().Be(id);
        }
        result![0].VerificationStatus.Should().Be(FileVerificationStatus.Verified);
        result[1].VerificationStatus.Should().BeNull();
        _storageService.Verify(s => s.GetDownloadUrlAsync(It.Is<DownloadUrlRequest>(r =>
            r.ItemId == "f-a" && r.FileName == StorageKey("f-a") && r.FileVersion == 3 && r.ProjectKey == Tenant)), Times.Once);
    }

    [Theory]
    [InlineData("Quarantined", FileVerificationStatus.Quarantined)]
    [InlineData("Rejected", FileVerificationStatus.Rejected)]
    public async Task AllowedQuarantinedOrRejected_MetadataEmptyUrlSuccess_NoProviderCall_H3(string status, FileVerificationStatus expected)
    {
        Given("f-q", status: status); Given("f-a");

        var result = await GetFiles("f-q", "f-gone", "f-a");

        result.Should().HaveCount(3);
        var quarantined = result![0];
        quarantined.ItemId.Should().Be("f-q");
        quarantined.IsSuccess.Should().BeTrue();
        quarantined.Url.Should().BeEmpty();
        quarantined.VerificationStatus.Should().Be(expected);
        quarantined.Name.Should().Be("secret-name-f-q.txt");
        quarantined.SizeInBytes.Should().Be(42);
        ShouldBeError(result[1], "f-gone", "file", "not_found");
        ShouldBeUrlEntry(result[2], "f-a");
        VerifyProviderCalledFor("f-a");
    }

    [Fact]
    public async Task DuplicateIds_OneEntryAtFirstPosition_OneAuthorizationAndAuditEach_H4_C11()
    {
        Given("f-a"); Given("f-b");

        var result = await GetFiles("f-a", "f-b", "f-a", "f-gone", "f-b", "f-gone");

        result!.Select(e => e.ItemId).Should().Equal("f-a", "f-b", "f-gone");
        _fileRepository.Verify(r => r.GetFileByItemIdAsync("f-a"), Times.Once);
        _fileRepository.Verify(r => r.GetFileByItemIdAsync("f-b"), Times.Once);
        _fileRepository.Verify(r => r.GetFileByItemIdAsync("f-gone"), Times.Once);
        _accessResolver.Verify(r => r.ResolveAsync(It.IsAny<ObjectResourceDescriptor>(), It.IsAny<ObjectPermission>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        _audits.Select(a => a.ResourceId).Should().Equal("f-a", "f-b");
        _requiredFilesCalls.Should().ContainSingle().Which.Should().Equal("f-a", "f-b");
        VerifyProviderCalledFor("f-a", "f-b");
    }

    [Fact]
    public async Task Forbidden_ErrorEntryWithoutUrlOrMetadata_OthersGetUrls_ProviderNotCalledForIt_H5_C1()
    {
        Given("f-x", forbidden: true); Given("f-a");

        var result = await GetFiles("f-x", "f-a");

        result.Should().HaveCount(2);
        ShouldBeError(result![0], "f-x", "access", "forbidden");
        ShouldBeUrlEntry(result[1], "f-a");
        _requiredFilesCalls.Should().ContainSingle().Which.Should().Equal("f-a");
        VerifyProviderCalledFor("f-a");
        _audits.Select(a => (a.ResourceId, a.Granted)).Should().Equal(("f-x", false), ("f-a", true));
    }

    [Theory]
    [InlineData("Quarantined")]
    [InlineData("Rejected")]
    public async Task ForbiddenQuarantined_IsForbiddenWithoutMetadata_C2(string status)
    {
        Given("f-x", status: status, forbidden: true);

        var result = await GetFiles("f-x");

        ShouldBeError(result.Should().ContainSingle().Subject, "f-x", "access", "forbidden");
        VerifyGetRequiredFilesNeverCalled();
    }

    [Fact]
    public async Task ProviderThrowsForSecondOfFour_OthersGetUrls_UrlUnavailable_WarningLogged_H6_C7()
    {
        Given("f-a"); Given("f-err"); Given("f-b"); Given("f-c");
        _provider["f-err"] = () => throw new InvalidOperationException("signing failed for " + StorageKey("f-err") + " at " + SignedUrl("f-err"));

        var result = await GetFiles("f-a", "f-err", "f-b", "f-c");

        result!.Select(e => e.ItemId).Should().Equal("f-a", "f-err", "f-b", "f-c");
        ShouldBeUrlEntry(result![0], "f-a");
        ShouldBeError(result[1], "f-err", "url", "unavailable");
        ShouldBeUrlEntry(result[2], "f-b");
        ShouldBeUrlEntry(result[3], "f-c");

        var log = _logs.Should().ContainSingle().Subject;
        log.Level.Should().Be(LogLevel.Warning);
        log.EventId.Id.Should().Be(41804);
        log.EventId.Name.Should().Be("DownloadUrlUnavailable");
        log.Exception.Should().BeNull();
        log.Message.Should().Be($"Download URL unavailable for file f-err: {typeof(InvalidOperationException).FullName}, tenant {Tenant}");
        log.Message.Should().NotContain(StorageKey("f-err")).And.NotContain("https://").And.NotContain("secret-name").And.NotContain("signing failed");
    }

    [Fact]
    public async Task StorageServiceFactoryThrows_EveryReadableFileIsUrlUnavailable_QuarantinedUnaffected_A4()
    {
        Given("f-a"); Given("f-q", status: "Quarantined"); Given("f-b");
        _storageServiceFactory.Setup(f => f.GetStorageService(It.IsAny<StorageConfiguration>())).Throws(new NotSupportedException("unknown strategy"));

        var result = await GetFiles("f-a", "f-q", "f-b");

        ShouldBeError(result![0], "f-a", "url", "unavailable");
        result[1].IsSuccess.Should().BeTrue();
        result[1].Url.Should().BeEmpty();
        ShouldBeError(result[2], "f-b", "url", "unavailable");
        _logs.Should().HaveCount(2).And.OnlyContain(l => l.EventId.Id == 41804 && l.Message.Contains(typeof(NotSupportedException).FullName!));
    }

    public static TheoryData<string, SignedDownloadUrl?> NoUrlResults => new()
    {
        { "null result", null },
        { "null url", new SignedDownloadUrl { Url = null!, ExpiresAtUtc = Expiry } },
        { "empty url", new SignedDownloadUrl { Url = "", ExpiresAtUtc = Expiry } },
    };

    [Theory]
    [MemberData(nameof(NoUrlResults))]
    public async Task ProviderReturnsNoUrl_UrlUnavailable_C6_E9(string because, SignedDownloadUrl? providerResult)
    {
        Given("f-a"); Given("f-b");
        _provider["f-a"] = () => Task.FromResult(providerResult);

        var result = await GetFiles("f-a", "f-b");

        ShouldBeError(result![0], "f-a", "url", "unavailable");
        ShouldBeUrlEntry(result[1], "f-b");
        _logs.Should().ContainSingle(because).Which.Message.Should().Be($"Download URL unavailable for file f-a: no_url, tenant {Tenant}");
    }

    [Fact]
    public async Task UrlUnavailable_WithWarningsDisabled_StillAnErrorEntry_NothingLogged()
    {
        Given("f-a");
        _provider["f-a"] = () => throw new InvalidOperationException("provider down");
        _logger.Setup(l => l.IsEnabled(It.IsAny<LogLevel>())).Returns(false);

        var result = await GetFiles("f-a");

        ShouldBeError(result.Should().ContainSingle().Subject, "f-a", "url", "unavailable");
        _logs.Should().BeEmpty();
    }

    [Fact]
    public async Task AuditRows_EveryDistinctExistingIdOnce_IncludingAfterFailure_NoneForNotFound_H11()
    {
        Given("f-x", forbidden: true); Given("f-a"); Given("f-b");

        await GetFiles("f-gone", "f-x", "f-a", "  ", "f-b", "f-a");

        _audits.Select(a => (a.ResourceId, a.Granted)).Should().Equal(("f-x", false), ("f-a", true), ("f-b", true));
        _audits.Should().OnlyContain(a => a.Action == "Download" && a.Detail == "Download" && a.ResourceType == ObjectResourceType.File);
        _accessResolver.Verify(r => r.ResolveAsync(It.IsAny<ObjectResourceDescriptor>(), ObjectPermission.Download, It.IsAny<CancellationToken>()), Times.Exactly(3));
    }

    [Fact]
    public async Task UnknownOrOtherProjectId_NotFound_NoAudit_C3()
    {
        Given("f-a");

        var result = await GetFiles("other-project-id", "f-a");

        ShouldBeError(result![0], "other-project-id", "file", "not_found");
        ShouldBeUrlEntry(result[1], "f-a");
        _audits.Select(a => a.ResourceId).Should().Equal("f-a");
        VerifyProviderCalledFor("f-a");
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("\t")]
    [InlineData(null)]
    public async Task BlankWhitespaceOrNullElement_NotFoundAsSent_NoRepositoryLookup_C4(string? blank)
    {
        Given("f-a"); Given("f-b");

        var result = await GetFiles("f-a", blank!, "f-b");

        result.Should().HaveCount(3);
        ShouldBeUrlEntry(result![0], "f-a");
        ShouldBeError(result[1], blank, "file", "not_found");
        ShouldBeUrlEntry(result[2], "f-b");
        _fileRepository.Verify(r => r.GetFileByItemIdAsync(It.Is<string>(id => string.IsNullOrWhiteSpace(id))), Times.Never);
        _requiredFilesCalls.Should().ContainSingle().Which.Should().Equal("f-a", "f-b");
    }

    [Fact]
    public async Task BlankIdsAreDistinctAsSent_E4()
    {
        Given("f-a"); Given("f-nv", versionRow: false);

        var result = await GetFiles("f-a", "  ", "f-a", "f-nv", "");

        result!.Select(e => e.ItemId).Should().Equal("f-a", "  ", "f-nv", "");
        ShouldBeUrlEntry(result![0], "f-a");
        ShouldBeError(result[1], "  ", "file", "not_found");
        ShouldBeError(result[2], "f-nv", "file", "not_found");
        ShouldBeError(result[3], "", "file", "not_found");
        _audits.Select(a => a.ResourceId).Should().Equal("f-a", "f-nv");
    }

    [Fact]
    public async Task FileWithoutVersionRowOrMissingFromResponses_NotFound_C5()
    {
        Given("f-a"); Given("f-nv", versionRow: false); Given("f-np", projected: false);

        var result = await GetFiles("f-nv", "f-a", "f-np");

        result.Should().HaveCount(3);
        ShouldBeError(result![0], "f-nv", "file", "not_found");
        ShouldBeUrlEntry(result[1], "f-a");
        ShouldBeError(result[2], "f-np", "file", "not_found");
        VerifyProviderCalledFor("f-a");
    }

    [Fact]
    public async Task NullFileIds_EmptyFileIdError_NoException_NoCalls_C8()
    {
        var result = await CreateSut().GetMultipleUrlsForDownloadFilesAsync(new GetFilesRequest { FileIds = null! });

        ShouldBeRequestLevelError(result, "empty_file_id", "file_id_should_not_be_empty");
        VerifyNoCalls();
    }

    [Fact]
    public async Task EmptyFileIds_EmptyFileIdError_NoCalls_C8()
    {
        var result = await GetFiles();

        ShouldBeRequestLevelError(result, "empty_file_id", "file_id_should_not_be_empty");
        VerifyNoCalls();
    }

    private void VerifyNoCalls()
    {
        _fileRepository.VerifyNoOtherCalls();
        _accessResolver.VerifyNoOtherCalls();
        _accessRepository.VerifyNoOtherCalls();
        _configurationProvider.VerifyNoOtherCalls();
        _storageServiceFactory.VerifyNoOtherCalls();
        _storageService.VerifyNoOtherCalls();
    }

    private static void ShouldBeRequestLevelError(List<FileResponse>? result, string key, string value)
    {
        var entry = result.Should().ContainSingle().Subject;
        entry.ItemId.Should().BeNull();
        entry.IsSuccess.Should().BeFalse();
        entry.Errors.Should().Equal(new Dictionary<string, string> { [key] = value });
    }

    [Fact]
    public async Task UnknownConfiguration_SingleConfigurationEntry_WithMixedBatch_C9_E7()
    {
        Given("f-a"); Given("f-x", forbidden: true);
        _configurationProvider
            .Setup(r => r.GetByNameAsync("Nope", It.IsAny<CancellationToken>()))
            .ReturnsAsync((StorageConfiguration)null!);

        var result = await CreateSut().GetMultipleUrlsForDownloadFilesAsync(
            new GetFilesRequest { FileIds = ["f-a", "f-gone", "f-x"], ConfigurationName = "Nope" });

        ShouldBeRequestLevelError(result, "configuration", "configuration_not_found");
        _audits.Select(a => (a.ResourceId, a.Granted)).Should().Equal(("f-a", true), ("f-x", false));
        VerifyGetRequiredFilesNeverCalled();
        _storageService.Verify(s => s.GetDownloadUrlAsync(It.IsAny<DownloadUrlRequest>()), Times.Never);
        _configurationProvider.Verify(r => r.GetByNameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AllInvalid_OneEntryPerIdInOrder_GetRequiredFilesNotCalled_C10_E8()
    {
        Given("f-x", forbidden: true);

        var result = await GetFiles("f-gone", "f-x", "  ");

        result.Should().HaveCount(3);
        ShouldBeError(result![0], "f-gone", "file", "not_found");
        ShouldBeError(result[1], "f-x", "access", "forbidden");
        ShouldBeError(result[2], "  ", "file", "not_found");
        VerifyGetRequiredFilesNeverCalled();
        _storageService.Verify(s => s.GetDownloadUrlAsync(It.IsAny<DownloadUrlRequest>()), Times.Never);
        _configurationProvider.Verify(r => r.GetByNameAsync("Default", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetRequiredFiles_CalledOnceWithOnlyAllowedDistinctIdsInRequestOrder_C12_P2()
    {
        Given("f-c"); Given("f-x", forbidden: true); Given("f-a"); Given("f-b");

        await GetFiles("f-c", "f-x", "f-a", "f-gone", "f-c", "f-b", "");

        _requiredFilesCalls.Should().ContainSingle().Which.Should().Equal("f-c", "f-a", "f-b");
        _fileRepository.Verify(r => r.GetRequiredFiles(It.IsAny<IEnumerable<string>>(), null), Times.Once);
    }

    [Fact]
    public async Task OneIdsFailure_DoesNotChangeOtherEntries_C13()
    {
        Given("f-a"); Given("f-b"); Given("f-x", forbidden: true); Given("f-err");
        _provider["f-err"] = () => throw new TimeoutException();

        var alone = await GetFiles("f-a", "f-b");
        var mixed = await GetFiles("f-a", "f-gone", "f-x", "f-err", "f-b");

        mixed!.Select(e => e.ItemId).Should().Equal("f-a", "f-gone", "f-x", "f-err", "f-b");
        mixed![0].Should().BeEquivalentTo(alone![0]);
        mixed[4].Should().BeEquivalentTo(alone[1]);
    }

    // get-file stays as it was (rule 12)

    [Fact]
    public async Task GetFile_Unchanged_MissingIsForbidden_NullUrlIsEmptySuccess_ExceptionPropagates_C14_E10()
    {
        Given("f-a"); Given("f-err");
        _provider["f-a"] = () => Task.FromResult<SignedDownloadUrl?>(null);
        _provider["f-err"] = () => throw new InvalidOperationException("provider down");
        var sut = CreateSut();

        var missing = await sut.GetUrlForDownloadFileAsync(new GetFileRequest { FileId = "f-gone" });
        var noUrl = await sut.GetUrlForDownloadFileAsync(new GetFileRequest { FileId = "f-a" });
        var failing = () => sut.GetUrlForDownloadFileAsync(new GetFileRequest { FileId = "f-err" });

        missing!.ItemId.Should().BeNull();
        missing.IsSuccess.Should().BeFalse();
        missing.Errors.Should().Equal(new Dictionary<string, string> { ["access"] = "forbidden" });
        noUrl!.ItemId.Should().Be("f-a");
        noUrl.Url.Should().BeEmpty();
        noUrl.IsSuccess.Should().BeTrue();
        await failing.Should().ThrowAsync<InvalidOperationException>();
        _logs.Should().BeEmpty();
    }

    [Fact]
    public async Task RepositoryOrAuditFailure_PropagatesAsToday_C16()
    {
        Given("f-a"); Given("f-b");
        _fileRepository.Setup(r => r.GetFileByItemIdAsync("f-b")).ThrowsAsync(new InvalidOperationException("Tenant database is not available."));

        var lookupFails = () => GetFiles("f-a", "f-b");
        await lookupFails.Should().ThrowAsync<InvalidOperationException>();

        _accessResolver
            .Setup(r => r.ResolveAsync(It.IsAny<ObjectResourceDescriptor>(), It.IsAny<ObjectPermission>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException());
        var resolverFails = () => GetFiles("f-a");
        await resolverFails.Should().ThrowAsync<TimeoutException>();

        _accessResolver
            .Setup(r => r.ResolveAsync(It.IsAny<ObjectResourceDescriptor>(), It.IsAny<ObjectPermission>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        _accessRepository
            .Setup(r => r.WriteAuditAsync(It.IsAny<ObjectAuditLog>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException());
        var auditFails = () => GetFiles("f-a");
        await auditFails.Should().ThrowAsync<TimeoutException>();

        _accessRepository
            .Setup(r => r.WriteAuditAsync(It.IsAny<ObjectAuditLog>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _configurationProvider
            .Setup(r => r.GetByNameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException());
        var configurationFails = () => GetFiles("f-a");
        await configurationFails.Should().ThrowAsync<TimeoutException>();

        _configurationProvider
            .Setup(r => r.GetByNameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorageConfiguration { Name = "Default", StorageStrategy = "Azure" });
        _fileRepository
            .Setup(r => r.GetRequiredFiles(It.IsAny<IEnumerable<string>>(), It.IsAny<long?>()))
            .Throws(new InvalidOperationException("Tenant database is not available."));
        var loadFails = () => GetFiles("f-a");
        await loadFails.Should().ThrowAsync<InvalidOperationException>();

        _storageService.Verify(s => s.GetDownloadUrlAsync(It.IsAny<DownloadUrlRequest>()), Times.Never);
    }
}
