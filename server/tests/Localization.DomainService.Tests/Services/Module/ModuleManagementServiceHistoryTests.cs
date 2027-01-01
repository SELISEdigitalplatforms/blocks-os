#pragma warning disable CA1861 // Test code: inline arrays keep each case readable; they run once.
using Blocks.TestSupport;
using FluentAssertions;
using FluentValidation;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using GlossaryModel = Localization.DomainService.Services.Glossary;
using ModuleModel = Localization.DomainService.Services.Module;
using TestBlocksContext = Localization.DomainService.Tests.Shared.TestBlocksContext;

namespace Localization.DomainService.Tests
{
    /// <summary>SPEC40: module tagging and module delete record glossary history (H7, H8, C1, C16).</summary>
    public sealed class ModuleManagementServiceHistoryTests
    {
        private readonly Mock<IModuleRepository> _modules = new();
        private readonly Mock<IGlossaryRepository> _glossaries = new();
        private readonly Mock<IKeyRepository> _keys = new();
        private readonly Mock<IGlossaryHistoryRepository> _history = new();
        private readonly List<GlossaryHistoryEntry> _entries = new();
        private readonly Dictionary<string, BlocksGlossary> _store = new(StringComparer.Ordinal);
        private readonly ModuleManagementService _service;

        public ModuleManagementServiceHistoryTests()
        {
            TestBlocksContext.Set("mod-tenant", "user-m");
            _history.Setup(r => r.InsertManyAsync(It.IsAny<IReadOnlyCollection<GlossaryHistoryEntry>>()))
                .Callback<IReadOnlyCollection<GlossaryHistoryEntry>>(_entries.AddRange).Returns(Task.CompletedTask);

            // An in-memory glossary store: reads return copies, the bulk tag update applies $pull / $addToSet.
            _glossaries.Setup(r => r.GetStoredByIdsAsync(It.IsAny<IEnumerable<string>>()))
                .ReturnsAsync((IEnumerable<string> ids) => ids.Where(_store.ContainsKey).Select(id => Copy(_store[id])).ToList());
            _glossaries.Setup(r => r.GetByIdsAsync(It.IsAny<List<string>>()))
                .ReturnsAsync((List<string> ids) => ids.Where(_store.ContainsKey).Select(id => GlossaryMapper.ToDto(_store[id])).ToList());
            _glossaries.Setup(r => r.GetByModuleIdAsync(It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync((string _, string moduleId) => _store.Values.Where(g => g.ModuleIds?.Contains(moduleId) == true).Select(GlossaryMapper.ToDto).ToList());
            _glossaries.Setup(r => r.UpdateModuleTagsAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<IReadOnlyCollection<string>>()))
                .ReturnsAsync((string moduleId, IReadOnlyCollection<string> addTo, IReadOnlyCollection<string> removeFrom) =>
                {
                    foreach (var id in removeFrom) { _store[id].ModuleIds!.Remove(moduleId); _store[id].Version++; }
                    foreach (var id in addTo) { _store[id].ModuleIds!.Add(moduleId); _store[id].Version++; }
                    return addTo.Count + removeFrom.Count;
                });

            // TagGlossary refuses an unknown module; every module id used here exists.
            _modules.Setup(r => r.GetByIdAsync(It.IsAny<string>())).ReturnsAsync((string id) => new BlocksLanguageModule { ItemId = id, ModuleName = id });

            _service = new ModuleManagementService(Mock.Of<IValidator<ModuleModel>>(), _modules.Object,
                Mock.Of<ILogger<ModuleManagementService>>(), _glossaries.Object, _keys.Object, Mock.Of<IKeyTimelineRepository>(),
                glossaryHistoryRecorder: new GlossaryHistoryRecorder(_history.Object, new RecordingLogger<GlossaryHistoryRecorder>()));
        }

        private void Add(string id, params string[] modules) => _store[id] = new BlocksGlossary
        {
            ItemId = id,
            Name = "Term " + id,
            SchemaVersion = 2,
            Version = 1,
            ModuleIds = modules.ToList()
        };

        private static BlocksGlossary Copy(BlocksGlossary g) => GlossarySnapshot.From(g).ToEntity(g.ItemId);

        [Fact]
        public async Task H7_Example7_tagging_records_one_entry_per_changed_glossary_with_one_operation_id()
        {
            Add("g1");
            Add("g2", "m1");
            Add("g3", "m1");

            var result = await _service.TagGlossaryAsync(new TagGlossaryRequest { ModuleId = "m1", GlossaryIds = new List<string> { "g1", "g3" } });

            result.IsSuccess.Should().BeTrue();
            _entries.Select(e => (e.GlossaryId, e.Action)).Should().BeEquivalentTo(new[]
            {
                ("g1", GlossaryHistoryActions.ModuleAdded),
                ("g2", GlossaryHistoryActions.ModuleRemoved)
            });
            _entries.Select(e => e.OperationId).Distinct().Should().ContainSingle();
            _entries.Should().OnlyContain(e => e.Source == GlossaryHistorySources.ModuleTagging && e.ModuleId == "m1"
                && e.ChangedFields.SequenceEqual(new[] { "modules" }) && e.UserId == "user-m");
            _entries.Single(e => e.GlossaryId == "g1").Should().Match<GlossaryHistoryEntry>(e => e.VersionBefore == 1 && e.VersionAfter == 2);
        }

        [Fact]
        public async Task H8_deleting_a_module_records_ModuleRemoved_for_each_glossary_it_was_tagged_on()
        {
            Add("g1", "m1");
            Add("g2", "m1", "m2");
            Add("g3", "m2");
            _modules.Setup(r => r.GetByIdAsync("m1")).ReturnsAsync(new BlocksLanguageModule { ItemId = "m1", ModuleName = "m1" });
            _keys.Setup(r => r.HasKeysInModuleAsync("m1")).ReturnsAsync(false);
            _modules.Setup(r => r.DeleteAsync("m1")).Returns(Task.CompletedTask);

            var result = await _service.DeleteModuleAsync(new DeleteModuleRequest { ItemId = "m1" });

            result.IsSuccess.Should().BeTrue();
            _entries.Select(e => e.GlossaryId).Should().BeEquivalentTo("g1", "g2");
            _entries.Should().OnlyContain(e => e.Action == GlossaryHistoryActions.ModuleRemoved && e.Source == GlossaryHistorySources.ModuleDeleted);
        }

        [Fact]
        public async Task C16_a_glossary_whose_modules_did_not_change_gets_no_entry_even_when_the_update_named_it()
        {
            Add("g1");
            // Another call tagged g1 between this call's reads and its update: g1 already has m1 before the update.
            _glossaries.Setup(r => r.GetByIdsAsync(It.IsAny<List<string>>()))
                .ReturnsAsync(new List<GlossaryModel> { new() { ItemId = "g1", Name = "Term g1", ModuleIds = new List<string>() } });
            _store["g1"].ModuleIds!.Add("m1");
            _glossaries.Setup(r => r.UpdateModuleTagsAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<IReadOnlyCollection<string>>()))
                .ReturnsAsync(0);

            var result = await _service.TagGlossaryAsync(new TagGlossaryRequest { ModuleId = "m1", GlossaryIds = new List<string> { "g1" } });

            result.IsSuccess.Should().BeTrue();
            _history.Verify(r => r.InsertManyAsync(It.IsAny<IReadOnlyCollection<GlossaryHistoryEntry>>()), Times.Never);
        }

