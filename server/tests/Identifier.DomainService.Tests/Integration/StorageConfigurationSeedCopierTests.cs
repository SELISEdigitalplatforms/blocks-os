using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Blocks.Genesis.Entities.Data;
using DomainService.Configuration;
using Identifier.DomainService.Projects;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver;
using Moq;

namespace Identifier.DomainService.Tests.Integration
{
    /// <summary>
    /// New project: seed storage configurations copied as settings only, marked platform-managed, through the driver
    /// store (fake). No secret is read or written for the project. Seed docs in real Mongo.
    /// </summary>
    [Collection(MongoIntegrationCollection.Name)]
    public class StorageConfigurationSeedCopierTests
    {
        private const string ProjectTenant = "project-tenant";

        private readonly MongoIntegrationFixture _fixture;
        private readonly Mock<IStorageConfigurationStore> _store = new();
        private readonly List<(StorageSettings Settings, StorageSecretValues? Secrets, StorageConfigScope? Scope)> _created = new();

        public StorageConfigurationSeedCopierTests(MongoIntegrationFixture fixture)
        {
            _fixture = fixture;
            _store.Setup(s => s.CreateIfAbsentAsync(It.IsAny<StorageSettings>(), It.IsAny<StorageSecretValues?>(), It.IsAny<StorageConfigScope?>(), It.IsAny<CancellationToken>()))
                  .Callback<StorageSettings, StorageSecretValues?, StorageConfigScope?, CancellationToken>((s, v, c, _) => _created.Add((s, v, c)))
                  .ReturnsAsync((StorageSettings s, StorageSecretValues? _, StorageConfigScope? _, CancellationToken _) => new StorageCreateResult(true, s));
            SeedRows();
        }

        private StorageConfigurationSeedCopier Copier() => new(_store.Object, NullLogger<StorageConfigurationSeedCopier>.Instance);

        private IMongoDatabase EmptySeed() => _fixture.DbContextProvider.GetDatabase("", "seed-" + Guid.NewGuid().ToString("N"));

        private async Task<IMongoDatabase> SeedWithOldDocumentAsync()
        {
            var seed = EmptySeed();
            await seed.GetCollection<StorageConfiguration>(StorageConfigurationKeys.LegacyCollectionName)
                .InsertOneAsync(new StorageConfiguration { ItemId = "seed-item", Name = "Default", StorageStrategy = "Azure", ConnectionString = "seed-conn" });
            return seed;
        }

        private void SeedRows(params StorageSettings[] rows) =>
            _store.Setup(s => s.GetAllSettingsAsync(It.IsAny<StorageConfigScope?>(), It.IsAny<CancellationToken>()))
                  .ReturnsAsync(rows);

        private static StorageSettings SeedRow(string name) => new()
        {
            ItemId = "seed-row-" + name, Name = name, StorageStrategy = "Azure", MaxFileSizeInBytes = 1234,
            ConnectionStringSecretId = "root-secret-" + name, CreatedBy = "seed-admin",
        };

        [Fact]
        public async Task SeedRow_IsCopiedAsSettingsOnly_PlatformManaged_WithNoSecret()
        {
            SeedRows(SeedRow("Default"));

            await Copier().CopyAsync(EmptySeed(), _fixture.Database, ProjectTenant);

            var (settings, secrets, scope) = _created.Should().ContainSingle().Subject;
            settings.Name.Should().Be("Default");
            settings.IsPlatformManaged.Should().BeTrue();
            settings.StorageStrategy.Should().Be("Azure");
            settings.MaxFileSizeInBytes.Should().Be(1234);
            settings.ConnectionStringSecretId.Should().BeNull();
            settings.ItemId.Should().NotBe("seed-row-Default");
            settings.CreatedBy.Should().BeNull();
            secrets.Should().BeNull();
            scope!.SecretTenantId.Should().Be(ProjectTenant);
            _store.Verify(s => s.CopyAllAsync(It.IsAny<StorageConfigScope>(), It.IsAny<StorageConfigScope>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task SeedNotMigratedYet_OldDocumentIsCopiedAsSettingsOnly_WithoutItsPlaintext()
        {
            var seed = await SeedWithOldDocumentAsync();

            await Copier().CopyAsync(seed, _fixture.Database, ProjectTenant);

            var (settings, secrets, _) = _created.Should().ContainSingle().Subject;
            settings.Name.Should().Be("Default");
            settings.IsPlatformManaged.Should().BeTrue();
            settings.ItemId.Should().NotBe("seed-item");
            secrets.Should().BeNull();
        }

        [Fact]
        public async Task SeedRowExists_TheOldDocumentWithTheSameNameIsNotCopiedAgain()
        {
            var seed = await SeedWithOldDocumentAsync();
            SeedRows(SeedRow("Default"));

            await Copier().CopyAsync(seed, _fixture.Database, ProjectTenant);

            _created.Should().ContainSingle().Which.Settings.ItemId.Should().NotBe("seed-item");
        }

        [Fact]
        public async Task EverySeedRow_IsCopied()
        {
            SeedRows(SeedRow("Default"), SeedRow("Archive"));

            await Copier().CopyAsync(EmptySeed(), _fixture.Database, ProjectTenant);

            _created.Select(c => c.Settings.Name).Should().BeEquivalentTo("Default", "Archive");
            _created.Should().OnlyContain(c => c.Settings.IsPlatformManaged && c.Secrets == null);
        }

        [Fact]
        public void PlatformManagedCopy_ClearsEverySecretId()
        {
            var seed = SeedRow("Default");
            seed.SecretKeySecretId = "s";
            seed.AccessKeySecretId = "a";
            seed.PasswordSecretId = "p";
            seed.SftpSecretKeySecretId = "f";

            var copy = StorageConfigurationSeedCopier.PlatformManagedCopy(seed);

            StorageSecretFields.All.Should().OnlyContain(f => f.GetSecretId(copy) == null);
            copy.IsPlatformManaged.Should().BeTrue();
        }
    }
}
