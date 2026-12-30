using Blocks.TestSupport;
using FluentAssertions;
using FluentValidation;
using FluentValidation.Results;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Tests.Shared;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using GlossaryModel = Localization.DomainService.Services.Glossary;
using TestBlocksContext = Localization.DomainService.Tests.Shared.TestBlocksContext;

namespace Localization.DomainService.Tests.Services.Glossary
{
    /// <summary>SPEC40: what the glossary saves, deletes and restores record (H1, H5, H12–H14, C1, C2, C4–C10, C15).</summary>
    public sealed class GlossaryManagementServiceHistoryTests
    {
        private const string VersionMessage = "This glossary was changed by someone else. Reload and try again.";

        private readonly Mock<IValidator<GlossaryModel>> _validator = new();
        private readonly Mock<IGlossaryRepository> _glossaries = new();
        private readonly Mock<IKeyRepository> _keys = new();
        private readonly Mock<IGlossaryMatcherCache> _matcherCache = new();
        private readonly Mock<IGlossaryRecheckService> _recheck = new();
        private readonly Mock<IGlossaryHistoryRepository> _history = new();
        private readonly RecordingLogger<GlossaryHistoryRecorder> _historyLogger = new();
        private readonly List<GlossaryHistoryEntry> _entries = new();
        private readonly List<BlocksGlossary> _replaced = new();
        private readonly GlossaryManagementService _service;
        private readonly GlossaryHistoryService _historyService;

        public GlossaryManagementServiceHistoryTests()
        {
            TestBlocksContext.Set("tenant-h", "user-1");
            _validator.Setup(v => v.ValidateAsync(It.IsAny<GlossaryModel>(), default)).ReturnsAsync(new ValidationResult());
            _glossaries.Setup(r => r.GetAllEntitiesAsync(It.IsAny<string>())).ReturnsAsync(new List<BlocksGlossary>());
            _glossaries.Setup(r => r.InsertAsync(It.IsAny<BlocksGlossary>())).Returns(Task.CompletedTask);
            _glossaries.Setup(r => r.ReplaceAsync(It.IsAny<BlocksGlossary>(), It.IsAny<int?>()))
                .Callback<BlocksGlossary, int?>((g, _) => _replaced.Add(g)).ReturnsAsync(true);
            _history.Setup(r => r.InsertAsync(It.IsAny<GlossaryHistoryEntry>()))
                .Callback<GlossaryHistoryEntry>(_entries.Add).Returns(Task.CompletedTask);

            _service = Service(_matcherCache.Object, _recheck.Object);
            _historyService = new GlossaryHistoryService(_history.Object, _glossaries.Object, _service);
        }

        private GlossaryManagementService Service(IGlossaryMatcherCache? matcherCache, IGlossaryRecheckService? recheck) =>
            new(_validator.Object, Mock.Of<ILogger<GlossaryManagementService>>(), _glossaries.Object, _keys.Object,
                matcherCache, recheck, new GlossaryHistoryRecorder(_history.Object, _historyLogger));

        private static BlocksGlossary Stored(Action<BlocksGlossary>? change = null)
        {
            var glossary = new BlocksGlossary
            {
                ItemId = "g1",
                TenantId = "tenant-h",
                Name = "Workspace",
                Context = "A shared area",
                AdditionalNote = "note",
                IsGlobal = false,
                ModuleIds = new List<string> { "m-now" },
                Version = 5,
                SchemaVersion = 2,
                Rule = GlossaryRule.Translate,
                CaseSensitive = false,
                Variants = new List<string>(),
                Translations = new List<GlossaryTranslation> { new() { Language = "de-DE", Value = "Arbeitsbereich" } },
                Status = GlossaryStatus.Approved
            };
            change?.Invoke(glossary);
            return glossary;
        }

        private void SetupStored(BlocksGlossary stored) =>
            _glossaries.Setup(r => r.GetStoredByIdAsync(stored.ItemId)).ReturnsAsync(stored);

