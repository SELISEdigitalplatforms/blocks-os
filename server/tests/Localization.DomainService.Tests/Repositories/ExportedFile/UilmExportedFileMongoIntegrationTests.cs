using Blocks.Genesis;
using FluentAssertions;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Tests.Shared;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using Xunit;

namespace Localization.DomainService.Tests.Repositories.ExportedFile
{
    /// <summary>
    /// SPEC23 §6.2-§6.3 against real MongoDB (EphemeralMongo through Blocks.TestSupport, or BLOCKS_TEST_MONGO_URI):
    /// the export history's status filter, effective status, conditional finish, indexes and tenant isolation,
    /// and the projected key read the export writes from.
    /// </summary>
    public sealed class UilmExportedFileMongoIntegrationTests : IDisposable
    {
        private readonly MongoClient _client;
        private readonly string _tenantA = "spec23-a-" + Guid.NewGuid().ToString("N");
        private readonly string _tenantB = "spec23-b-" + Guid.NewGuid().ToString("N");
        private readonly IMongoDatabase _databaseA;
        private readonly IMongoDatabase _databaseB;
        private readonly Mock<IDbContextProvider> _provider = new();

        public UilmExportedFileMongoIntegrationTests()
        {
            TestBlocksContext.Set(_tenantA);
            _client = new MongoClient(Blocks.TestSupport.MongoIntegrationFixture.ConnectionString);
            _databaseA = _client.GetDatabase("blocks_" + _tenantA);
            _databaseB = _client.GetDatabase("blocks_" + _tenantB);
            _databaseA.RunCommand<BsonDocument>(new BsonDocument("ping", 1));
            _provider.Setup(x => x.GetDatabase(_tenantA)).Returns(_databaseA);
            _provider.Setup(x => x.GetDatabase(_tenantB)).Returns(_databaseB);
        }

        public void Dispose()
        {
            _client.DropDatabase(_databaseA.DatabaseNamespace.DatabaseName);
            _client.DropDatabase(_databaseB.DatabaseNamespace.DatabaseName);
            _client.Dispose();
        }

        private KeyRepository Repo() => new(_provider.Object);

        private IMongoCollection<BsonDocument> Raw(IMongoDatabase database) => database.GetCollection<BsonDocument>("UilmExportedFiles");

        /// <summary>Writes the three rows of SPEC23 example 6, plus a timed-out one.</summary>
        private async Task SeedExample6()
        {
            var now = DateTime.UtcNow;
            await Raw(_databaseA).InsertManyAsync(
            [
                // A row from before the status existed: only the four original fields.
                new BsonDocument { ["_id"] = "old", ["FileName"] = "uilm_json_20261101000000.json", ["CreateDate"] = now.AddDays(-30), ["CreatedBy"] = "u" },
                new BsonDocument { ["_id"] = "running", ["FileName"] = "uilm_csv_20261202090000.csv", ["CreateDate"] = now.AddMinutes(-1), ["CreatedBy"] = "u", ["Status"] = "InProgress" },
                new BsonDocument { ["_id"] = "failed", ["FileName"] = "uilm_xlsx_20261202080000.xlsx", ["CreateDate"] = now.AddMinutes(-5), ["CreatedBy"] = "u", ["Status"] = "Failed", ["ErrorCode"] = "XLSX_CELL_TOO_LONG" },
                new BsonDocument { ["_id"] = "stale", ["FileName"] = "uilm_csv_20261202060000.csv", ["CreateDate"] = now.AddMinutes(-90), ["CreatedBy"] = "u", ["Status"] = "InProgress" },
            ]);
        }

        [Fact]
        public async Task H10_Example6_without_statuses_only_ready_rows_are_listed_including_old_rows()
        {
            await SeedExample6();

            var result = await Repo().GetUilmExportedFilesAsync(new GetUilmExportedFilesRequest { PageNumber = 0, PageSize = 20 });

            result.TotalCount.Should().Be(1);
            var row = result.UilmExportedFiles.Should().ContainSingle().Subject;
            row.FileId.Should().Be("old");
            row.Status.Should().Be("Ready");
            row.FileName.Should().Be("uilm_json_20261101000000.json");
            row.OutputType.Should().BeNull();
        }

        [Fact]
        public async Task H11_with_all_statuses_every_row_is_listed_newest_first_with_effective_statuses()
        {
            await SeedExample6();

            var result = await Repo().GetUilmExportedFilesAsync(new GetUilmExportedFilesRequest
            {
                PageNumber = 0, PageSize = 20, Statuses = ["InProgress", "Ready", "Failed"]
            });

            result.TotalCount.Should().Be(4);
            result.UilmExportedFiles.Select(f => (f.FileId, f.Status)).Should().Equal(
                ("running", "InProgress"), ("failed", "Failed"), ("stale", "Failed"), ("old", "Ready"));
        }

