#pragma warning disable CA1861 // Test code: inline arrays keep each case readable; they run once.
using Blocks.TestSupport;
using FluentAssertions;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using TestBlocksContext = Localization.DomainService.Tests.Shared.TestBlocksContext;

namespace Localization.DomainService.Tests.Services.Glossary
{
    /// <summary>SPEC40 6.3: the field diff of a history entry, and the entries the recorder writes (H2–H4, C1, C3).</summary>
    public sealed class GlossaryHistoryRecorderTests
    {
        private readonly Mock<IGlossaryHistoryRepository> _repository = new();
        private readonly RecordingLogger<GlossaryHistoryRecorder> _logger = new();
        private readonly List<GlossaryHistoryEntry> _inserted = new();
        private readonly GlossaryHistoryRecorder _recorder;

        public GlossaryHistoryRecorderTests()
        {
            TestBlocksContext.Set("tenant-h", "user-h");
            _repository.Setup(r => r.InsertAsync(It.IsAny<GlossaryHistoryEntry>()))
                .Callback<GlossaryHistoryEntry>(_inserted.Add).Returns(Task.CompletedTask);
            _repository.Setup(r => r.InsertManyAsync(It.IsAny<IReadOnlyCollection<GlossaryHistoryEntry>>()))
                .Callback<IReadOnlyCollection<GlossaryHistoryEntry>>(_inserted.AddRange).Returns(Task.CompletedTask);
            _recorder = new GlossaryHistoryRecorder(_repository.Object, _logger);
        }

        private static BlocksGlossary Term(Action<BlocksGlossary>? change = null)
        {
            var glossary = new BlocksGlossary
            {
                ItemId = "g1",
                Name = "Workspace",
                Language = "en-US",
                Type = "Noun",
                Context = "A shared area",
                AdditionalNote = "internal",
                IsGlobal = true,
                ModuleIds = new List<string>(),
                Version = 4,
                SchemaVersion = 2,
                Rule = GlossaryRule.Translate,
                CaseSensitive = false,
                Variants = new List<string> { "Work space", "WS" },
                Translations = new List<GlossaryTranslation>
                {
                    new() { Language = "de-DE", Value = "Arbeitsplatz", ForbiddenValues = new List<string> { "Werkraum", "Bereich" } }
                },
                Status = GlossaryStatus.Draft,
                PartOfSpeech = "noun",
                UsageExamples = new List<string> { "Open the workspace", "Share a workspace" }
            };
            change?.Invoke(glossary);
            return glossary;
        }

        private static List<string> Fields(BlocksGlossary? before, BlocksGlossary? after) =>
            GlossaryHistoryDiff.Diff(before, after).Select(c => c.Field).ToList();

        [Theory]
        [InlineData("name")]
        [InlineData("rule")]
        [InlineData("status")]
        [InlineData("caseSensitive")]
        [InlineData("variants")]
        [InlineData("translations.de-DE.value")]
        [InlineData("translations.de-DE.forbiddenValues")]
        [InlineData("definition")]
        [InlineData("internalNote")]
        [InlineData("partOfSpeech")]
        [InlineData("usageExamples")]
        [InlineData("type")]
        [InlineData("language")]
        [InlineData("scope")]
        [InlineData("modules")]
        public void Each_field_change_is_reported_under_its_field_id_alone(string field)
        {
            Action<BlocksGlossary> change = field switch
            {
                "name" => g => g.Name = "Workplace",
                "rule" => g => g.Rule = GlossaryRule.Keep,
                "status" => g => g.Status = GlossaryStatus.Approved,
                "caseSensitive" => g => g.CaseSensitive = true,
                "variants" => g => g.Variants = new List<string> { "WS" },
                "translations.de-DE.value" => g => g.Translations![0].Value = "Arbeitsbereich",
                "translations.de-DE.forbiddenValues" => g => g.Translations![0].ForbiddenValues = new List<string> { "Werkraum" },
                "definition" => g => g.Context = "Another area",
                "internalNote" => g => g.AdditionalNote = "changed",
                "partOfSpeech" => g => g.PartOfSpeech = "verb",
                "usageExamples" => g => g.UsageExamples = new List<string> { "Open the workspace" },
                "type" => g => g.Type = "Brand",
                "language" => g => g.Language = "en-GB",
                "scope" => g => g.IsGlobal = false,
                "modules" => g => g.ModuleIds = new List<string> { "m1" },
                _ => throw new ArgumentOutOfRangeException(nameof(field))
            };

            Fields(Term(), Term(change)).Should().Equal(field);
        }