        private static GlossaryHistoryEntry Entry(GlossarySnapshot? after, string action = GlossaryHistoryActions.Updated) => new()
        {
            ItemId = "h7",
            GlossaryId = "g1",
            Action = action,
            Source = GlossaryHistorySources.Save,
            OperationId = "op-old",
            After = after,
            ChangedFields = new List<string> { "translations.de-DE.value" }
        };

        private void SetupEntry(GlossaryHistoryEntry? entry) =>
            _history.Setup(r => r.GetByIdAsync("h7")).ReturnsAsync(entry);

        private void VerifyNoWriteAndNoEntry()
        {
            _glossaries.Verify(r => r.ReplaceAsync(It.IsAny<BlocksGlossary>(), It.IsAny<int?>()), Times.Never);
            _glossaries.Verify(r => r.InsertAsync(It.IsAny<BlocksGlossary>()), Times.Never);
            _history.Verify(r => r.InsertAsync(It.IsAny<GlossaryHistoryEntry>()), Times.Never);
        }

        [Fact]
        public async Task H1_a_create_records_one_Created_entry_with_the_stored_document()
        {
            BlocksGlossary? inserted = null;
            _glossaries.Setup(r => r.InsertAsync(It.IsAny<BlocksGlossary>())).Callback<BlocksGlossary>(g => inserted = g).Returns(Task.CompletedTask);

            var result = await _service.SaveGlossaryAsync(new GlossaryModel { Name = "Workspace", Status = "draft" });

            result.Success.Should().BeTrue();
            var entry = _entries.Should().ContainSingle().Subject;
            entry.Action.Should().Be(GlossaryHistoryActions.Created);
            entry.Source.Should().Be(GlossaryHistorySources.Save);
            entry.GlossaryId.Should().Be(inserted!.ItemId);
            entry.Before.Should().BeNull();
            entry.VersionBefore.Should().BeNull();
            entry.VersionAfter.Should().Be(1);
            entry.After.Should().BeEquivalentTo(GlossarySnapshot.From(inserted));
            entry.UserId.Should().Be("user-1");
            entry.StatusAfter.Should().Be("draft");
            Guid.TryParse(entry.OperationId, out _).Should().BeTrue();
        }

        [Fact]
        public async Task A_save_with_an_origin_records_that_source_and_operation()
        {
            SetupStored(Stored());

            await _service.SaveGlossaryAsync(new GlossaryModel { ItemId = "g1", Name = "Workplace" }, new GlossaryChangeOrigin(GlossaryHistorySources.Import, "job-1"));

            _entries.Single().Should().Match<GlossaryHistoryEntry>(e =>
                e.Source == GlossaryHistorySources.Import && e.OperationId == "job-1" && e.Action == GlossaryHistoryActions.Updated);
        }

        [Fact]
        public async Task Example2_a_save_that_matches_the_stored_values_bumps_the_version_but_records_nothing()
        {
            SetupStored(Stored());

            var result = await _service.SaveGlossaryAsync(new GlossaryModel
            {
                ItemId = "g1",
                Version = 5,
                Name = "Workspace",
                Context = "A shared area",
                AdditionalNote = "note",
                ModuleIds = new List<string> { "m-now" },
                Translations = new List<GlossaryTranslationDto> { new() { Language = "de-DE", Value = "Arbeitsbereich" } }
            });

            result.Success.Should().BeTrue();
            _replaced.Single().Version.Should().Be(6);
            _history.Verify(r => r.InsertAsync(It.IsAny<GlossaryHistoryEntry>()), Times.Never);
        }

