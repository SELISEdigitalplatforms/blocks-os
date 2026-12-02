using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Blocks.Genesis;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Shared.Entities;
using FluentAssertions;
using Moq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Xunit;
using Localization.DomainService.Tests.Shared;

namespace Localization.DomainService.Tests.Repositories
{
    public class EnvironmentDataMigrationRepositoryTests
    {
        private readonly Mock<IDbContextProvider> _dbContextProvider;
        private readonly Mock<IMongoDatabase> _database;
        private readonly Mock<IMongoCollection<BlocksLanguageModule>> _moduleCollection;
        private readonly Mock<IMongoCollection<BlocksLanguageKey>> _keyCollection;
        private readonly Mock<IMongoCollection<MigrationTracker>> _trackerCollection;
        private readonly EnvironmentDataMigrationRepository _repo;

        public EnvironmentDataMigrationRepositoryTests()
        {
            _dbContextProvider = new Mock<IDbContextProvider>();
            _database = new Mock<IMongoDatabase>();
            _moduleCollection = new Mock<IMongoCollection<BlocksLanguageModule>>();
            _keyCollection = new Mock<IMongoCollection<BlocksLanguageKey>>();
            _trackerCollection = new Mock<IMongoCollection<MigrationTracker>>();

            _dbContextProvider.Setup(x => x.GetDatabase(It.IsAny<string>())).Returns(_database.Object);
            _dbContextProvider.Setup(x => x.GetDatabase()).Returns(_database.Object);
            _database.Setup(x => x.GetCollection<BlocksLanguageModule>(It.IsAny<string>(), null)).Returns(_moduleCollection.Object);
            _database.Setup(x => x.GetCollection<BlocksLanguageKey>(It.IsAny<string>(), null)).Returns(_keyCollection.Object);
            _database.Setup(x => x.GetCollection<MigrationTracker>(It.IsAny<string>(), null)).Returns(_trackerCollection.Object);

            _repo = new EnvironmentDataMigrationRepository(_dbContextProvider.Object);
        }

        #region GetAllModulesAsync

        [Fact]
        public async Task GetAllModulesAsync_ReturnsModules()
        {
            var modules = new List<BlocksLanguageModule>
            {
                new BlocksLanguageModule { ItemId = "m1", ModuleName = "mod1", Name = "Module1" },
                new BlocksLanguageModule { ItemId = "m2", ModuleName = "mod2", Name = "Module2" }
            };
            MockCursorHelper.SetupFindAsync(_moduleCollection, modules);

            var result = await _repo.GetAllModulesAsync("tenant1");

            result.Should().HaveCount(2);
            _dbContextProvider.Verify(x => x.GetDatabase("tenant1"), Times.Once);
        }

        [Fact]
        public async Task GetAllModulesAsync_ReturnsEmpty()
        {
            MockCursorHelper.SetupFindAsyncEmpty(_moduleCollection);

            var result = await _repo.GetAllModulesAsync("tenant1");

            result.Should().BeEmpty();
        }

        #endregion

        #region GetAllKeysAsync

        [Fact]
        public async Task GetAllKeysAsync_ReturnsKeys()
        {
            var keys = new List<BlocksLanguageKey>
            {
                new BlocksLanguageKey { ItemId = "k1", KeyName = "key1", ModuleId = "m1" }
            };
            MockCursorHelper.SetupFindAsync(_keyCollection, keys);

            var result = await _repo.GetAllKeysAsync("tenant1");

            result.Should().HaveCount(1);
        }

        [Fact]
        public async Task GetAllKeysAsync_ReturnsEmpty()
        {
            MockCursorHelper.SetupFindAsyncEmpty(_keyCollection);

            var result = await _repo.GetAllKeysAsync("tenant1");

            result.Should().BeEmpty();
        }

        #endregion

        #region GetExistingKeysByItemIdsAsync

        [Fact]
        public async Task GetExistingKeysByItemIdsAsync_EmptyList_ReturnsEmpty()
        {
            var result = await _repo.GetExistingKeysByItemIdsAsync(new List<string>(), "tenant1");

            result.Should().BeEmpty();
        }

        [Fact]
        public async Task GetExistingKeysByItemIdsAsync_WithIds_ReturnsMatchingKeys()
        {
            var keys = new List<BlocksLanguageKey>
            {
                new BlocksLanguageKey { ItemId = "k1", KeyName = "key1", ModuleId = "m1" }
            };
            MockCursorHelper.SetupFindAsync(_keyCollection, keys);

            var result = await _repo.GetExistingKeysByItemIdsAsync(new List<string> { "k1" }, "tenant1");

            result.Should().HaveCount(1);
        }

        #endregion

        #region GetExistingModulesByNamesAsync

        [Fact]
        public async Task GetExistingModulesByNamesAsync_EmptyList_ReturnsEmpty()
        {
            var result = await _repo.GetExistingModulesByNamesAsync(new List<string>(), "tenant1");

            result.Should().BeEmpty();
        }