        [Fact]
        public void Values_are_string_arrays_with_booleans_as_text_and_empty_values_as_empty_arrays()
        {
            var changes = GlossaryHistoryDiff.Diff(Term(), Term(g => { g.CaseSensitive = true; g.PartOfSpeech = null; }));

            changes.Should().ContainSingle(c => c.Field == "caseSensitive").Which.Should().Match<GlossaryFieldChange>(c =>
                c.Before.SequenceEqual(new[] { "false" }) && c.After.SequenceEqual(new[] { "true" }));
            changes.Should().ContainSingle(c => c.Field == "partOfSpeech").Which.After.Should().BeEmpty();
        }

        [Fact]
        public void Variants_forbidden_values_and_modules_ignore_order_but_usage_examples_do_not()
        {
            var reordered = Term(g =>
            {
                g.Variants = new List<string> { "WS", "Work space" };
                g.Translations![0].ForbiddenValues = new List<string> { "Bereich", "Werkraum" };
                g.ModuleIds = new List<string>();
            });
            Fields(Term(), reordered).Should().BeEmpty();

            Fields(Term(), Term(g => g.UsageExamples = new List<string> { "Share a workspace", "Open the workspace" }))
                .Should().Equal("usageExamples");
        }

        [Fact]
        public void A_legacy_document_is_compared_by_its_effective_values_so_migration_shows_no_change()
        {
            var legacy = new BlocksGlossary
            {
                ItemId = "g1",
                Name = "Blocks",
                Context = "The platform ⟦rule: keep⟧",
                AdditionalNote = "@@glossary-meta:v1@@{\"rule\":\"keep\",\"caseSensitive\":true,\"variants\":[\"BLOCKS\"],\"translations\":{},\"forbidden\":{},\"note\":\"brand\"}",
                SchemaVersion = 0,
                IsGlobal = true
            };
            var migrated = new BlocksGlossary
            {
                ItemId = "g1",
                Name = "Blocks",
                Context = "The platform",
                AdditionalNote = "brand",
                SchemaVersion = 2,
                Rule = GlossaryRule.Keep,
                CaseSensitive = true,
                Variants = new List<string> { "BLOCKS" },
                Translations = new List<GlossaryTranslation>(),
                Status = GlossaryStatus.Approved,
                IsGlobal = true,
                NormalizedName = "blocks",
                Version = 7
            };

            Fields(legacy, migrated).Should().BeEmpty();
        }

        [Fact]
        public void A_created_term_lists_every_set_field_with_empty_before_values()
        {
            var changes = GlossaryHistoryDiff.Diff(null, Term());

            changes.Should().OnlyContain(c => c.Before.Count == 0 && c.After.Count > 0);
            changes.Select(c => c.Field).Should().Contain(new[] { "name", "rule", "status", "translations.de-DE.value", "scope" })
                .And.NotContain("modules");
        }

        [Fact]
        public async Task H2_H3_an_update_writes_one_entry_with_exactly_the_changed_fields_and_both_versions()
        {
            var before = Term();
            var after = Term(g => { g.Version = 5; g.Translations![0].Value = "Arbeitsbereich"; g.Rule = GlossaryRule.Keep; });

            await _recorder.RecordSaveAsync(before, after, new GlossaryChangeOrigin(GlossaryHistorySources.Save, "op-1"));

            var entry = _inserted.Should().ContainSingle().Subject;
            entry.Action.Should().Be(GlossaryHistoryActions.Updated);
            entry.Source.Should().Be(GlossaryHistorySources.Save);
            entry.OperationId.Should().Be("op-1");
            entry.UserId.Should().Be("user-h");
            entry.GlossaryId.Should().Be("g1");
            entry.VersionBefore.Should().Be(4);
            entry.VersionAfter.Should().Be(5);
            entry.ChangedFields.Should().Equal("rule", "translations.de-DE.value");
            entry.Before!.Translations![0].Value.Should().Be("Arbeitsplatz");
            entry.After!.Translations![0].Value.Should().Be("Arbeitsbereich");
            entry.CreateDate.Kind.Should().Be(DateTimeKind.Utc);
        }