        [Fact]
        public async Task C1_a_failed_history_insert_keeps_the_save_and_its_success_response()
        {
            SetupStored(Stored());
            _history.Setup(r => r.InsertAsync(It.IsAny<GlossaryHistoryEntry>())).ThrowsAsync(new TimeoutException("db"));

            var result = await _service.SaveGlossaryAsync(new GlossaryModel { ItemId = "g1", Name = "Workplace" });

            result.Success.Should().BeTrue();
            _replaced.Should().ContainSingle();
            _historyLogger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error && e.Message.Contains("glossary g1, action Updated", StringComparison.Ordinal));
            _matcherCache.Verify(c => c.Invalidate("tenant-h"), Times.Once);
        }

        [Fact]
        public async Task C2_a_save_refused_by_validation_records_nothing()
        {
            _validator.Setup(v => v.ValidateAsync(It.IsAny<GlossaryModel>(), default))
                .ReturnsAsync(new ValidationResult(new[] { new ValidationFailure("Name", "Name is required.") }));

            (await _service.SaveGlossaryAsync(new GlossaryModel { Name = "" })).Success.Should().BeFalse();

            VerifyNoWriteAndNoEntry();
        }

        [Fact]
        public async Task C2_a_version_conflict_or_a_missing_term_records_nothing()
        {
            SetupStored(Stored());

            (await _service.SaveGlossaryAsync(new GlossaryModel { ItemId = "g1", Name = "X", Version = 3 })).Success.Should().BeFalse();
            (await _service.SaveGlossaryAsync(new GlossaryModel { ItemId = "missing", Name = "X" })).Success.Should().BeFalse();

            VerifyNoWriteAndNoEntry();
        }

        [Fact]
        public async Task C2_a_lost_versioned_replace_a_duplicate_name_or_an_unexpected_error_records_nothing()
        {
            SetupStored(Stored());
            _glossaries.SetupSequence(r => r.ReplaceAsync(It.IsAny<BlocksGlossary>(), It.IsAny<int?>()))
                .ReturnsAsync(false)
                .ThrowsAsync(MongoExceptionFactory.DuplicateKeyWrite())
                .ThrowsAsync(new TimeoutException("db"));

            for (var i = 0; i < 3; i++)
                (await _service.SaveGlossaryAsync(new GlossaryModel { ItemId = "g1", Name = "Workplace", Version = 5 })).Success.Should().BeFalse();

            _history.Verify(r => r.InsertAsync(It.IsAny<GlossaryHistoryEntry>()), Times.Never);
        }

        [Fact]
        public async Task C2_a_same_term_conflict_records_nothing()
        {
            _glossaries.Setup(r => r.GetAllEntitiesAsync(It.IsAny<string>()))
                .ReturnsAsync(new List<BlocksGlossary> { Stored(g => { g.ItemId = "other"; g.Name = "Work Place"; }) });

            (await _service.SaveGlossaryAsync(new GlossaryModel { Name = "WorkPlace" })).Success.Should().BeFalse();

            VerifyNoWriteAndNoEntry();
        }

        [Fact]
        public async Task H5_a_delete_records_the_stored_term_and_every_untagged_key_late_tags_included()
        {
            SetupStored(Stored());
            _keys.SetupSequence(k => k.RemoveGlossaryIdFromKeysAsync("g1")).ReturnsAsync(1000).ReturnsAsync(2);

            var result = await _service.DeleteGlossaryAsync(new DeleteGlossaryRequest { ItemId = "g1" });

            result.IsSuccess.Should().BeTrue();
            var entry = _entries.Should().ContainSingle().Subject;
            entry.Action.Should().Be(GlossaryHistoryActions.Deleted);
            entry.Source.Should().Be(GlossaryHistorySources.Delete);
            entry.GlossaryName.Should().Be("Workspace");
            entry.Before.Should().BeEquivalentTo(GlossarySnapshot.From(Stored()));
            entry.After.Should().BeNull();
            entry.AffectedKeyCount.Should().Be(1002);
        }