        [Fact]
        public async Task C1_a_failed_history_insert_keeps_the_tagging_success()
        {
            Add("g1");
            _history.Setup(r => r.InsertManyAsync(It.IsAny<IReadOnlyCollection<GlossaryHistoryEntry>>())).ThrowsAsync(new TimeoutException("db"));

            var result = await _service.TagGlossaryAsync(new TagGlossaryRequest { ModuleId = "m1", GlossaryIds = new List<string> { "g1" } });

            result.IsSuccess.Should().BeTrue();
            _store["g1"].ModuleIds.Should().Equal("m1");
        }

        [Fact]
        public async Task Without_the_recorder_tagging_makes_no_extra_reads()
        {
            Add("g1");
            var service = new ModuleManagementService(Mock.Of<IValidator<ModuleModel>>(), _modules.Object,
                Mock.Of<ILogger<ModuleManagementService>>(), _glossaries.Object, _keys.Object, Mock.Of<IKeyTimelineRepository>());

            await service.TagGlossaryAsync(new TagGlossaryRequest { ModuleId = "m1", GlossaryIds = new List<string> { "g1" } });

            _glossaries.Verify(r => r.GetStoredByIdsAsync(It.IsAny<IEnumerable<string>>()), Times.Never);
        }

        [Fact]
        public async Task C1_a_failed_history_read_before_the_update_never_blocks_the_tag_change()
        {
            Add("g1");
            _glossaries.Setup(r => r.GetStoredByIdsAsync(It.IsAny<IEnumerable<string>>())).ThrowsAsync(new TimeoutException("db"));

            var result = await _service.TagGlossaryAsync(new TagGlossaryRequest { ModuleId = "m1", GlossaryIds = new List<string> { "g1" } });

            result.IsSuccess.Should().BeTrue();
            _store["g1"].ModuleIds.Should().Equal("m1");
            _glossaries.Verify(r => r.GetStoredByIdsAsync(It.IsAny<IEnumerable<string>>()), Times.Once);
            _history.Verify(r => r.InsertManyAsync(It.IsAny<IReadOnlyCollection<GlossaryHistoryEntry>>()), Times.Never);
        }
    }
}