        [Fact]
        public async Task C11_a_stale_in_progress_row_is_listed_and_filtered_as_timed_out_without_being_rewritten()
        {
            await SeedExample6();

            var inProgress = await Repo().GetUilmExportedFilesAsync(new GetUilmExportedFilesRequest { PageSize = 20, Statuses = ["InProgress"] });
            var failed = await Repo().GetUilmExportedFilesAsync(new GetUilmExportedFilesRequest { PageSize = 20, Statuses = ["Failed"] });

            inProgress.UilmExportedFiles.Select(f => f.FileId).Should().Equal("running");
            var stale = failed.UilmExportedFiles.Single(f => f.FileId == "stale");
            stale.Status.Should().Be("Failed");
            stale.ErrorCode.Should().Be("EXPORT_TIMED_OUT");
            stale.ErrorMessage.Should().Be("The export did not finish within 60 minutes.");
            var stored = await Raw(_databaseA).Find(new BsonDocument("_id", "stale")).SingleAsync();
            stored["Status"].AsString.Should().Be("InProgress");
            stored.Contains("ErrorCode").Should().BeFalse();
        }

        [Fact]
        public async Task C15_pages_are_at_most_100_rows()
        {
            var now = DateTime.UtcNow;
            await Raw(_databaseA).InsertManyAsync(Enumerable.Range(0, 105).Select(i =>
                new BsonDocument { ["_id"] = $"f{i}", ["FileName"] = $"uilm_json_{i}.json", ["CreateDate"] = now.AddSeconds(-i), ["CreatedBy"] = "u", ["Status"] = "Ready" }));

            var result = await Repo().GetUilmExportedFilesAsync(new GetUilmExportedFilesRequest { PageNumber = 0, PageSize = 500 });

            result.TotalCount.Should().Be(105);
            result.UilmExportedFiles.Should().HaveCount(100);
        }

        [Fact]
        public async Task Search_and_date_filters_still_combine_with_the_status_filter()
        {
            await SeedExample6();

            var result = await Repo().GetUilmExportedFilesAsync(new GetUilmExportedFilesRequest
            {
                PageSize = 20, SearchText = "csv", Statuses = ["InProgress", "Failed", "Ready"],
                CreateDateRange = new DateRange { StartDate = DateTime.UtcNow.AddMinutes(-10) }
            });

            result.UilmExportedFiles.Select(f => f.FileId).Should().Equal("running");
        }

        [Fact]
        public async Task C10_finish_only_changes_an_export_still_in_progress()
        {
            var repo = Repo();
            var record = new UilmExportedFile
            {
                FileId = "f1", FileName = "uilm_csv_1.csv", CreateDate = DateTime.UtcNow, CreatedBy = "u",
                Status = UilmExportStatus.InProgress, OutputType = "Csv", ModuleIds = [], Languages = ["de-DE"], IgnoredLanguages = ["it-IT"],
            };
            await repo.SaveUilmExportedFileAsync(record);

            var ready = new UilmExportedFile
            {
                FileId = "f1", FileName = "uilm_csv_1.csv", CreatedBy = "u", Status = UilmExportStatus.Ready,
                KeyCount = 2, SizeBytes = 120, CompletedAt = DateTime.UtcNow,
            };
            (await repo.FinishUilmExportedFileAsync(ready)).Should().BeTrue();

            var failedLater = new UilmExportedFile
            {
                FileId = "f1", FileName = "uilm_csv_1.csv", CreatedBy = "u", Status = UilmExportStatus.Failed,
                ErrorCode = "INTERNAL_ERROR", CompletedAt = DateTime.UtcNow,
            };
            (await repo.FinishUilmExportedFileAsync(failedLater)).Should().BeFalse();
            (await repo.FinishUilmExportedFileAsync(new UilmExportedFile { FileId = "missing", FileName = "x", CreatedBy = "u", Status = "Ready" })).Should().BeFalse();

            var stored = await repo.GetUilmExportedFileAsync("f1");
            stored!.Status.Should().Be("Ready");
            stored.KeyCount.Should().Be(2);
            stored.SizeBytes.Should().Be(120);
            stored.ErrorCode.Should().BeNull();
            stored.Languages.Should().Equal("de-DE");
            stored.IgnoredLanguages.Should().Equal("it-IT");
        }

        [Fact]
        public async Task C14_records_of_another_tenant_are_neither_listed_nor_read()
        {
            await SeedExample6();
            TestBlocksContext.Set(_tenantB);

            var repo = Repo();
            (await repo.GetUilmExportedFileAsync("old")).Should().BeNull();
            (await repo.GetUilmExportedFilesAsync(new GetUilmExportedFilesRequest { PageSize = 20, Statuses = ["InProgress", "Ready", "Failed"] }))
                .TotalCount.Should().Be(0);
        }

