using Blocks.Genesis;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Tests.Infrastructure;
using DomainService.Configuration;
using DomainService.Storage;
using FluentAssertions;
using FluentValidation;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver;
using Moq;
using Storage.DomainService.Dtos;
using Storage.DomainService.Entities;
using Storage.DomainService.Services;
using Storage.DomainService.Storage;
using File = Blocks.Genesis.Entities.Data.File;

namespace Storage.DomainService.Tests;

/// <summary>
/// get-files-info lists only the files the caller may view, counts only those, and never returns the stored URL.
/// Runs the real resolver and repositories against an ephemeral MongoDB, so the listing is held to the same
/// decision as get-file.
/// </summary>
[Collection("Mongo")]
public sealed class FilesInfoAccessTests : IDisposable
{
    private const string Caller = "caller";
    private static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly IMongoDatabase _db;
    private readonly ObjectAccessResolver _resolver;
    private readonly FileManagementService _management;

    public FilesInfoAccessTests(MongoFixture fixture)
    {
        _db = fixture.CreateDatabase();

        var provider = new Mock<IDbContextProvider>();
        provider.Setup(p => p.GetCollection<File>(It.IsAny<string>())).Returns((string n) => _db.GetCollection<File>(n));
        provider.Setup(p => p.GetCollection<ObjectAccessPolicy>(It.IsAny<string>())).Returns((string n) => _db.GetCollection<ObjectAccessPolicy>(n));

        var access = new ObjectAccessRepository(provider.Object);
        _resolver = new ObjectAccessResolver(access);
        _management = new FileManagementService(
            new FileRepository(provider.Object),
            Mock.Of<IStorageServiceFactory>(),
            Mock.Of<IFileVersionRepository>(),
            Mock.Of<IStorageConfigurationProvider>(),
            Mock.Of<IFileDirectoryRepository>(),
            Mock.Of<IValidator<GetPreSignedUrlForUploadRequest>>(),
            Mock.Of<IValidator<LocalStorageUploadRequest>>(),
            Mock.Of<IValidator<UpdateFileRequest>>(),
            Mock.Of<IMessageClient>(),
            _resolver,
            access,
            Mock.Of<IUploadKeyRouter>(),
            Mock.Of<IUploadVerificationService>(),
            NullLogger<FileManagementService>.Instance,
            Mock.Of<IObjectItemWriter>());

        BlocksTestContext.Set(userId: Caller, organizationId: "org-1", tenantId: "tenant-1", roles: ["clouduser"]);
    }

    public void Dispose()
    {
        BlocksTestContext.Clear();
        GC.SuppressFinalize(this);
    }

    private static File NewFile(string id, int minute = 0, string createdBy = "owner", ObjectAccessLevel? level = null,
        string organizationId = "org-1", bool inherits = true, params string[] ancestors) => new()
        {
            ItemId = id,
            TenantId = "tenant-1",
            OrganizationId = organizationId,
            Name = $"{id}.txt",
            SystemName = $"{id}.txt",
            Url = $"https://blobs.example/tenant-1/Private/{id}/v1/{id}.txt?sp=w&sig=secret",
            AccessModifier = AccessModifier.Private,
            ObjectAccessLevel = level,
            InheritsParentAccess = inherits,
            AncestorIds = ancestors.ToList(),
            DirectoryId = ancestors.LastOrDefault() ?? string.Empty,
            Type = StructureType.File,
            CreatedBy = createdBy,
            CreatedDate = Start.AddMinutes(minute),
        };

    private Task Store(params File[] files) => _db.GetCollection<File>("Files").InsertManyAsync(files);

    private Task Policy(string resourceId, ObjectEffect effect, string userId = Caller) =>
        _db.GetCollection<ObjectAccessPolicy>("ObjectAccessPolicies").InsertOneAsync(new ObjectAccessPolicy
        {
            ItemId = Guid.NewGuid().ToString(),
            TenantId = "tenant-1",
            ResourceId = resourceId,
            PrincipalType = ObjectPrincipalType.User,
            PrincipalId = userId,
            Permission = ObjectPermission.View,
            Effect = effect,
        });

    private async Task<(List<GetFile> Files, long Total)> List(int page = 0, int pageSize = 50, string? name = null)
    {
        var response = await _management.GetFilesInfoAsync(new GetFilesInfoRequest
        {
            Page = page,
            PageSize = pageSize,
            Filter = name is null ? null : new GetFilesInfoFilter { Name = name },
        });
        return (response.Data!.ToList(), response.TotalCount);
    }

    [Fact]
    public async Task A_creator_only_file_is_not_listed_to_another_user_even_by_name()
    {
        await Store(NewFile("secret", level: ObjectAccessLevel.Creator));

        var (files, total) = await List(name: "secret.txt");

        files.Should().BeEmpty();
        total.Should().Be(0);
    }

