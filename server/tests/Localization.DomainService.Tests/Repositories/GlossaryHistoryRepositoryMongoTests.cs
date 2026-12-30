#pragma warning disable CA2007 // Test code: awaits keep xUnit's context (xUnit1030 forbids ConfigureAwait(false)).
#pragma warning disable CA1861 // Test code: inline arrays keep each case readable; they run once.
using Blocks.Genesis;
using Blocks.TestSupport;
using FluentAssertions;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Shared.Entities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;
using Xunit;
using TestBlocksContext = Localization.DomainService.Tests.Shared.TestBlocksContext;

namespace Localization.DomainService.Tests.Repositories
{
    /// <summary>
    /// SPEC40 against real MongoDB (EphemeralMongo through Blocks.TestSupport, or BLOCKS_TEST_MONGO_URI): History
    /// paging and filters, the last approval, user names, tenant isolation and the index plans (H9–H11, C5, C12–C14).
    /// </summary>
    public sealed class GlossaryHistoryRepositoryMongoTests : IDisposable
    {
        private readonly MongoClient _client;
        private readonly string _tenantA = "spec40-a-" + Guid.NewGuid().ToString("N");
        private readonly string _tenantB = "spec40-b-" + Guid.NewGuid().ToString("N");
        private readonly string _databaseA = "blocks_spec40_a_" + Guid.NewGuid().ToString("N")[..12];
        private readonly string _databaseB = "blocks_spec40_b_" + Guid.NewGuid().ToString("N")[..12];
        private readonly string _rootDatabase = "blocks_spec40_root_" + Guid.NewGuid().ToString("N")[..12];
        private readonly Mock<IDbContextProvider> _provider = new();
        private readonly Mock<IGlossaryRepository> _glossaries = new();
        private readonly GlossaryHistoryRepository _repository;
        private readonly GlossaryHistoryService _service;
        private static readonly DateTime _t0 = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