        [Fact]
        public async Task GetExistingModulesByNamesAsync_WithNames_ReturnsMatchingModules()
        {
            var modules = new List<BlocksLanguageModule>
            {
                new BlocksLanguageModule { ItemId = "m1", ModuleName = "mod1", Name = "Module1" }
            };
            MockCursorHelper.SetupFindAsync(_moduleCollection, modules);

            var result = await _repo.GetExistingModulesByNamesAsync(new List<string> { "mod1" }, "tenant1");

            result.Should().HaveCount(1);
        }

        #endregion

        #region GetExistingKeysByModuleNameAndKeyNameAsync

        [Fact]
        public async Task GetExistingKeysByModuleNameAndKeyNameAsync_EmptyList_ReturnsEmpty()
        {
            var result = await _repo.GetExistingKeysByModuleNameAndKeyNameAsync(
                new List<(string, string)>(),
                new Dictionary<string, string>(),
                "tenant1");

            result.Should().BeEmpty();
        }

        [Fact]
        public async Task GetExistingKeysByModuleNameAndKeyNameAsync_WithPairs_ReturnsKeys()
        {
            var keys = new List<BlocksLanguageKey>
            {
                new BlocksLanguageKey { ItemId = "k1", KeyName = "key1", ModuleId = "m1" }
            };
            MockCursorHelper.SetupFindAsync(_keyCollection, keys);

            var pairs = new List<(string, string)> { ("mod1", "key1") };
            var moduleMap = new Dictionary<string, string> { { "mod1", "m1" } };

            var result = await _repo.GetExistingKeysByModuleNameAndKeyNameAsync(pairs, moduleMap, "tenant1");

            result.Should().HaveCount(1);
        }

        [Fact]
        public async Task GetExistingKeysByModuleNameAndKeyNameAsync_NoMatchingModules_ReturnsEmpty()
        {
            var pairs = new List<(string, string)> { ("mod1", "key1") };
            var moduleMap = new Dictionary<string, string>(); // empty - no matching modules

            var result = await _repo.GetExistingKeysByModuleNameAndKeyNameAsync(pairs, moduleMap, "tenant1");

            result.Should().BeEmpty();
        }

        #endregion

        #region UpdateMigrationTrackerAsync

        [Fact]
        public async Task UpdateMigrationTrackerAsync_CallsUpdateOneAsync()
        {
            TestBlocksContext.Set("tracker-owner");
            _trackerCollection.Setup(x => x.UpdateOneAsync(
                It.IsAny<FilterDefinition<MigrationTracker>>(),
                It.IsAny<UpdateDefinition<MigrationTracker>>(),
                It.IsAny<UpdateOptions>(),
                It.IsAny<CancellationToken>())).ReturnsAsync(Mock.Of<UpdateResult>());

            var status = new ServiceMigrationStatus { IsCompleted = true };
            try
            {
                await _repo.UpdateMigrationTrackerAsync("tracker1", status);
                _dbContextProvider.Verify(p => p.GetDatabase("tracker-owner"), Times.Once);
                _dbContextProvider.Verify(p => p.GetDatabase(), Times.Never);
            }
            finally { BlocksContext.ClearContext(); }

            _trackerCollection.Verify(x => x.UpdateOneAsync(
                It.IsAny<FilterDefinition<MigrationTracker>>(),
                It.IsAny<UpdateDefinition<MigrationTracker>>(),
                It.Is<UpdateOptions>(o => o.IsUpsert),
                It.IsAny<CancellationToken>()), Times.Once);
        }

        #endregion

        #region BulkUpsertModulesAsync