    [Fact]
    public async Task The_listing_gives_the_same_answer_as_get_file_for_every_rule()
    {
        File[] stored =
        [
            NewFile("open"),
            NewFile("mine", createdBy: Caller, level: ObjectAccessLevel.Creator),
            NewFile("creator-only", level: ObjectAccessLevel.Creator),
            NewFile("shared", level: ObjectAccessLevel.Creator),
            NewFile("same-org", level: ObjectAccessLevel.Organization),
            NewFile("other-org", level: ObjectAccessLevel.Organization, organizationId: "org-2"),
            NewFile("denied"),
            NewFile("shared-with-someone-else"),
            // Inherits, with no entries of its own: only the directory's entry can refuse it.
            NewFile("in-denied-dir", ancestors: ["root-dir", "denied-dir"]),
            NewFile("not-inheriting", inherits: false, ancestors: ["denied-dir"]),
        ];
        await Store(stored);
        await Policy("shared", ObjectEffect.Allow);
        await Policy("denied", ObjectEffect.Deny);
        await Policy("shared-with-someone-else", ObjectEffect.Allow, userId: "someone-else");
        await Policy("denied-dir", ObjectEffect.Deny);

        var (files, total) = await List();

        files.Select(f => f.ItemId).Should().BeEquivalentTo("open", "mine", "shared", "same-org", "not-inheriting");
        total.Should().Be(5);

        foreach (var file in stored)
        {
            var allowed = await _resolver.ResolveAsync(new ObjectResourceDescriptor
            {
                ResourceId = file.ItemId,
                AncestorIds = file.AncestorIds,
                InheritsParentAccess = file.InheritsParentAccess,
                CreatedBy = file.CreatedBy,
                OrganizationId = file.OrganizationId,
                ObjectAccessLevel = file.ObjectAccessLevel,
            }, ObjectPermission.View);
            files.Any(f => f.ItemId == file.ItemId).Should().Be(allowed, file.ItemId);
        }
    }

    [Fact]
    public async Task Pages_are_full_and_the_total_leaves_out_hidden_files()
    {
        // Newest first: every second file is hidden.
        await Store(Enumerable.Range(1, 10)
            .Select(i => NewFile($"f{i:00}", minute: i, level: i % 2 == 0 ? ObjectAccessLevel.Creator : null)).ToArray());

        var first = await List(page: 0, pageSize: 2);
        var second = await List(page: 1, pageSize: 2);
        var third = await List(page: 2, pageSize: 2);
        var beyond = await List(page: 3, pageSize: 2);

        first.Files.Select(f => f.ItemId).Should().Equal("f09", "f07");
        second.Files.Select(f => f.ItemId).Should().Equal("f05", "f03");
        third.Files.Select(f => f.ItemId).Should().Equal("f01");
        beyond.Files.Should().BeEmpty();
        new[] { first.Total, second.Total, third.Total, beyond.Total }.Should().AllBeEquivalentTo(5L);
    }

    [Fact]
    public async Task Files_beyond_one_access_check_batch_are_still_checked_and_counted()
    {
        await Store(Enumerable.Range(1, 2100)
            .Select(i => NewFile($"f{i:0000}", minute: i, level: i <= 50 ? ObjectAccessLevel.Creator : null)).ToArray());

        var (files, total) = await List(page: 1, pageSize: 2000);

        total.Should().Be(2050);
        files.Should().HaveCount(50);
        files[^1].ItemId.Should().Be("f0051");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_stored_url_is_never_returned(bool impersonated)
    {
        await Store(NewFile("open"), NewFile("mine", createdBy: Caller));
        if (impersonated) Impersonate();

        var (files, _) = await List();

        files.Should().HaveCount(2).And.OnlyContain(f => f.Url == string.Empty);
    }

    [Fact]
    public async Task An_impersonated_session_still_lists_every_file()
    {
        await Store(NewFile("open"), NewFile("creator-only", level: ObjectAccessLevel.Creator));
        Impersonate();

        var (files, total) = await List();

        files.Should().HaveCount(2);
        total.Should().Be(2);
    }

    private static void Impersonate() => BlocksContext.SetContext(BlocksContext.Create(
        tenantId: "tenant-1", roles: ["clouduser"], userId: "caller", isAuthenticated: true, requestUri: "/files",
        organizationId: "org-1", expireOn: DateTime.UtcNow.AddHours(1), email: "user@example.com", permissions: [],
        userName: "user", phoneNumber: "", displayName: "User", oauthToken: "", originalTenantId: "root", impersonated: true));
}