        [Fact]
        public async Task The_history_indexes_are_created_once_and_idempotently()
        {
            var repo = Repo();
            await repo.SaveUilmExportedFileAsync(new UilmExportedFile { FileId = "f1", FileName = "a", CreatedBy = "u", Status = "Ready" });
            await repo.GetUilmExportedFilesAsync(new GetUilmExportedFilesRequest { PageSize = 10 });
            // The ensurer runs in the background once per database; wait for it, then create the same indexes again.
            var collection = _databaseA.GetCollection<UilmExportedFile>("UilmExportedFiles");
            List<string> names = [];
            for (var i = 0; i < 50 && names.Count < 3; i++)
            {
                names = (await (await collection.Indexes.ListAsync()).ToListAsync()).Select(d => d["name"].AsString).ToList();
                if (names.Count < 3) await Task.Delay(100);
            }
            names.Should().Contain(["CreateDate_-1", "Status_1_CreateDate_-1"]);

            await collection.Indexes.CreateManyAsync(
            [
                new CreateIndexModel<UilmExportedFile>(Builders<UilmExportedFile>.IndexKeys.Descending(x => x.CreateDate)),
                new CreateIndexModel<UilmExportedFile>(Builders<UilmExportedFile>.IndexKeys.Ascending(x => x.Status).Descending(x => x.CreateDate)),
            ]);
            (await (await collection.Indexes.ListAsync()).ToListAsync()).Should().HaveCount(3);
        }

        // ---- the key read the export writes from ----

        private async Task SeedKeys()
        {
            var keys = _databaseA.GetCollection<BsonDocument>("BlocksLanguageKeys");
            var day = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
            await keys.InsertManyAsync(
            [
                new BsonDocument
                {
                    ["_id"] = "k1", ["ModuleId"] = "m1", ["KeyName"] = "A", ["TenantId"] = "t", ["IsPartiallyTranslated"] = true,
                    ["LastUpdateDate"] = day, ["Context"] = "ctx", ["Routes"] = new BsonArray { "/a" },
                    ["Resources"] = new BsonArray { new BsonDocument { ["Value"] = "a", ["Culture"] = "en-US", ["CharacterLength"] = 1 } },
                    ["GlossaryViolations"] = new BsonArray { new BsonDocument("Culture", "en-US") },
                    ["GlossaryIds"] = new BsonArray { "g1" },
                },
                new BsonDocument { ["_id"] = "k2", ["ModuleId"] = "m2", ["KeyName"] = "B", ["LastUpdateDate"] = day.AddDays(1), ["Resources"] = BsonNull.Value },
                new BsonDocument { ["_id"] = "k3", ["ModuleId"] = "m1", ["KeyName"] = "C", ["LastUpdateDate"] = day.AddDays(2) },
            ]);
        }

        [Fact]
        public async Task The_export_read_returns_only_the_fields_a_file_needs()
        {
            await SeedKeys();

            var keys = await Repo().GetUilmResourceKeysForExportAsync(null, null, null);

            keys.Select(k => k.ItemId).Should().BeEquivalentTo("k1", "k2", "k3");
            var k1 = keys.Single(k => k.ItemId == "k1");
            k1.KeyName.Should().Be("A");
            k1.IsPartiallyTranslated.Should().BeTrue();
            k1.Context.Should().Be("ctx");
            k1.Routes.Should().Equal("/a");
            k1.Resources.Should().ContainSingle().Which.CharacterLength.Should().Be(1);
            k1.GlossaryViolations.Should().BeNull();
            k1.GlossaryIds.Should().BeNull();
            keys.Single(k => k.ItemId == "k2").Resources.Should().BeNull();
        }

        [Fact]
        public async Task H7_the_export_read_filters_by_module_and_an_inclusive_date_range()
        {
            await SeedKeys();
            var day = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

            (await Repo().GetUilmResourceKeysForExportAsync(["m1"], null, null)).Select(k => k.ItemId).Should().BeEquivalentTo("k1", "k3");
            (await Repo().GetUilmResourceKeysForExportAsync([], day, day.AddDays(1))).Select(k => k.ItemId).Should().BeEquivalentTo("k1", "k2");
            (await Repo().GetUilmResourceKeysForExportAsync(["m1"], day.AddDays(1), null)).Select(k => k.ItemId).Should().Equal("k3");
            (await Repo().GetUilmResourceKeysForExportAsync(["unknown"], null, null)).Should().BeEmpty();
        }
    }
}