        [Fact]
        public async Task C1_a_delete_whose_history_insert_fails_still_succeeds()
        {
            SetupStored(Stored());
            _history.Setup(r => r.InsertAsync(It.IsAny<GlossaryHistoryEntry>())).ThrowsAsync(new TimeoutException("db"));

            (await _service.DeleteGlossaryAsync(new DeleteGlossaryRequest { ItemId = "g1" })).IsSuccess.Should().BeTrue();

            _glossaries.Verify(r => r.DeleteAsync("g1"), Times.Once);
        }

        [Fact]
        public async Task C4_a_delete_that_fails_at_the_untag_or_the_delete_step_records_nothing()
        {
            SetupStored(Stored());
            _keys.SetupSequence(k => k.RemoveGlossaryIdFromKeysAsync("g1")).ThrowsAsync(new TimeoutException("db")).ReturnsAsync(3);
            _glossaries.Setup(r => r.DeleteAsync("g1")).ThrowsAsync(new TimeoutException("db"));

            (await _service.DeleteGlossaryAsync(new DeleteGlossaryRequest { ItemId = "g1" })).IsSuccess.Should().BeFalse();
            (await _service.DeleteGlossaryAsync(new DeleteGlossaryRequest { ItemId = "g1" })).IsSuccess.Should().BeFalse();

            _history.Verify(r => r.InsertAsync(It.IsAny<GlossaryHistoryEntry>()), Times.Never);
        }

        [Fact]
        public async Task H12_H13_a_restore_sets_the_snapshot_values_keeps_scope_and_modules_and_records_a_Restored_entry()
        {
            SetupStored(Stored());
            var old = Stored(g =>
            {
                g.Version = 3;
                g.Name = "Work area";
                g.Translations = new List<GlossaryTranslation> { new() { Language = "de-DE", Value = "Arbeitsplatz" } };
                g.Variants = new List<string> { "WA" };
                g.Status = GlossaryStatus.Draft;
                g.IsGlobal = true;
                g.ModuleIds = new List<string> { "m-old" };
                g.PartOfSpeech = "noun";
                g.UsageExamples = new List<string> { "Open the work area" };
            });
            SetupEntry(Entry(GlossarySnapshot.From(old)));

            var result = await _historyService.RestoreAsync(new RestoreGlossaryRequest { HistoryItemId = "h7", Version = 5 });

            result.Outcome.Should().Be(RestoreGlossaryOutcome.Restored);
            var written = _replaced.Should().ContainSingle().Subject;
            written.Version.Should().Be(6);
            written.Name.Should().Be("Work area");
            written.Translations!.Single().Value.Should().Be("Arbeitsplatz");
            written.Variants.Should().Equal("WA");
            written.Status.Should().Be(GlossaryStatus.Draft);
            written.PartOfSpeech.Should().Be("noun");
            written.UsageExamples.Should().Equal("Open the work area");
            written.IsGlobal.Should().BeFalse("scope keeps its current value");
            written.ModuleIds.Should().Equal("m-now");
            _glossaries.Verify(r => r.ReplaceAsync(It.IsAny<BlocksGlossary>(), 5), Times.Once);

            var entry = _entries.Should().ContainSingle().Subject;
            entry.Action.Should().Be(GlossaryHistoryActions.Restored);
            entry.Source.Should().Be(GlossaryHistorySources.Restore);
            entry.RestoredFromId.Should().Be("h7");
            entry.OperationId.Should().NotBe("op-old");
            _matcherCache.Verify(c => c.Invalidate("tenant-h"), Times.Once);
            _recheck.Verify(r => r.TriggerAsync(It.Is<IReadOnlyCollection<string>>(ids => ids.Single() == "g1"),
                It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<bool>()), Times.Once);
        }

