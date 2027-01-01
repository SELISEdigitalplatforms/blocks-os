using System.Collections.Concurrent;
using Blocks.Genesis;
using FluentAssertions;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using Xunit;

namespace Localization.DomainService.Tests.Repositories
{
    /// <summary>#304 R5, R6, §6.3 against real MongoDB: the import's pair lookup, chunk update and one-aggregate recount.</summary>
    public sealed class KeyRepositoryImportWriteTests : IDisposable
    {
        private static readonly string[] _g1 = { "g1" };
        private readonly MongoClient _client;
        private readonly string _databaseName = "blocks_i304r_" + Guid.NewGuid().ToString("N");
        private readonly IMongoDatabase _database;
        private readonly Mock<IDbContextProvider> _provider = new();
        private readonly ConcurrentQueue<BsonDocument> _commands = new();
        private readonly KeyRepository _repository;

        public KeyRepositoryImportWriteTests()
        {
            TestBlocksContext.Set("i304-repository");
            var settings = MongoClientSettings.FromConnectionString(Blocks.TestSupport.MongoIntegrationFixture.ConnectionString);
            settings.ClusterConfigurator = cluster => cluster.Subscribe<MongoDB.Driver.Core.Events.CommandStartedEvent>(e =>
            {
                if (e.DatabaseNamespace?.DatabaseName == _databaseName)
                {
                    _commands.Enqueue(new BsonDocument { { "name", e.CommandName }, { "command", e.Command.DeepClone() } });
                }
            });
            _client = new MongoClient(settings);
            _database = _client.GetDatabase(_databaseName);
            _provider.Setup(p => p.GetDatabase(It.IsAny<string>())).Returns(_database);
            _repository = new KeyRepository(_provider.Object, NullLogger<KeyRepository>.Instance);
        }

        public void Dispose()
        {
            _client.DropDatabase(_databaseName);
            _client.Dispose();
        }

        private IMongoCollection<BlocksLanguageKey> Keys => _database.GetCollection<BlocksLanguageKey>("BlocksLanguageKeys");
        private IMongoCollection<BsonDocument> Collection(string name) => _database.GetCollection<BsonDocument>(name);

        private int CommandCount(string name, string collection) => _commands.Count(c =>
            c["name"].AsString == name && c["command"].AsBsonDocument.GetValue(name, BsonNull.Value) is BsonString target && target.AsString == collection);