        [Fact]
        public async Task BulkUpsertModulesAsync_EmptyList_DoesNothing()
        {
            await _repo.BulkUpsertModulesAsync(new List<BlocksLanguageModule>(), "tenant1", true);

            _moduleCollection.Verify(x => x.BulkWriteAsync(
                It.IsAny<IEnumerable<WriteModel<BlocksLanguageModule>>>(),
                It.IsAny<BulkWriteOptions>(),
                It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task BulkUpsertModulesAsync_WithOverwrite_UsesReplaceOneModel()
        {
            _moduleCollection.Setup(x => x.BulkWriteAsync(
                It.IsAny<IEnumerable<WriteModel<BlocksLanguageModule>>>(),
                It.IsAny<BulkWriteOptions>(),
                It.IsAny<CancellationToken>())).ReturnsAsync((BulkWriteResult<BlocksLanguageModule>)null!);

            var modules = new List<BlocksLanguageModule>
            {
                new BlocksLanguageModule { ItemId = "m1", ModuleName = "mod1", Name = "Module1" }
            };

            await _repo.BulkUpsertModulesAsync(modules, "tenant1", true);

            _moduleCollection.Verify(x => x.BulkWriteAsync(
                It.IsAny<IEnumerable<WriteModel<BlocksLanguageModule>>>(),
                It.IsAny<BulkWriteOptions>(),
                It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task BulkUpsertModulesAsync_WithoutOverwrite_UsesUpdateOneModel()
        {
            _moduleCollection.Setup(x => x.BulkWriteAsync(
                It.IsAny<IEnumerable<WriteModel<BlocksLanguageModule>>>(),
                It.IsAny<BulkWriteOptions>(),
                It.IsAny<CancellationToken>())).ReturnsAsync((BulkWriteResult<BlocksLanguageModule>)null!);

            var modules = new List<BlocksLanguageModule>
            {
                new BlocksLanguageModule { ItemId = "m1", ModuleName = "mod1", Name = "Module1" }
            };

            await _repo.BulkUpsertModulesAsync(modules, "tenant1", false);

            _moduleCollection.Verify(x => x.BulkWriteAsync(
                It.IsAny<IEnumerable<WriteModel<BlocksLanguageModule>>>(),
                It.IsAny<BulkWriteOptions>(),
                It.IsAny<CancellationToken>()), Times.Once);
        }

        #endregion

        #region BulkUpsertModulesByNameAsync

        [Fact]
        public async Task BulkUpsertModulesByNameAsync_EmptyList_DoesNothing()
        {
            await _repo.BulkUpsertModulesByNameAsync(new List<BlocksLanguageModule>(), new List<BlocksLanguageModule>(), "tenant1", true);

            _moduleCollection.Verify(x => x.BulkWriteAsync(
                It.IsAny<IEnumerable<WriteModel<BlocksLanguageModule>>>(),
                It.IsAny<BulkWriteOptions>(),
                It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task BulkUpsertModulesByNameAsync_WithOverwrite_CallsBulkWrite()
        {
            _moduleCollection.Setup(x => x.BulkWriteAsync(
                It.IsAny<IEnumerable<WriteModel<BlocksLanguageModule>>>(),
                It.IsAny<BulkWriteOptions>(),
                It.IsAny<CancellationToken>())).ReturnsAsync((BulkWriteResult<BlocksLanguageModule>)null!);

            var modules = new List<BlocksLanguageModule>
            {
                new BlocksLanguageModule { ItemId = "m1", ModuleName = "mod1", Name = "Module1" }
            };

            await _repo.BulkUpsertModulesByNameAsync(modules, new List<BlocksLanguageModule>(), "tenant1", true);

            _moduleCollection.Verify(x => x.BulkWriteAsync(
                It.IsAny<IEnumerable<WriteModel<BlocksLanguageModule>>>(),
                It.IsAny<BulkWriteOptions>(),
                It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task BulkUpsertModulesByNameAsync_WithoutOverwrite_CallsBulkWrite()
        {
            _moduleCollection.Setup(x => x.BulkWriteAsync(
                It.IsAny<IEnumerable<WriteModel<BlocksLanguageModule>>>(),
                It.IsAny<BulkWriteOptions>(),
                It.IsAny<CancellationToken>())).ReturnsAsync((BulkWriteResult<BlocksLanguageModule>)null!);

            var modules = new List<BlocksLanguageModule>
            {
                new BlocksLanguageModule { ItemId = "m1", ModuleName = "mod1", Name = "Module1" }
            };

            await _repo.BulkUpsertModulesByNameAsync(modules, new List<BlocksLanguageModule>(), "tenant1", false);

            _moduleCollection.Verify(x => x.BulkWriteAsync(
                It.IsAny<IEnumerable<WriteModel<BlocksLanguageModule>>>(),
                It.IsAny<BulkWriteOptions>(),
                It.IsAny<CancellationToken>()), Times.Once);
        }

        #endregion

        #region BulkUpsertKeysAsync

        [Fact]
        public async Task BulkUpsertKeysAsync_EmptyList_ReturnsEmptyResult()
        {
            var result = await _repo.BulkUpsertKeysAsync(new List<BlocksLanguageKey>(), new List<BlocksLanguageKey>(), "tenant1", true);

            result.Should().NotBeNull();
            result.UpsertedKeys.Should().BeEmpty();
            result.InsertedKeys.Should().BeEmpty();
            result.UpdatedKeys.Should().BeEmpty();
        }

        [Fact]
        public async Task BulkUpsertKeysAsync_WithOverwrite_MergesResourcesAndBulkWrites()
        {
            var existingKey = new BlocksLanguageKey
            {
                ItemId = "k1", KeyName = "key1", ModuleId = "m1",
                Resources = new[] { new Resource { Culture = "en", Value = "Hello" }, new Resource { Culture = "de", Value = "Hallo" } }
            };
            var newKey = new BlocksLanguageKey
            {
                ItemId = "k1", KeyName = "key1", ModuleId = "m1",
                Resources = new[] { new Resource { Culture = "en", Value = "Hi" }, new Resource { Culture = "fr", Value = "Bonjour" } }
            };

            var bulkResult = new BulkWriteResult<BlocksLanguageKey>.Acknowledged(
                1, 0, 0, 0, 0,
                new List<WriteModel<BlocksLanguageKey>>(),
                new List<BulkWriteUpsert>());

            _keyCollection.Setup(x => x.BulkWriteAsync(
                It.IsAny<IEnumerable<WriteModel<BlocksLanguageKey>>>(),
                It.IsAny<BulkWriteOptions>(),
                It.IsAny<CancellationToken>())).ReturnsAsync(bulkResult);

            var result = await _repo.BulkUpsertKeysAsync(
                new List<BlocksLanguageKey> { newKey },
                new List<BlocksLanguageKey> { existingKey },
                "tenant1", true);

            result.UpsertedKeys.Should().HaveCount(1);
            // The merged key should have resources from both: en (overwritten), de (kept), fr (new)
            result.UpsertedKeys[0].Resources.Should().HaveCount(3);
        }

        [Fact]
        public async Task BulkUpsertKeysAsync_WithoutOverwrite_OnlyInsertsNew()
        {
            var existingKey = new BlocksLanguageKey { ItemId = "k1", KeyName = "key1", ModuleId = "m1" };
            var newKey = new BlocksLanguageKey { ItemId = "k2", KeyName = "key2", ModuleId = "m1" };

            // Setup FindAsync for GetExistingKeysByItemIdsAsync
            MockCursorHelper.SetupFindAsync(_keyCollection, new List<BlocksLanguageKey> { existingKey });

            _keyCollection.Setup(x => x.BulkWriteAsync(
                It.IsAny<IEnumerable<WriteModel<BlocksLanguageKey>>>(),
                It.IsAny<BulkWriteOptions>(),
                It.IsAny<CancellationToken>())).ReturnsAsync((BulkWriteResult<BlocksLanguageKey>)null!);

            var result = await _repo.BulkUpsertKeysAsync(
                new List<BlocksLanguageKey> { existingKey, newKey },
                new List<BlocksLanguageKey>(),
                "tenant1", false);

            result.InsertedKeys.Should().HaveCount(1);
            result.InsertedKeys[0].ItemId.Should().Be("k2");
        }

        [Fact]
        public async Task BulkUpsertKeysAsync_WithoutOverwrite_AllExist_NoInsert()
        {
            var existingKey = new BlocksLanguageKey { ItemId = "k1", KeyName = "key1", ModuleId = "m1" };

            MockCursorHelper.SetupFindAsync(_keyCollection, new List<BlocksLanguageKey> { existingKey });

            var result = await _repo.BulkUpsertKeysAsync(
                new List<BlocksLanguageKey> { existingKey },
                new List<BlocksLanguageKey>(),
                "tenant1", false);

            result.InsertedKeys.Should().BeEmpty();
            _keyCollection.Verify(x => x.BulkWriteAsync(
                It.IsAny<IEnumerable<WriteModel<BlocksLanguageKey>>>(),
                It.IsAny<BulkWriteOptions>(),
                It.IsAny<CancellationToken>()), Times.Never);
        }

        #endregion

        #region BulkUpsertKeysByModuleNameAndKeyNameAsync

        [Fact]
        public async Task BulkUpsertKeysByModuleNameAndKeyNameAsync_EmptyList_ReturnsEmptyResult()
        {
            var result = await _repo.BulkUpsertKeysByModuleNameAndKeyNameAsync(
                new List<BlocksLanguageKey>(),
                new List<BlocksLanguageKey>(),
                new Dictionary<string, string>(),
                "tenant1", true);

            result.UpsertedKeys.Should().BeEmpty();
        }

        [Fact]
        public async Task BulkUpsertKeysByModuleNameAndKeyNameAsync_WithOverwrite_MergesAndBulkWrites()
        {
            var existingKey = new BlocksLanguageKey
            {
                ItemId = "k1", KeyName = "key1", ModuleId = "m1",
                Resources = new[] { new Resource { Culture = "en", Value = "Hello" } }
            };
            var newKey = new BlocksLanguageKey
            {
                ItemId = "k1", KeyName = "key1", ModuleId = "m1",
                Resources = new[] { new Resource { Culture = "fr", Value = "Bonjour" } }
            };

            _keyCollection.Setup(x => x.BulkWriteAsync(
                It.IsAny<IEnumerable<WriteModel<BlocksLanguageKey>>>(),
                It.IsAny<BulkWriteOptions>(),
                It.IsAny<CancellationToken>())).ReturnsAsync((BulkWriteResult<BlocksLanguageKey>)null!);

            var result = await _repo.BulkUpsertKeysByModuleNameAndKeyNameAsync(
                new List<BlocksLanguageKey> { newKey },
                new List<BlocksLanguageKey> { existingKey },
                new Dictionary<string, string> { { "mod1", "m1" } },
                "tenant1", true);

            result.UpsertedKeys.Should().HaveCount(1);
        }

        [Fact]
        public async Task BulkUpsertKeysByModuleNameAndKeyNameAsync_WithoutOverwrite_OnlyInsertsNew()
        {
            var existingKey = new BlocksLanguageKey { ItemId = "k1", KeyName = "key1", ModuleId = "m1" };
            var newKey = new BlocksLanguageKey { ItemId = "k2", KeyName = "key2", ModuleId = "m1" };

            _keyCollection.Setup(x => x.BulkWriteAsync(
                It.IsAny<IEnumerable<WriteModel<BlocksLanguageKey>>>(),
                It.IsAny<BulkWriteOptions>(),
                It.IsAny<CancellationToken>())).ReturnsAsync((BulkWriteResult<BlocksLanguageKey>)null!);

            var result = await _repo.BulkUpsertKeysByModuleNameAndKeyNameAsync(
                new List<BlocksLanguageKey> { existingKey, newKey },
                new List<BlocksLanguageKey> { existingKey },
                new Dictionary<string, string> { { "mod1", "m1" } },
                "tenant1", false);

            result.InsertedKeys.Should().HaveCount(1);
            result.InsertedKeys[0].ItemId.Should().Be("k2");
        }

        [Fact]
        public async Task BulkUpsertKeysByModuleNameAndKeyNameAsync_WithoutOverwrite_AllExist_NoInsert()
        {
            var existingKey = new BlocksLanguageKey { ItemId = "k1", KeyName = "key1", ModuleId = "m1" };

            var result = await _repo.BulkUpsertKeysByModuleNameAndKeyNameAsync(
                new List<BlocksLanguageKey> { existingKey },
                new List<BlocksLanguageKey> { existingKey },
                new Dictionary<string, string> { { "mod1", "m1" } },
                "tenant1", false);

            result.InsertedKeys.Should().BeEmpty();
        }

        #endregion

        #region MergeResources (private, tested through BulkUpsertKeysAsync)

        [Fact]
        public async Task BulkUpsertKeysAsync_WithOverwrite_NullExistingResources_UsesNewResources()
        {
            var newKey = new BlocksLanguageKey
            {
                ItemId = "k1", KeyName = "key1", ModuleId = "m1",
                Resources = new[] { new Resource { Culture = "en", Value = "Hello" } }
            };
            var existingKey = new BlocksLanguageKey
            {
                ItemId = "k1", KeyName = "key1", ModuleId = "m1",
                Resources = null
            };

            var bulkResult = new BulkWriteResult<BlocksLanguageKey>.Acknowledged(
                1, 0, 0, 0, 0,
                new List<WriteModel<BlocksLanguageKey>>(),
                new List<BulkWriteUpsert>());

            _keyCollection.Setup(x => x.BulkWriteAsync(
                It.IsAny<IEnumerable<WriteModel<BlocksLanguageKey>>>(),
                It.IsAny<BulkWriteOptions>(),
                It.IsAny<CancellationToken>())).ReturnsAsync(bulkResult);

            var result = await _repo.BulkUpsertKeysAsync(
                new List<BlocksLanguageKey> { newKey },
                new List<BlocksLanguageKey> { existingKey },
                "tenant1", true);

            result.UpsertedKeys.Should().HaveCount(1);
        }

        [Fact]
        public async Task BulkUpsertKeysAsync_WithOverwrite_NullNewResources_KeepsExisting()
        {
            var newKey = new BlocksLanguageKey
            {
                ItemId = "k1", KeyName = "key1", ModuleId = "m1",
                Resources = null
            };
            var existingKey = new BlocksLanguageKey
            {
                ItemId = "k1", KeyName = "key1", ModuleId = "m1",
                Resources = new[] { new Resource { Culture = "en", Value = "Hello" } }
            };

            var bulkResult = new BulkWriteResult<BlocksLanguageKey>.Acknowledged(
                1, 0, 0, 0, 0,
                new List<WriteModel<BlocksLanguageKey>>(),
                new List<BulkWriteUpsert>());

            _keyCollection.Setup(x => x.BulkWriteAsync(
                It.IsAny<IEnumerable<WriteModel<BlocksLanguageKey>>>(),
                It.IsAny<BulkWriteOptions>(),
                It.IsAny<CancellationToken>())).ReturnsAsync(bulkResult);

            var result = await _repo.BulkUpsertKeysAsync(
                new List<BlocksLanguageKey> { newKey },
                new List<BlocksLanguageKey> { existingKey },
                "tenant1", true);

            result.UpsertedKeys.Should().HaveCount(1);
        }

        #endregion

        #region Overwrite correctness and batching (SPEC8)

        private static string Render<T>(FilterDefinition<T> filter) =>
            filter.Render(new RenderArgs<T>(BsonSerializer.LookupSerializer<T>(), BsonSerializer.SerializerRegistry)).ToJson();

        private List<List<WriteModel<T>>> CaptureBulkWrites<T>(Mock<IMongoCollection<T>> collection, Func<int, Exception?>? failOnCall = null)
        {
            var calls = new List<List<WriteModel<T>>>();
            collection.Setup(x => x.BulkWriteAsync(It.IsAny<IEnumerable<WriteModel<T>>>(), It.IsAny<BulkWriteOptions>(), It.IsAny<CancellationToken>()))
                .Returns<IEnumerable<WriteModel<T>>, BulkWriteOptions, CancellationToken>((ops, _, _) =>
                {
                    var list = ops.ToList();
                    calls.Add(list);
                    var error = failOnCall?.Invoke(calls.Count);
                    if (error != null) throw error;
                    return Task.FromResult<BulkWriteResult<T>>(
                        new BulkWriteResult<T>.Acknowledged(list.Count, 0, 0, 0, 0, list, new List<BulkWriteUpsert>()));
                });
            return calls;
        }

        [Fact]
        public async Task BulkUpsertModulesByNameAsync_Overwrite_ReplacesKnownRowsByIdAndNewOnesByName()
        {
            var calls = CaptureBulkWrites(_moduleCollection);
            var existing = new BlocksLanguageModule { ItemId = "t1", ModuleName = "common" };
            var modules = new List<BlocksLanguageModule>
            {
                new BlocksLanguageModule { ItemId = "t1", ModuleName = "common", Name = "Common" },
                new BlocksLanguageModule { ItemId = "new-id", ModuleName = "auth", Name = "Auth" }
            };

            await _repo.BulkUpsertModulesByNameAsync(modules, new List<BlocksLanguageModule> { existing }, "tenant1", true);

            var ops = calls.Single().Cast<ReplaceOneModel<BlocksLanguageModule>>().ToList();
            Render(ops[0].Filter).Should().Be(new BsonDocument("_id", "t1").ToJson());
            Render(ops[1].Filter).Should().Be(new BsonDocument("ModuleName", "auth").ToJson());
            ops.Should().OnlyContain(op => op.IsUpsert);
        }

        [Fact]
        public async Task BulkUpsertModulesByNameAsync_Overwrite_RetryReplacesTheConcurrentWritersRowById()
        {
            // Another writer created "common" (twice, legacy) between the lookup and the write.
            var calls = CaptureBulkWrites(_moduleCollection, call => call == 1
                ? MongoExceptionFactory.BulkWrite(new List<WriteModel<BlocksLanguageModule>>(), new[] { MongoExceptionFactory.BulkError(0, 66) }, Enumerable.Empty<WriteModel<BlocksLanguageModule>>())
                : null);
            MockCursorHelper.SetupFindAsync(_moduleCollection, new List<BlocksLanguageModule>
            {
                new BlocksLanguageModule { ItemId = "b-later", ModuleName = "common", CreateDate = new DateTime(2025, 6, 1) },
                new BlocksLanguageModule { ItemId = "z-earlier", ModuleName = "common", CreateDate = new DateTime(2025, 1, 1) }
            });
            var module = new BlocksLanguageModule { ItemId = "migration-id", ModuleName = "common", Name = "Common" };

            await _repo.BulkUpsertModulesByNameAsync(new List<BlocksLanguageModule> { module }, new List<BlocksLanguageModule>(), "tenant1", true);

            calls.Should().HaveCount(2);
            var retried = (ReplaceOneModel<BlocksLanguageModule>)calls[1].Single();
            Render(retried.Filter).Should().Be(new BsonDocument("_id", "z-earlier").ToJson());
            retried.Replacement.ItemId.Should().Be("z-earlier");
            retried.IsUpsert.Should().BeTrue();
        }

        [Fact]
        public async Task BulkUpsertModulesByNameAsync_WithoutOverwrite_RetriesADuplicateKeyOnce()
        {
            var calls = CaptureBulkWrites(_moduleCollection, call => call == 1
                ? MongoExceptionFactory.BulkWrite(new List<WriteModel<BlocksLanguageModule>>(), new[] { MongoExceptionFactory.BulkError(0) }, Enumerable.Empty<WriteModel<BlocksLanguageModule>>())
                : null);

            await _repo.BulkUpsertModulesByNameAsync(
                new List<BlocksLanguageModule> { new BlocksLanguageModule { ItemId = "m1", ModuleName = "common" } },
                new List<BlocksLanguageModule>(), "tenant1", false);

            calls.Should().HaveCount(2);
            calls[1].Single().Should().BeOfType<UpdateOneModel<BlocksLanguageModule>>();
        }

        [Fact]
        public async Task BulkUpsertKeysByModuleNameAndKeyNameAsync_Overwrite_UpdatesTheOldestDuplicateById()
        {
            var calls = CaptureBulkWrites(_keyCollection);
            var k1 = new BlocksLanguageKey
            {
                ItemId = "k1", ModuleId = "t1", KeyName = "save", CreateDate = new DateTime(2025, 1, 1),
                Resources = new[] { new Resource { Culture = "de", Value = "Speichern" } }
            };
            var k2 = new BlocksLanguageKey { ItemId = "k2", ModuleId = "t1", KeyName = "save", CreateDate = new DateTime(2025, 3, 1) };
            var migrated = new BlocksLanguageKey
            {
                ItemId = "k1", ModuleId = "t1", KeyName = "save",
                Resources = new[] { new Resource { Culture = "fr", Value = "Enregistrer" } }
            };

            // The later duplicate is listed first: the choice must not depend on the order.
            var result = await _repo.BulkUpsertKeysByModuleNameAndKeyNameAsync(
                new List<BlocksLanguageKey> { migrated }, new List<BlocksLanguageKey> { k2, k1 },
                new Dictionary<string, string>(), "tenant1", true);

            var op = (ReplaceOneModel<BlocksLanguageKey>)calls.Single().Single();
            Render(op.Filter).Should().Be(new BsonDocument("_id", "k1").ToJson());
            op.IsUpsert.Should().BeTrue();
            op.Replacement.Resources.Select(r => (r.Culture, r.Value)).Should().Equal(("de", "Speichern"), ("fr", "Enregistrer"));
            result.UpdatedKeys.Should().ContainSingle();
            result.InsertedKeys.Should().BeEmpty();
        }

        [Fact]
        public async Task BulkUpsertKeysByModuleNameAndKeyNameAsync_Overwrite_DuplicateTie_PicksTheSmallestId()
        {
            var calls = CaptureBulkWrites(_keyCollection);
            var date = new DateTime(2025, 1, 1);
            var existing = new List<BlocksLanguageKey>
            {
                new BlocksLanguageKey { ItemId = "kb", ModuleId = "t1", KeyName = "save", CreateDate = date },
                new BlocksLanguageKey { ItemId = "ka", ModuleId = "t1", KeyName = "save", CreateDate = date }
            };

            await _repo.BulkUpsertKeysByModuleNameAndKeyNameAsync(
                new List<BlocksLanguageKey> { new BlocksLanguageKey { ItemId = "ka", ModuleId = "t1", KeyName = "save" } },
                existing, new Dictionary<string, string>(), "tenant1", true);

            Render(((ReplaceOneModel<BlocksLanguageKey>)calls.Single().Single()).Filter).Should().Be(new BsonDocument("_id", "ka").ToJson());
        }

        [Fact]
        public async Task BulkUpsertKeysByModuleNameAndKeyNameAsync_Overwrite_NewKeyIsMatchedByModuleAndName()
        {
            var calls = CaptureBulkWrites(_keyCollection);

            var result = await _repo.BulkUpsertKeysByModuleNameAndKeyNameAsync(
                new List<BlocksLanguageKey> { new BlocksLanguageKey { ItemId = "new", ModuleId = "t1", KeyName = "save" } },
                new List<BlocksLanguageKey>(), new Dictionary<string, string>(), "tenant1", true);

            Render(((ReplaceOneModel<BlocksLanguageKey>)calls.Single().Single()).Filter)
                .Should().Be(new BsonDocument { { "ModuleId", "t1" }, { "KeyName", "save" } }.ToJson());
            result.InsertedKeys.Should().ContainSingle();
        }

        [Fact]
        public async Task BulkUpsertKeysByModuleNameAndKeyNameAsync_Overwrite_NullSourceResources_KeepsTargetTranslationsAndFlag()
        {
            var calls = CaptureBulkWrites(_keyCollection);
            var target = new BlocksLanguageKey
            {
                ItemId = "k1", ModuleId = "t1", KeyName = "save", IsPartiallyTranslated = false,
                Resources = new[] { new Resource { Culture = "en", Value = "Save" }, new Resource { Culture = "de", Value = "Speichern" } }
            };
            var source = new BlocksLanguageKey
            {
                ItemId = "k1", ModuleId = "t1", KeyName = "save", Value = "Save!", Resources = null, IsPartiallyTranslated = true,
                Routes = new List<string> { "/home" }
            };

            await _repo.BulkUpsertKeysByModuleNameAndKeyNameAsync(
                new List<BlocksLanguageKey> { source }, new List<BlocksLanguageKey> { target },
                new Dictionary<string, string>(), "tenant1", true);

            var written = ((ReplaceOneModel<BlocksLanguageKey>)calls.Single().Single()).Replacement;
            written.Resources.Select(r => r.Culture).Should().Equal("en", "de");
            written.IsPartiallyTranslated.Should().BeFalse();
            written.Value.Should().Be("Save!");
            written.Routes.Should().Equal("/home");
        }

        [Fact]
        public async Task BulkUpsertKeysByModuleNameAndKeyNameAsync_Overwrite_NullSourceResources_NewKeyIsWrittenWithNull()
        {
            var calls = CaptureBulkWrites(_keyCollection);

            await _repo.BulkUpsertKeysByModuleNameAndKeyNameAsync(
                new List<BlocksLanguageKey> { new BlocksLanguageKey { ItemId = "n1", ModuleId = "t1", KeyName = "save", Resources = null, IsPartiallyTranslated = true } },
                new List<BlocksLanguageKey>(), new Dictionary<string, string>(), "tenant1", true);

            var written = ((ReplaceOneModel<BlocksLanguageKey>)calls.Single().Single()).Replacement;
            written.Resources.Should().BeNull();
            written.IsPartiallyTranslated.Should().BeTrue();
        }

        [Fact]
        public async Task BulkUpsertKeysByModuleNameAndKeyNameAsync_Overwrite_EmptySourceResources_KeepsEveryTargetCulture()
        {
            var calls = CaptureBulkWrites(_keyCollection);
            var target = new BlocksLanguageKey
            {
                ItemId = "k1", ModuleId = "t1", KeyName = "save",
                Resources = new[] { new Resource { Culture = "en", Value = "Save" } }
            };

            await _repo.BulkUpsertKeysByModuleNameAndKeyNameAsync(
                new List<BlocksLanguageKey> { new BlocksLanguageKey { ItemId = "k1", ModuleId = "t1", KeyName = "save", Resources = Array.Empty<Resource>() } },
                new List<BlocksLanguageKey> { target }, new Dictionary<string, string>(), "tenant1", true);

            ((ReplaceOneModel<BlocksLanguageKey>)calls.Single().Single()).Replacement.Resources.Select(r => r.Culture).Should().Equal("en");
        }

        [Fact]
        public async Task BulkUpsertKeysByModuleNameAndKeyNameAsync_Overwrite_RetryRebuildsTheFilterOnTheOldestRowsId()
        {
            var calls = CaptureBulkWrites(_keyCollection, call => call == 1
                ? MongoExceptionFactory.BulkWrite(new List<WriteModel<BlocksLanguageKey>>(), new[] { MongoExceptionFactory.BulkError(0, 66) }, Enumerable.Empty<WriteModel<BlocksLanguageKey>>())
                : null);
            MockCursorHelper.SetupFindAsync(_keyCollection, new List<BlocksLanguageKey>
            {
                new BlocksLanguageKey { ItemId = "a-later", ModuleId = "t1", KeyName = "save", CreateDate = new DateTime(2025, 6, 1) },
                new BlocksLanguageKey { ItemId = "z-earlier", ModuleId = "t1", KeyName = "save", CreateDate = new DateTime(2025, 1, 1) }
            });

            await _repo.BulkUpsertKeysByModuleNameAndKeyNameAsync(
                new List<BlocksLanguageKey> { new BlocksLanguageKey { ItemId = "migration-id", ModuleId = "t1", KeyName = "save" } },
                new List<BlocksLanguageKey>(), new Dictionary<string, string>(), "tenant1", true);

            calls.Should().HaveCount(2);
            var retried = (ReplaceOneModel<BlocksLanguageKey>)calls[1].Single();
            Render(retried.Filter).Should().Be(new BsonDocument("_id", "z-earlier").ToJson());
            retried.Replacement.ItemId.Should().Be("z-earlier");
        }

        [Fact]
        public async Task BulkUpsertKeysByModuleNameAndKeyNameAsync_SecondFailure_Propagates()
        {
            CaptureBulkWrites(_keyCollection, _ =>
                MongoExceptionFactory.BulkWrite(new List<WriteModel<BlocksLanguageKey>>(), new[] { MongoExceptionFactory.BulkError(0) }, Enumerable.Empty<WriteModel<BlocksLanguageKey>>()));
            MockCursorHelper.SetupFindAsyncEmpty(_keyCollection);

            var act = () => _repo.BulkUpsertKeysByModuleNameAndKeyNameAsync(
                new List<BlocksLanguageKey> { new BlocksLanguageKey { ItemId = "x", ModuleId = "t1", KeyName = "save" } },
                new List<BlocksLanguageKey>(), new Dictionary<string, string>(), "tenant1", true);

            await act.Should().ThrowAsync<MongoBulkWriteException<BlocksLanguageKey>>();
        }

        [Fact]
        public async Task GetExistingKeysByModuleNameAndKeyNameAsync_MoreThanOneBatchOfPairs_ThrowsBeforeQuerying()
        {
            var pairs = Enumerable.Range(0, EnvironmentDataMigrationLimits.BatchSize + 1)
                .Select(i => ("common", $"key{i}")).ToList();

            var act = () => _repo.GetExistingKeysByModuleNameAndKeyNameAsync(pairs, new Dictionary<string, string> { ["common"] = "t1" }, "tenant1");

            await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
            _dbContextProvider.Verify(x => x.GetDatabase(It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task GetExistingKeysByModuleNameAndKeyNameAsync_ExactlyOneBatchOfPairs_Queries()
        {
            MockCursorHelper.SetupFindAsyncEmpty(_keyCollection);
            var pairs = Enumerable.Range(0, EnvironmentDataMigrationLimits.BatchSize)
                .Select(i => ("common", $"key{i}")).ToList();

            var result = await _repo.GetExistingKeysByModuleNameAndKeyNameAsync(pairs, new Dictionary<string, string> { ["common"] = "t1" }, "tenant1");

            result.Should().BeEmpty();
        }

        [Fact]
        public void DuplicateRowRule_PicksTheEarliestCreateDateThenTheSmallestId()
        {
            var date = new DateTime(2025, 1, 1);
            DuplicateRowRule.Choose(new[]
            {
                new BlocksLanguageKey { ItemId = "c", CreateDate = date.AddDays(1) },
                new BlocksLanguageKey { ItemId = "b", CreateDate = date },
                new BlocksLanguageKey { ItemId = "a", CreateDate = date.AddDays(2) },
                new BlocksLanguageKey { ItemId = "B", CreateDate = date }
            }).ItemId.Should().Be("B");
        }

        #endregion
    }
}
