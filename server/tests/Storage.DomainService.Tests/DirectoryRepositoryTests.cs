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

namespace Storage.DomainService.Tests;

[Collection("Mongo")]
public class DirectoryRepositoryTests
{
    private readonly IMongoDatabase _database;
    private readonly FileDirectoryRepository _repository;

    public DirectoryRepositoryTests(MongoFixture fixture)
    {
        _database = fixture.CreateDatabase();

        var provider = new Mock<IDbContextProvider>();
        provider.Setup(p => p.GetCollection<FileDirectory>(It.IsAny<string>()))
            .Returns((string name) => _database.GetCollection<FileDirectory>(name));

        _repository = new FileDirectoryRepository(provider.Object);
    }

    [Fact]
    public async Task GetDefaultDirectoryByModuleNameAsync_returns_seeded_directory_matched_by_description()
    {
        await AddDirectoryAsync("default-construct", description: "Default_Construct");
        await AddDirectoryAsync("iam-cloud", description: "IAM_Cloud");

        var result = await _repository.GetDefaultDirectoryByModuleNameAsync("Default_Construct");

        result.Should().NotBeNull();
        result!.ItemId.Should().Be("default-construct");
    }

    [Fact]
    public async Task GetDefaultDirectoryByModuleNameAsync_returns_directory_matched_by_module_name()
    {
        await AddDirectoryAsync("data-gateway", moduleName: "DataGateway");

        var result = await _repository.GetDefaultDirectoryByModuleNameAsync("DataGateway");

        result.Should().NotBeNull();
        result!.ItemId.Should().Be("data-gateway");
    }

    [Theory]
    [InlineData("OS_Cloud", "IAM_Cloud")]
    [InlineData("IAM_Cloud", "OS_Cloud")]
    public async Task GetDefaultDirectoryByModuleNameAsync_treats_os_and_iam_cloud_descriptions_as_equivalent(
        string moduleName,
        string description)
    {
        await AddDirectoryAsync("cloud-directory", description: description);

        var result = await _repository.GetDefaultDirectoryByModuleNameAsync(moduleName);

        result.Should().NotBeNull();
        result!.ItemId.Should().Be("cloud-directory");
    }

    private Task AddDirectoryAsync(string itemId, string? description = null, string? moduleName = null) =>
        _database.GetCollection<FileDirectory>("FileDirectories").InsertOneAsync(new FileDirectory
        {
            ItemId = itemId,
            Name = itemId,
            SystemName = itemId,
            Type = StructureType.Directory,
            TypeString = StructureType.Directory.ToString(),
            TenantId = "tenant-1",
            Description = description,
            ModuleName = moduleName,
            IsArchived = false,
            CreatedDate = DateTime.UtcNow,
        });
}