        private static BlocksLanguageKey Key(string itemId, string moduleId, string keyName) => new()
        {
            ItemId = itemId, ModuleId = moduleId, KeyName = keyName, Value = "legacy", Context = "ctx", GlossaryIds = new List<string> { "g1" },
            Resources = new[] { new Resource { Culture = "en-US", Value = keyName, CharacterLength = 5 } },
            Routes = new List<string> { "/r" }, IsPartiallyTranslated = true,
            CreateDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), LastUpdateDate = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc),
            GlossaryViolations = new List<KeyGlossaryViolation> { new() { Culture = "en-US" } },
        };

        [Fact]
        public async Task H11_C7_the_pair_lookup_returns_exact_pairs_with_the_projection_in_chunks_of_1000()
        {
            await Keys.InsertManyAsync(new[] { Key("1", "m1", "a"), Key("2", "m1", "b"), Key("3", "m2", "a"), Key("4", "m2", "b") });
            _commands.Clear();

            var found = await _repository.GetKeysForImportAsync(new[] { ("m1", "a"), ("m2", "b"), ("m1", "a"), ("m3", "a") });

            found.Select(k => k.ItemId).Should().BeEquivalentTo("1", "4");
            var key = found.Single(k => k.ItemId == "1");
            key.Should().BeEquivalentTo(new { ModuleId = "m1", KeyName = "a", Routes = new[] { "/r" }, IsPartiallyTranslated = true, CreateDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), LastUpdateDate = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc) });
            key.Resources.Single().Should().BeEquivalentTo(new { Culture = "en-US", Value = "a", CharacterLength = 5 });
            key.Value.Should().BeNull("only the projected fields are read");
            key.Context.Should().BeNull();
            // Spec F4: the glossary matcher needs the key's glossaries; the violations are read for the timeline.
            key.GlossaryIds.Should().Equal("g1");
            key.GlossaryViolations.Should().ContainSingle().Which.Culture.Should().Be("en-US");
            CommandCount("find", "BlocksLanguageKeys").Should().Be(1);

            _commands.Clear();
            var pairs = Enumerable.Range(0, 2_001).Select(i => ("m1", "k" + i)).ToList();
            (await _repository.GetKeysForImportAsync(pairs)).Should().BeEmpty();
            CommandCount("find", "BlocksLanguageKeys").Should().Be(3);

            _commands.Clear();
            (await _repository.GetKeysForImportAsync(Array.Empty<(string, string)>())).Should().BeEmpty();
            _commands.Should().BeEmpty();
        }

        private static readonly DateTime _read = new(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);

        [Fact]
        public async Task R5_F6_the_chunk_update_sets_the_import_fields_unordered_keeps_violations_and_never_upserts()
        {
            await Keys.InsertOneAsync(Key("1", "m1", "a"));
            var update = new BlocksLanguageKey
            {
                ItemId = "1", ModuleId = "m1", KeyName = "a", IsPartiallyTranslated = false,
                Resources = new[] { new Resource { Culture = "en-US", Value = "A", CharacterLength = 9 } },
                LastUpdateDate = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc),
                GlossaryIds = new List<string> { "other" },
            };
            var deletedMeanwhile = new BlocksLanguageKey { ItemId = "2", ModuleId = "m1", KeyName = "z", Resources = Array.Empty<Resource>(), LastUpdateDate = update.LastUpdateDate };
            _commands.Clear();

            var unmatched = await _repository.UpdateImportedKeysAsync(new[] { new ImportedKeyUpdate(update, _read), new ImportedKeyUpdate(deletedMeanwhile, _read) });

            unmatched.Should().Equal("2");
            var stored = await Keys.Find(k => k.ItemId == "1").SingleAsync();
            stored.Resources.Single().Should().BeEquivalentTo(new { Value = "A", CharacterLength = 9 });
            stored.IsPartiallyTranslated.Should().BeFalse();
            stored.LastUpdateDate.Should().Be(update.LastUpdateDate);
            stored.GlossaryViolations.Should().ContainSingle("a key without violations does not wipe the stored ones");
            stored.GlossaryIds.Should().Equal(_g1, "the import never writes GlossaryIds");
            stored.Context.Should().Be("ctx");
            (await Keys.CountDocumentsAsync(k => k.ItemId == "2")).Should().Be(0, "a key deleted meanwhile is not re-created (C11)");
            var command = _commands.Single(c => c["name"].AsString == "update")["command"].AsBsonDocument;
            command["ordered"].AsBoolean.Should().BeFalse();

            _commands.Clear();
            (await _repository.UpdateImportedKeysAsync(Array.Empty<ImportedKeyUpdate>())).Should().BeEmpty();
            _commands.Should().BeEmpty();
        }

        [Fact]
        public async Task H10_F6_an_update_of_unchanged_keys_is_one_bulk_write_and_no_read()
        {
            await Keys.InsertManyAsync(new[] { Key("1", "m1", "a"), Key("2", "m1", "b") });
            _commands.Clear();
            var now = new DateTime(2026, 3, 1, 0, 0, 0, 123, DateTimeKind.Utc).AddTicks(4567);

            var unmatched = await _repository.UpdateImportedKeysAsync(new[]
            {
                new ImportedKeyUpdate(new BlocksLanguageKey { ItemId = "1", ModuleId = "m1", KeyName = "a", Resources = Array.Empty<Resource>(), LastUpdateDate = now }, _read),
                new ImportedKeyUpdate(new BlocksLanguageKey { ItemId = "2", ModuleId = "m1", KeyName = "b", Resources = Array.Empty<Resource>(), LastUpdateDate = now }, _read),
            });

            unmatched.Should().BeEmpty();
            _commands.Select(c => c["name"].AsString).Should().Equal("update");
        }

        [Fact]
        public async Task C11_F6_a_key_changed_after_the_read_is_not_written_and_is_reported()
        {
            await Keys.InsertManyAsync(new[] { Key("1", "m1", "a"), Key("2", "m1", "b") });
            // Key/Save changed key 2 after the import read it.
            var saved = new DateTime(2026, 2, 15, 0, 0, 0, DateTimeKind.Utc);
            await Keys.UpdateOneAsync(k => k.ItemId == "2", Builders<BlocksLanguageKey>.Update.Set(k => k.LastUpdateDate, saved));
            var now = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc).AddTicks(1234);

            var unmatched = await _repository.UpdateImportedKeysAsync(new[]
            {
                new ImportedKeyUpdate(new BlocksLanguageKey { ItemId = "1", ModuleId = "m1", KeyName = "a", Resources = new[] { new Resource { Culture = "de-DE", Value = "x" } }, LastUpdateDate = now }, _read),
                new ImportedKeyUpdate(new BlocksLanguageKey { ItemId = "2", ModuleId = "m1", KeyName = "b", Resources = new[] { new Resource { Culture = "de-DE", Value = "x" } }, LastUpdateDate = now }, _read),
            });

            unmatched.Should().Equal("2");
            (await Keys.Find(k => k.ItemId == "2").SingleAsync()).LastUpdateDate.Should().Be(saved, "the concurrent save is not overwritten");
            (await Keys.Find(k => k.ItemId == "1").SingleAsync()).Resources.Should().ContainSingle(r => r.Culture == "de-DE");
        }

        [Fact]
        public async Task F6_a_key_stored_without_LastUpdateDate_matches_the_default_it_was_read_as()
        {
            await Collection("BlocksLanguageKeys").InsertOneAsync(new BsonDocument { { "_id", "legacy" }, { "ModuleId", "m1" }, { "KeyName", "k" } });

            var unmatched = await _repository.UpdateImportedKeysAsync(new[]
            {
                new ImportedKeyUpdate(new BlocksLanguageKey { ItemId = "legacy", ModuleId = "m1", KeyName = "k", Resources = Array.Empty<Resource>(), LastUpdateDate = DateTime.UtcNow }, default),
            });

            unmatched.Should().BeEmpty();
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task H10_the_one_aggregate_recount_writes_what_the_per_module_recount_writes(bool isExternal)
        {
            // Internal path: counts UilmResourceKeys by AppId into UilmApplications and BlocksLanguageApplications (ActualId + org).
            // External path: counts BlocksLanguageKeys by AppId + org into BlocksLanguageApplications by _id.
            await Collection("UilmResourceKeys").InsertManyAsync(new[] { new BsonDocument { { "AppId", "a1" } }, new BsonDocument { { "AppId", "a1" } }, new BsonDocument { { "AppId", "a2" } } });
            await Collection("BlocksLanguageKeys").InsertManyAsync(new[]
            {
                new BsonDocument { { "_id", "k1" }, { "AppId", "a1" }, { "OrganizationId", "org" } },
                new BsonDocument { { "_id", "k2" }, { "AppId", "a2" }, { "OrganizationId", "org" } },
                new BsonDocument { { "_id", "k3" }, { "AppId", "a2" }, { "OrganizationId", "other" } },
            });

            async Task Seed()
            {
                await Collection("UilmApplications").DeleteManyAsync(FilterDefinition<BsonDocument>.Empty);
                await Collection("BlocksLanguageApplications").DeleteManyAsync(FilterDefinition<BsonDocument>.Empty);
                foreach (var id in new[] { "a1", "a2", "a3" })
                {
                    await Collection("UilmApplications").InsertOneAsync(new BsonDocument { { "_id", id }, { "NumberOfKeys", 99 } });
                    await Collection("BlocksLanguageApplications").InsertOneAsync(new BsonDocument { { "_id", id }, { "ActualId", id }, { "OrganizationId", "org" }, { "NumberOfKeys", 99 } });
                }
            }

            async Task<List<string>> Snapshot() => (await Collection("UilmApplications").Find(FilterDefinition<BsonDocument>.Empty).ToListAsync())
                .Concat(await Collection("BlocksLanguageApplications").Find(FilterDefinition<BsonDocument>.Empty).ToListAsync())
                .Select(d => d.ToJson()).OrderBy(s => s, StringComparer.Ordinal).ToList();

            await Seed();
            foreach (var id in new[] { "a1", "a2", "a3" })
            {
                await _repository.UpdateKeysCountOfAppAsync(id, isExternal, "tenant", "org");
            }
            var perModule = await Snapshot();

            await Seed();
            _commands.Clear();
            await _repository.UpdateKeysCountOfAppsAsync(new[] { "a1", "a2", "a3", "a1" }, isExternal, "tenant", "org");

            (await Snapshot()).Should().Equal(perModule, "a3 has no key and gets 0");
            _commands.Count(c => c["name"].AsString == "aggregate").Should().Be(1);
            _commands.Count(c => c["name"].AsString == "count").Should().Be(0);
            _commands.Count(c => c["name"].AsString == "update").Should().Be(isExternal ? 1 : 2);

            _commands.Clear();
            await _repository.UpdateKeysCountOfAppsAsync(Array.Empty<string>(), isExternal, "tenant", "org");
            await _repository.UpdateKeysCountOfAppsAsync(new[] { "", null! }, isExternal, "tenant", "org");
            _commands.Should().BeEmpty("empty ids are dropped");
        }
    }
}