        public GlossaryHistoryRepositoryMongoTests()
        {
            _client = new MongoClient(MongoIntegrationFixture.ConnectionString);
            _provider.Setup(p => p.GetDatabase(_tenantA)).Returns(_client.GetDatabase(_databaseA));
            _provider.Setup(p => p.GetDatabase(_tenantB)).Returns(_client.GetDatabase(_databaseB));
            _provider.Setup(p => p.GetDatabase("root")).Returns(_client.GetDatabase(_rootDatabase));
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["RootTenantId"] = "root" }).Build();
            _repository = new GlossaryHistoryRepository(_provider.Object, configuration, NullLogger<GlossaryHistoryRepository>.Instance);
            _glossaries.Setup(r => r.GetStoredByIdsAsync(It.IsAny<IEnumerable<string>>()))
                .ReturnsAsync((IEnumerable<string> ids) => ids.Where(id => id == "g1").Select(id => new BlocksGlossary { ItemId = id }).ToList());
            _service = new GlossaryHistoryService(_repository, _glossaries.Object, Mock.Of<IGlossaryManagementService>());
            TestBlocksContext.Set(_tenantA);
        }

        public void Dispose()
        {
            _client.DropDatabase(_databaseA);
            _client.DropDatabase(_databaseB);
            _client.DropDatabase(_rootDatabase);
            _client.Dispose();
        }

        private IMongoCollection<GlossaryHistoryEntry> Entries(string database) =>
            _client.GetDatabase(database).GetCollection<GlossaryHistoryEntry>(GlossaryHistoryRepository.CollectionName);

        private static GlossarySnapshot Snapshot(string name, GlossaryStatus status, string german) => new()
        {
            Name = name,
            SchemaVersion = 2,
            Status = status,
            Translations = new List<GlossaryTranslation> { new() { Language = "de-DE", Value = german } }
        };

        private static GlossaryHistoryEntry Entry(string id, string glossaryId, int minute, string action, string? userId,
                                                  GlossarySnapshot? before, GlossarySnapshot? after)
        {
            var changes = GlossaryHistoryDiff.Diff(before, after);
            return new GlossaryHistoryEntry
            {
                ItemId = id,
                GlossaryId = glossaryId,
                GlossaryName = (after ?? before)?.Name,
                Action = action,
                Source = GlossaryHistorySources.Save,
                OperationId = "op-" + id,
                UserId = userId,
                CreateDate = _t0.AddMinutes(minute),
                VersionBefore = before?.Version,
                VersionAfter = after?.Version,
                Before = before,
                After = after,
                ChangedFields = changes.Select(c => c.Field).ToList(),
                StatusBefore = GlossaryHistoryDiff.EffectiveStatus(before?.ToEntity()),
                StatusAfter = GlossaryHistoryDiff.EffectiveStatus(after?.ToEntity())
            };
        }

        /// <summary>
        /// g1: created as draft by u1, German changed by u2, approved by u3 (Dana), German changed again by u2.
        /// g2: created approved by a deleted user, then deleted by the system.
        /// </summary>
        private async Task SeedAsync()
        {
            var draft1 = Snapshot("Workspace", GlossaryStatus.Draft, "Arbeitsplatz");
            var draft2 = Snapshot("Workspace", GlossaryStatus.Draft, "Arbeitsbereich");
            var approved = Snapshot("Workspace", GlossaryStatus.Approved, "Arbeitsbereich");
            var approved2 = Snapshot("Workspace", GlossaryStatus.Approved, "Arbeitsraum");
            var other = Snapshot("Legacy", GlossaryStatus.Approved, "Alt");
            await Entries(_databaseA).InsertManyAsync(new[]
            {
                Entry("h1", "g1", 1, GlossaryHistoryActions.Created, "u1", null, draft1),
                Entry("h2", "g1", 2, GlossaryHistoryActions.Updated, "u2", draft1, draft2),
                Entry("h3", "g1", 3, GlossaryHistoryActions.Updated, "u3", draft2, approved),
                Entry("h4", "g1", 4, GlossaryHistoryActions.Updated, "u2", approved, approved2),
                Entry("h5", "g2", 5, GlossaryHistoryActions.Created, "gone", null, other),
                Entry("h6", "g2", 6, GlossaryHistoryActions.Deleted, null, other, null),
            });
            await _client.GetDatabase(_rootDatabase).GetCollection<User>("Users").InsertManyAsync(new[]
            {
                new User { ItemId = "u1", Email = "u1@example.com" },
                new User { ItemId = "u2", FirstName = "Sam", LastName = "Lee" },
                new User { ItemId = "u3", FirstName = "Dana", LastName = "Rai" },
            });
        }

        private static GlossaryHistoryQuery Query(GetGlossaryHistoryRequest request)
        {
            request.Validate(out var query).Should().BeEmpty();
            return query!;
        }

        [Fact]
        public async Task H9_one_terms_history_is_newest_first_paged_with_user_names_and_changes()
        {
            await SeedAsync();

            var first = await _service.GetHistoryAsync(Query(new GetGlossaryHistoryRequest { GlossaryId = "g1", PageSize = 3 }));
            var second = await _service.GetHistoryAsync(Query(new GetGlossaryHistoryRequest { GlossaryId = "g1", PageSize = 3, PageNumber = 1 }));

            first.TotalCount.Should().Be(4);
            first.Items.Select(i => i.ItemId).Should().Equal("h4", "h3", "h2");
            second.Items.Select(i => i.ItemId).Should().Equal("h1");
            var h2 = first.Items.Single(i => i.ItemId == "h2");
            h2.Action.Should().Be("updated");
            h2.Source.Should().Be("save");
            h2.UserName.Should().Be("Sam Lee");
            h2.IsRestorable.Should().BeTrue();
            h2.Changes.Should().ContainSingle().Which.Should().BeEquivalentTo(new GlossaryHistoryChange
            {
                Field = "translations.de-DE.value",
                Before = new[] { "Arbeitsplatz" },
                After = new[] { "Arbeitsbereich" }
            });
            second.Items.Single().UserName.Should().Be("u1@example.com");
            second.Items.Single().Changes.Should().OnlyContain(c => c.Before.Count == 0);
        }

        [Fact]
        public async Task H10_the_project_history_includes_deleted_terms_and_combines_filters()
        {
            await SeedAsync();

            (await _service.GetHistoryAsync(Query(new GetGlossaryHistoryRequest()))).TotalCount.Should().Be(6);

            var deleted = await _service.GetHistoryAsync(Query(new GetGlossaryHistoryRequest { Actions = new List<string> { "DELETED" } }));
            deleted.Items.Should().ContainSingle().Which.Should().Match<GlossaryHistoryItem>(i =>
                i.ItemId == "h6" && i.Action == "deleted" && !i.IsRestorable && i.UserName == "System" && i.Changes.All(c => c.After.Count == 0));

            var byUser = await _service.GetHistoryAsync(Query(new GetGlossaryHistoryRequest { UserId = "u2", From = _t0.AddMinutes(3), To = _t0.AddMinutes(4) }));
            byUser.Items.Select(i => i.ItemId).Should().Equal("h4");

            var statuses = await _service.GetHistoryAsync(Query(new GetGlossaryHistoryRequest { StatusChangesOnly = true }));
            statuses.Items.Select(i => i.ItemId).Should().Equal("h6", "h5", "h3", "h1");
        }

        [Fact]
        public async Task Example3_H11_status_changes_of_a_term_and_its_last_approval()
        {
            await SeedAsync();

            var result = await _service.GetHistoryAsync(Query(new GetGlossaryHistoryRequest { GlossaryId = "g1", StatusChangesOnly = true }));

            result.TotalCount.Should().Be(2);
            result.LastApproval.Should().BeEquivalentTo(new GlossaryApproval { UserId = "u3", UserName = "Dana Rai", Date = _t0.AddMinutes(3), HistoryItemId = "h3" });
        }

        [Fact]
        public async Task A_term_created_approved_has_its_creation_as_last_approval_and_the_project_query_has_none()
        {
            await SeedAsync();

            (await _service.GetHistoryAsync(Query(new GetGlossaryHistoryRequest { GlossaryId = "g2" }))).LastApproval!.HistoryItemId.Should().Be("h5");
            (await _service.GetHistoryAsync(Query(new GetGlossaryHistoryRequest()))).LastApproval.Should().BeNull();
        }

        [Fact]
        public async Task C14_an_unknown_user_shows_the_user_id_and_no_user_shows_System()
        {
            await SeedAsync();

            var result = await _service.GetHistoryAsync(Query(new GetGlossaryHistoryRequest { GlossaryId = "g2" }));

            result.Items.Select(i => i.UserName).Should().Equal("System", "gone");
        }

        [Fact]
        public async Task Example6_a_term_without_history_returns_an_empty_page()
        {
            var result = await _service.GetHistoryAsync(Query(new GetGlossaryHistoryRequest { GlossaryId = "g-none" }));

            result.TotalCount.Should().Be(0);
            result.Items.Should().BeEmpty();
            result.LastApproval.Should().BeNull();
        }

        [Fact]
        public async Task C5_another_tenants_entry_is_not_found_and_reads_stay_in_the_tenant()
        {
            await SeedAsync();

            TestBlocksContext.Set(_tenantB);
            (await _repository.GetByIdAsync("h1")).Should().BeNull();
            (await _service.GetHistoryAsync(Query(new GetGlossaryHistoryRequest()))).TotalCount.Should().Be(0);
            var restore = await _service.RestoreAsync(new RestoreGlossaryRequest { HistoryItemId = "h1", Version = 1 });
            restore.Outcome.Should().Be(RestoreGlossaryOutcome.NotFound);
        }

        [Fact]
        public async Task Inserted_entries_are_read_back_with_their_snapshots()
        {
            var entry = Entry("h9", "g1", 9, GlossaryHistoryActions.Restored, "u1", Snapshot("A", GlossaryStatus.Draft, "x"), Snapshot("B", GlossaryStatus.Draft, "y"));
            entry.RestoredFromId = "h1";

            await _repository.InsertAsync(entry);
            await _repository.InsertManyAsync(new[] { Entry("h10", "g1", 10, GlossaryHistoryActions.ModuleAdded, "u1", null, Snapshot("B", GlossaryStatus.Draft, "y")) });

            var read = await _repository.GetByIdAsync("h9");
            read.Should().BeEquivalentTo(entry);
            (await _repository.GetByIdAsync("h10")).Should().NotBeNull();
        }

        [Fact]
        public async Task C13_every_filter_combination_of_History_uses_an_index_scan()
        {
            await SeedAsync();
            var database = _client.GetDatabase(_databaseA);
            await MongoIndexEnsurer.EnsureAsync(database, GlossaryHistoryRepository.CollectionName, GlossaryHistoryRepository.Indexes, NullLogger.Instance);
            (await (await Entries(_databaseA).Indexes.ListAsync()).ToListAsync()).Select(i => i["name"].AsString)
                .Should().Contain(new[] { "ix_glossaryid_createdate", "ix_createdate", "ix_changedfields_createdate", "ix_glossaryid_statusafter" });

            var queries = new List<GlossaryHistoryQuery>();
            foreach (var glossaryId in new[] { null, "g1" })
            foreach (var actions in new[] { null, new[] { GlossaryHistoryActions.Updated } })
            foreach (var userId in new[] { null, "u2" })
            foreach (var statusOnly in new[] { false, true })
            foreach (var range in new[] { false, true })
                queries.Add(new GlossaryHistoryQuery
                {
                    GlossaryId = glossaryId,
                    Actions = actions,
                    UserId = userId,
                    StatusChangesOnly = statusOnly,
                    From = range ? _t0 : null,
                    To = range ? _t0.AddDays(1) : null,
                    PageSize = 20
                });

            foreach (var query in queries)
            {
                var filter = Render(GlossaryHistoryRepository.BuildFilter(query));
                var find = await ExplainAsync(new BsonDocument
                {
                    { "find", GlossaryHistoryRepository.CollectionName },
                    { "filter", filter },
                    { "sort", new BsonDocument { { "CreateDate", -1 }, { "_id", -1 } } },
                    { "limit", query.PageSize }
                });
                var count = await ExplainAsync(new BsonDocument
                {
                    { "aggregate", GlossaryHistoryRepository.CollectionName },
                    { "pipeline", new BsonArray { new BsonDocument("$match", filter), new BsonDocument("$count", "n") } },
                    { "cursor", new BsonDocument() }
                });
                find.Should().Contain("IXSCAN").And.NotContain("COLLSCAN", "find {0}", filter);
                count.Should().NotContain("COLLSCAN", "count {0}", filter);
            }

            var approval = await ExplainAsync(new BsonDocument
            {
                { "find", GlossaryHistoryRepository.CollectionName },
                { "filter", new BsonDocument { { "GlossaryId", "g1" }, { "StatusAfter", "approved" }, { "StatusBefore", new BsonDocument("$ne", "approved") } } },
                { "sort", new BsonDocument("CreateDate", -1) },
                { "limit", 1 }
            });
            approval.Should().Contain("IXSCAN").And.NotContain("COLLSCAN");
        }

        private static BsonDocument Render(FilterDefinition<GlossaryHistoryEntry> filter) =>
            filter.Render(new RenderArgs<GlossaryHistoryEntry>(BsonSerializer.LookupSerializer<GlossaryHistoryEntry>(), BsonSerializer.SerializerRegistry));

        private async Task<string> ExplainAsync(BsonDocument command)
        {
            var explained = await _client.GetDatabase(_databaseA).RunCommandAsync<BsonDocument>(new BsonDocument
            {
                { "explain", command },
                { "verbosity", "queryPlanner" }
            });
            var winning = new List<BsonValue>();
            CollectWinningPlans(explained, winning);
            winning.Should().NotBeEmpty();
            return new BsonArray(winning).ToJson();
        }

        /// <summary>Every <c>winningPlan</c> in an explain output (find, or each aggregation cursor stage).</summary>
        private static void CollectWinningPlans(BsonValue value, List<BsonValue> found)
        {
            if (value is BsonDocument document)
            {
                foreach (var element in document)
                {
                    if (element.Name == "winningPlan") found.Add(element.Value);
                    else CollectWinningPlans(element.Value, found);
                }
            }
            else if (value is BsonArray array)
            {
                foreach (var item in array) CollectWinningPlans(item, found);
            }
        }
    }
}
