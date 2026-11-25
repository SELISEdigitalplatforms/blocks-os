using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Xunit;

namespace Localization.DomainService.Tests.Repositories
{
    /// <summary>SPEC4 repository contracts visible without a database: the guarded write model and the batch totals.</summary>
    public class KeyRepositorySpec4Tests
    {
        private static readonly DateTime _readTime = new(2026, 11, 20, 10, 0, 0, 250, DateTimeKind.Utc);
        private static readonly DateTime _writeTime = new(2026, 11, 25, 8, 0, 0, 123, DateTimeKind.Utc);

        private static string Render(FilterDefinition<BlocksLanguageKey> filter) =>
            filter.Render(new RenderArgs<BlocksLanguageKey>(BsonSerializer.LookupSerializer<BlocksLanguageKey>(), BsonSerializer.SerializerRegistry)).ToJson();

        private static BsonValue Render(UpdateDefinition<BlocksLanguageKey> update) =>
            update.Render(new RenderArgs<BlocksLanguageKey>(BsonSerializer.LookupSerializer<BlocksLanguageKey>(), BsonSerializer.SerializerRegistry));

        private static TranslatedKeyWrite Write(params string[] violationCultures) => new(new BlocksLanguageKey
        {
            ItemId = "k1",
            KeyName = "stale-name",
            ModuleId = "stale-module",
            IsPartiallyTranslated = true,
            Resources = new[] { new Resource { Culture = "de-DE", Value = "$Speichern" } },
            GlossaryViolations = new List<KeyGlossaryViolation>
            {
                new() { Culture = "de-DE", GlossaryId = "g-de" },
                new() { Culture = "fr-FR", GlossaryId = "g-fr" }
            }
        }, _readTime, violationCultures);

        [Fact]
        public void C1_C2_the_write_is_guarded_by_the_read_timestamp_and_never_inserts()
        {
            var model = KeyRepository.BuildTranslatedKeyWriteModel(Write(), _writeTime);

            model.IsUpsert.Should().BeFalse();
            Render(model.Filter).Should().Be(Render(KeyRepository.BuildUnchangedKeyFilter("k1", _readTime)));
            Render(model.Filter).Should().Contain("LastUpdateDate").And.Contain("k1");
        }

        [Fact]
        public void A5_without_violation_cultures_only_resources_partial_flag_and_LastUpdateDate_are_set()
        {
            var update = Render(KeyRepository.BuildTranslatedKeyWriteModel(Write(), _writeTime).Update).AsBsonDocument;

            update.Names.Should().Equal("$set");
            update["$set"].AsBsonDocument.Names.Should().BeEquivalentTo("Resources", "IsPartiallyTranslated", "LastUpdateDate");
            update["$set"]["LastUpdateDate"].ToUniversalTime().Should().Be(_writeTime);
        }

        [Fact]
        public void C11_with_violation_cultures_a_one_stage_pipeline_sets_literals_and_replaces_only_those_cultures()
        {
            var model = KeyRepository.BuildTranslatedKeyWriteModel(Write("de-DE"), _writeTime);

            var pipeline = Render(model.Update).AsBsonArray;
            var set = pipeline.Should().ContainSingle().Subject.AsBsonDocument["$set"].AsBsonDocument;
            set.Names.Should().BeEquivalentTo("Resources", "IsPartiallyTranslated", "LastUpdateDate", "GlossaryViolations");
            set.Names.Should().NotContain(new[] { "ModuleId", "KeyName" });
            set["Resources"]["$literal"][0]["Value"].AsString.Should().Be("$Speichern");
            set["LastUpdateDate"]["$literal"].ToUniversalTime().Should().Be(_writeTime);
            var concat = set["GlossaryViolations"]["$concatArrays"].AsBsonArray;
            concat[0]["$filter"]["cond"].ToJson().Should().Contain("de-DE");
            concat[1]["$literal"].AsBsonArray.Select(v => v["GlossaryId"].AsString).Should().Equal("g-de");
            model.IsUpsert.Should().BeFalse();
        }

        [Fact]
        public void The_write_time_is_truncated_to_whole_milliseconds_in_UTC()
        {
            var value = new DateTime(2026, 11, 25, 8, 0, 0, DateTimeKind.Utc).AddTicks(1_234_567);

            var truncated = KeyRepository.TruncateToMilliseconds(value);

            truncated.Kind.Should().Be(DateTimeKind.Utc);
            truncated.Should().Be(new DateTime(2026, 11, 25, 8, 0, 0, 123, DateTimeKind.Utc));
        }

        [Fact]
        public void H10_progress_sums_the_skipped_and_not_translated_counts_of_each_batch_entry()
        {
            var doc = BsonDocument.Parse("{ _id: 'op', Batches: { b0: { Succeeded: true, Skipped: 0, NotTranslated: 1 }, b1: { Succeeded: true, Skipped: 2, NotTranslated: 0 }, b2: { Succeeded: false, Skipped: 1, NotTranslated: 3 } } }");

            KeyRepository.ReadBulkTranslateProgress(doc).Should().Be(new BulkTranslateProgress(3, 1, false, 3, 4));
        }

        [Fact]
        public void H10_entries_written_before_SPEC4_add_no_counts()
        {
            var doc = BsonDocument.Parse("{ _id: 'op', Done: 1, Batches: { b1: { Succeeded: true }, b2: { Succeeded: true, Skipped: 2 } } }");

            KeyRepository.ReadBulkTranslateProgress(doc).Should().Be(new BulkTranslateProgress(3, 0, false, 2, 0));
        }

        [Fact]
        public void The_run_result_failure_has_no_counts()
        {
            TranslationRunResult.Failed().Should().Be(new TranslationRunResult(false, 0, 0, null));
            TranslationRunResult.Failed("en-US").SourceLanguage.Should().Be("en-US");
        }
    }
}