        [Fact]
        public async Task H14_a_legacy_snapshot_is_restored_as_structured_fields_without_marker_or_track_a_json()
        {
            SetupStored(Stored());
            var legacy = new GlossarySnapshot
            {
                Name = "Blocks",
                Context = "The platform ⟦rule: keep⟧",
                AdditionalNote = "@@glossary-meta:v1@@{\"rule\":\"keep\",\"caseSensitive\":true,\"variants\":[\"BLOCKS\"],\"translations\":{\"de-DE\":\"Blöcke\"},\"forbidden\":{},\"note\":\"brand\"}",
                SchemaVersion = 0,
                Version = 2
            };
            SetupEntry(Entry(legacy));

            (await _historyService.RestoreAsync(new RestoreGlossaryRequest { HistoryItemId = "h7", Version = 5 })).Outcome
                .Should().Be(RestoreGlossaryOutcome.Restored);

            var written = _replaced.Single();
            written.SchemaVersion.Should().Be(2);
            written.Context.Should().Be("The platform");
            written.AdditionalNote.Should().Be("brand");
            written.Rule.Should().Be(GlossaryRule.Keep);
            written.CaseSensitive.Should().BeTrue();
            written.Variants.Should().Equal("BLOCKS");
            written.Translations!.Single().Value.Should().Be("Blöcke");
        }

        [Fact]
        public async Task C5_an_entry_missing_from_the_tenant_is_not_found_and_changes_nothing()
        {
            SetupEntry(null);

            var result = await _historyService.RestoreAsync(new RestoreGlossaryRequest { HistoryItemId = "h7", Version = 5 });

            result.Outcome.Should().Be(RestoreGlossaryOutcome.NotFound);
            result.Errors.Should().Equal(new Dictionary<string, string> { { "HistoryItemId", "History entry not found." } });
            VerifyNoWriteAndNoEntry();
        }

        [Fact]
        public async Task C6_a_Deleted_entry_has_no_version_to_restore()
        {
            SetupStored(Stored());
            SetupEntry(Entry(GlossarySnapshot.From(Stored()), GlossaryHistoryActions.Deleted));

            var result = await _historyService.RestoreAsync(new RestoreGlossaryRequest { HistoryItemId = "h7", Version = 5 });

            result.Outcome.Should().Be(RestoreGlossaryOutcome.Invalid);
            result.Errors.Should().Equal(new Dictionary<string, string> { { "HistoryItemId", "This entry has no version to restore." } });
            VerifyNoWriteAndNoEntry();
        }

        [Fact]
        public async Task C7_a_term_deleted_since_the_entry_cannot_be_restored()
        {
            SetupEntry(Entry(GlossarySnapshot.From(Stored())));

            var result = await _historyService.RestoreAsync(new RestoreGlossaryRequest { HistoryItemId = "h7", Version = 5 });

            result.Errors.Should().Equal(new Dictionary<string, string> { { "ItemId", "Glossary item not found" } });
            VerifyNoWriteAndNoEntry();
        }

        [Fact]
        public async Task C8_a_stale_version_or_a_lost_versioned_replace_is_a_version_conflict()
        {
            SetupStored(Stored());
            SetupEntry(Entry(GlossarySnapshot.From(Stored(g => g.Name = "Old"))));

            var stale = await _historyService.RestoreAsync(new RestoreGlossaryRequest { HistoryItemId = "h7", Version = 3 });
            stale.Errors.Should().Equal(new Dictionary<string, string> { { "Version", VersionMessage } });
            VerifyNoWriteAndNoEntry();

            _glossaries.Setup(r => r.ReplaceAsync(It.IsAny<BlocksGlossary>(), It.IsAny<int?>())).ReturnsAsync(false);
            var lost = await _historyService.RestoreAsync(new RestoreGlossaryRequest { HistoryItemId = "h7", Version = 5 });
            lost.Errors.Should().Equal(new Dictionary<string, string> { { "Version", VersionMessage } });
            _history.Verify(r => r.InsertAsync(It.IsAny<GlossaryHistoryEntry>()), Times.Never);
        }