        [Fact]
        public async Task H4_a_status_change_stores_lower_case_effective_statuses()
        {
            await _recorder.RecordSaveAsync(Term(), Term(g => g.Status = GlossaryStatus.Approved), GlossaryChangeOrigin.NewSave());

            var entry = _inserted.Single();
            entry.StatusBefore.Should().Be("draft");
            entry.StatusAfter.Should().Be("approved");
            entry.ChangedFields.Should().Contain("status");
        }

        [Fact]
        public async Task C3_a_save_that_changes_only_version_audit_fields_normalized_name_or_schema_writes_nothing()
        {
            var after = Term(g =>
            {
                g.Version = 5;
                g.LastUpdateDate = DateTime.UtcNow;
                g.LastUpdatedBy = "someone";
                g.NormalizedName = "workspace";
            });

            await _recorder.RecordSaveAsync(Term(), after, GlossaryChangeOrigin.NewSave());

            _repository.Verify(r => r.InsertAsync(It.IsAny<GlossaryHistoryEntry>()), Times.Never);
        }

        [Fact]
        public async Task C1_a_failed_insert_is_logged_once_without_term_values_and_not_thrown()
        {
            _repository.Setup(r => r.InsertAsync(It.IsAny<GlossaryHistoryEntry>())).ThrowsAsync(new TimeoutException("timeout"));

            var act = () => _recorder.RecordSaveAsync(Term(), Term(g => g.Name = "Secret term"), new GlossaryChangeOrigin(GlossaryHistorySources.Save, "op-9"));

            await act.Should().NotThrowAsync();
            var entry = _logger.Entries.Should().ContainSingle().Subject;
            entry.Level.Should().Be(LogLevel.Error);
            entry.Message.Should().Be("Glossary history not recorded for glossary g1, action Updated, operation op-9");
            entry.Message.Should().NotContain("Secret term").And.NotContain("Workspace");
        }

        [Fact]
        public async Task A_delete_entry_keeps_the_stored_term_and_the_untagged_key_count()
        {
            await _recorder.RecordDeleteAsync(Term(), 12, "op-d");

            var entry = _inserted.Single();
            entry.Action.Should().Be(GlossaryHistoryActions.Deleted);
            entry.Source.Should().Be(GlossaryHistorySources.Delete);
            entry.GlossaryName.Should().Be("Workspace");
            entry.Before.Should().NotBeNull();
            entry.After.Should().BeNull();
            entry.VersionAfter.Should().BeNull();
            entry.StatusAfter.Should().BeNull();
            entry.AffectedKeyCount.Should().Be(12);
        }

        [Fact]
        public async Task A_restore_entry_names_the_entry_it_restored()
        {
            await _recorder.RecordSaveAsync(Term(), Term(g => g.Name = "Old"), GlossaryChangeOrigin.NewRestore(), "h7");

            var entry = _inserted.Single();
            entry.Action.Should().Be(GlossaryHistoryActions.Restored);
            entry.Source.Should().Be(GlossaryHistorySources.Restore);
            entry.RestoredFromId.Should().Be("h7");
        }

        [Fact]
        public async Task Module_changes_write_one_entry_per_changed_glossary_with_one_operation_id()
        {
            var before = new[] { Term(g => g.ItemId = "g1"), Term(g => { g.ItemId = "g2"; g.ModuleIds = new List<string> { "m1" }; }), Term(g => { g.ItemId = "g3"; g.ModuleIds = new List<string> { "m1" }; }) };
            var after = new[] { Term(g => { g.ItemId = "g1"; g.ModuleIds = new List<string> { "m1" }; }), Term(g => g.ItemId = "g2"), Term(g => { g.ItemId = "g3"; g.ModuleIds = new List<string> { "m1" }; }) };

            await _recorder.RecordModuleChangesAsync("m1", before, after, GlossaryHistorySources.ModuleTagging, "op-t");

            _inserted.Select(e => (e.GlossaryId, e.Action)).Should().BeEquivalentTo(new[]
            {
                ("g1", GlossaryHistoryActions.ModuleAdded),
                ("g2", GlossaryHistoryActions.ModuleRemoved)
            });
            _inserted.Should().OnlyContain(e => e.OperationId == "op-t" && e.ModuleId == "m1"
                && e.Source == GlossaryHistorySources.ModuleTagging && e.ChangedFields.SequenceEqual(new[] { "modules" }));
        }
    }
}