        [Fact]
        public async Task C9_a_restored_name_used_by_another_term_returns_the_Save_name_error()
        {
            SetupStored(Stored());
            SetupEntry(Entry(GlossarySnapshot.From(Stored(g => g.Name = "Taken"))));
            _validator.Setup(v => v.ValidateAsync(It.IsAny<GlossaryModel>(), default))
                .ReturnsAsync(new ValidationResult(new[] { new ValidationFailure("Name", "Glossary name must be unique.") }));

            var result = await _historyService.RestoreAsync(new RestoreGlossaryRequest { HistoryItemId = "h7", Version = 5 });

            result.Outcome.Should().Be(RestoreGlossaryOutcome.Invalid);
            result.Errors.Should().Equal(new Dictionary<string, string> { { "Name", "Glossary name must be unique." } });
            VerifyNoWriteAndNoEntry();
        }

        [Fact]
        public async Task C10_restoring_values_equal_to_the_current_term_is_refused_without_a_write()
        {
            SetupStored(Stored());
            SetupEntry(Entry(GlossarySnapshot.From(Stored(g => { g.Version = 2; g.IsGlobal = true; g.ModuleIds = new List<string> { "m-old" }; }))));

            var result = await _historyService.RestoreAsync(new RestoreGlossaryRequest { HistoryItemId = "h7", Version = 5 });

            result.Errors.Should().Equal(new Dictionary<string, string> { { "HistoryItemId", "The term already matches this version." } });
            VerifyNoWriteAndNoEntry();
        }

        [Fact]
        public async Task A_restore_request_without_its_fields_is_refused_before_any_read()
        {
            var result = await _historyService.RestoreAsync(new RestoreGlossaryRequest());

            result.Outcome.Should().Be(RestoreGlossaryOutcome.Invalid);
            result.Errors.Keys.Should().BeEquivalentTo("HistoryItemId", "Version");
            _history.Verify(r => r.GetByIdAsync(It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task C15_history_and_restore_work_without_the_enforcement_pipeline()
        {
            // With GlossaryEnforcement:Enabled false the matcher and the re-check do nothing; history never reads the flag.
            var service = Service(null, null);
            var historyService = new GlossaryHistoryService(_history.Object, _glossaries.Object, service);
            SetupStored(Stored());
            SetupEntry(Entry(GlossarySnapshot.From(Stored(g => g.Name = "Old"))));

            (await service.SaveGlossaryAsync(new GlossaryModel { ItemId = "g1", Name = "Workplace" })).Success.Should().BeTrue();
            (await historyService.RestoreAsync(new RestoreGlossaryRequest { HistoryItemId = "h7", Version = 5 })).Outcome
                .Should().Be(RestoreGlossaryOutcome.Restored);

            _entries.Select(e => e.Action).Should().Equal(GlossaryHistoryActions.Updated, GlossaryHistoryActions.Restored);
        }

        [Fact]
        public async Task C9_a_restored_name_that_is_another_terms_spelling_returns_the_Save_same_term_error()
        {
            SetupStored(Stored());
            SetupEntry(Entry(GlossarySnapshot.From(Stored(g => g.Name = "WorkPlace"))));
            _glossaries.Setup(r => r.GetAllEntitiesAsync(It.IsAny<string>()))
                .ReturnsAsync(new List<BlocksGlossary> { Stored(), Stored(g => { g.ItemId = "other"; g.Name = "Work Place"; }) });

            var result = await _historyService.RestoreAsync(new RestoreGlossaryRequest { HistoryItemId = "h7", Version = 5 });

            result.Outcome.Should().Be(RestoreGlossaryOutcome.Invalid);
            result.Errors.Should().Equal(new Dictionary<string, string>
            {
                { "Name", GlossaryManagementService.SameTermMessage("WorkPlace", "Work Place") }
            });
            VerifyNoWriteAndNoEntry();
        }
    }
}
