using FluentAssertions;
using FluentValidation;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Services.UilmStorage;
using Localization.DomainService.Tests.Shared;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using BlocksLanguageModule = Localization.DomainService.Repositories.BlocksLanguageModule;
using KeyModel = Localization.DomainService.Services.Key;
using ModuleModel = Localization.DomainService.Services.Module;

namespace Localization.DomainService.Tests
{
    /// <summary>
    /// Module delete and TagGlossary around the published-file cleanup (spec 6.3, 6.6): the cleanup after the delete,
    /// the rounds for keys saved during the delete, and the module check of TagGlossary (H1, H2, H11, H12, C1, C8, C9, C10).
    /// </summary>
    public class ModuleManagementServiceCleanupTests
    {
        private readonly Mock<IModuleRepository> _modules = new();
        private readonly Mock<IKeyRepository> _keys = new();
        private readonly Mock<IGlossaryRepository> _glossaries = new();
        private readonly Mock<IGlossaryChangeNotifier> _notifier = new();
        private readonly Mock<IUilmPublishedFileCleaner> _cleaner = new();
        private readonly Mock<ILogger<ModuleManagementService>> _logger = new();
        private readonly List<string> _calls = new();
        private readonly ModuleManagementService _service;

        public ModuleManagementServiceCleanupTests()
        {
            TestBlocksContext.Set("mod-tenant");
            _logger.Setup(l => l.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
            _glossaries.Setup(g => g.GetByModuleIdAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync(new List<Glossary>());
            _modules.Setup(m => m.DeleteAsync(It.IsAny<string>())).Callback(() => _calls.Add("delete-module")).Returns(Task.CompletedTask);
            _cleaner.Setup(c => c.RemoveModuleAsync(It.IsAny<string>(), It.IsAny<DateTime>()))
                .Callback(() => _calls.Add("cleanup"))
                .ReturnsAsync(new UilmCleanupResult(21, 21, 0));
            _keys.Setup(k => k.GetKeysByKeyNamesAsync(It.IsAny<string[]>(), It.IsAny<string>())).ReturnsAsync(new List<KeyModel>());
            _keys.Setup(k => k.MoveKeysAsync(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<string>())).Callback(() => _calls.Add("move")).Returns(Task.CompletedTask);
            _keys.Setup(k => k.DeleteKeysAsync(It.IsAny<IReadOnlyCollection<string>>())).Callback(() => _calls.Add("delete-keys")).Returns(Task.CompletedTask);

            _service = new ModuleManagementService(Mock.Of<IValidator<ModuleModel>>(), _modules.Object, _logger.Object, _glossaries.Object,
                _keys.Object, Mock.Of<IKeyTimelineRepository>(), _notifier.Object, publishedFileCleaner: _cleaner.Object);
        }

        private void ModuleExists(string id, string name) =>
            _modules.Setup(m => m.GetByIdAsync(id)).ReturnsAsync(new BlocksLanguageModule { ItemId = id, ModuleName = name });

        private void KeysInModule(string moduleId, params string[] keyNames) =>
            _keys.Setup(k => k.GetUilmResourceKeys(It.IsAny<System.Linq.Expressions.Expression<Func<BlocksLanguageKey, bool>>>(), It.IsAny<string>()))
                .ReturnsAsync(() => keyNames.Select(n => new BlocksLanguageKey { ItemId = "id-" + n, KeyName = n, ModuleId = moduleId }).ToList());

        private void HasKeys(params bool[] rounds)
        {
            var sequence = _keys.SetupSequence(k => k.HasKeysInModuleAsync("m1"));
            foreach (var hasKeys in rounds) sequence = sequence.ReturnsAsync(hasKeys);
        }

        private void VerifyNoCleanup() =>
            _cleaner.Verify(c => c.RemoveModuleAsync(It.IsAny<string>(), It.IsAny<DateTime>()), Times.Never);

        // ---- Cleanup after the delete (H1, H2, C1) ----

        [Fact]
        public async Task Delete_EmptyModule_RemovesItsPublishedFiles_AfterTheModuleIsDeleted_H1()
        {
            ModuleExists("m1", "Checkout");
            HasKeys(false);
            var before = DateTime.UtcNow;

            var result = await _service.DeleteModuleAsync(new DeleteModuleRequest { ItemId = "m1" });

            result.IsSuccess.Should().BeTrue();
            result.Errors.Should().BeNullOrEmpty();
            _calls.Should().Equal("delete-module", "cleanup");
            _cleaner.Verify(c => c.RemoveModuleAsync("Checkout", It.Is<DateTime>(t => t >= before && t <= DateTime.UtcNow)), Times.Once);
        }

        [Fact]
        public async Task Delete_WithDeleteKeys_RemovesThePublishedFiles_H1()
        {
            ModuleExists("m1", "Checkout");
            KeysInModule("m1", "a", "b");
            HasKeys(false);

            (await _service.DeleteModuleAsync(new DeleteModuleRequest { ItemId = "m1", DeleteKeys = true })).IsSuccess.Should().BeTrue();

            _calls.Should().Equal("delete-keys", "delete-module", "cleanup");
            _cleaner.Verify(c => c.RemoveModuleAsync("Checkout", It.IsAny<DateTime>()), Times.Once);
        }

        [Fact]
        public async Task Delete_MovingKeys_RemovesOnlyTheSourceModulesFiles_H2()
        {
            ModuleExists("m1", "Source");
            ModuleExists("m2", "Target");
            KeysInModule("m1", "a");
            HasKeys(false);

            (await _service.DeleteModuleAsync(new DeleteModuleRequest { ItemId = "m1", TargetModuleId = "m2" })).IsSuccess.Should().BeTrue();

            _cleaner.Verify(c => c.RemoveModuleAsync("Source", It.IsAny<DateTime>()), Times.Once);
            _cleaner.Verify(c => c.RemoveModuleAsync("Target", It.IsAny<DateTime>()), Times.Never);
        }

        [Fact]
        public async Task Delete_WhenTheCleanupThrows_StillSucceeds_AndLogsOneErrorWithTheModuleId_C1()
        {
            ModuleExists("m\r\n1", "Checkout");
            _keys.Setup(k => k.HasKeysInModuleAsync("m\r\n1")).ReturnsAsync(false);
            _cleaner.Setup(c => c.RemoveModuleAsync(It.IsAny<string>(), It.IsAny<DateTime>())).ThrowsAsync(new InvalidOperationException("db down"));

            var result = await _service.DeleteModuleAsync(new DeleteModuleRequest { ItemId = "m\r\n1" });

            result.IsSuccess.Should().BeTrue();
            _logger.VerifyLog(LogLevel.Error, "Module m1 was deleted, but its published files were not removed");
        }

        [Fact]
        public async Task Delete_WithoutACleaner_StillDeletes()
        {
            ModuleExists("m1", "Checkout");
            HasKeys(false);
            var service = new ModuleManagementService(Mock.Of<IValidator<ModuleModel>>(), _modules.Object, _logger.Object, _glossaries.Object,
                _keys.Object, Mock.Of<IKeyTimelineRepository>());

            (await service.DeleteModuleAsync(new DeleteModuleRequest { ItemId = "m1" })).IsSuccess.Should().BeTrue();

            _modules.Verify(m => m.DeleteAsync("m1"), Times.Once);
        }

        // ---- Rounds (H12, C9) ----

        [Fact]
        public async Task Delete_MovingKeys_AKeySavedDuringRoundOne_IsMovedInRoundTwo_ThenTheModuleIsDeleted_H12()
        {
            ModuleExists("m1", "Source");
            ModuleExists("m2", "Target");
            KeysInModule("m1", "a");
            HasKeys(true, false);

            var result = await _service.DeleteModuleAsync(new DeleteModuleRequest { ItemId = "m1", TargetModuleId = "m2" });

            result.IsSuccess.Should().BeTrue();
            _calls.Should().Equal("move", "move", "delete-module", "cleanup");
            _modules.Verify(m => m.GetByIdAsync("m2"), Times.Once, "the target is read once, not per round");
        }

        [Fact]
        public async Task Delete_WithDeleteKeys_KeysSavedDuringTwoRounds_AreDeletedInRoundThree_H12()
        {
            ModuleExists("m1", "Checkout");
            KeysInModule("m1", "a");
            HasKeys(true, true, false);

            (await _service.DeleteModuleAsync(new DeleteModuleRequest { ItemId = "m1", DeleteKeys = true })).IsSuccess.Should().BeTrue();

            _calls.Should().Equal("delete-keys", "delete-keys", "delete-keys", "delete-module", "cleanup");
        }

        [Fact]
        public async Task Delete_WithDeleteKeys_KeysStillPresentAfterRoundThree_KeepsModuleTagsAndFiles_C9()
        {
            ModuleExists("m1", "Checkout");
            KeysInModule("m1", "a");
            HasKeys(true, true, true, false);

            var result = await _service.DeleteModuleAsync(new DeleteModuleRequest { ItemId = "m1", DeleteKeys = true });

            result.IsSuccess.Should().BeFalse();
            result.Errors.Should().Equal(new Dictionary<string, string> { { "ItemId", ModuleManagementService.KeysAddedDuringDeleteMessage } });
            _calls.Should().Equal("delete-keys", "delete-keys", "delete-keys");
            _modules.Verify(m => m.DeleteAsync(It.IsAny<string>()), Times.Never);
            _glossaries.Verify(g => g.UpdateModuleTagsAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<IReadOnlyCollection<string>>()), Times.Never);
            VerifyNoCleanup();
        }

        [Fact]
        public async Task Delete_MovingKeys_AConflictInALaterRound_ReturnsTheTargetError_AndKeepsTheModule()
        {
            ModuleExists("m1", "Source");
            ModuleExists("m2", "Target");
            KeysInModule("m1", "a");
            HasKeys(true);
            _keys.SetupSequence(k => k.GetKeysByKeyNamesAsync(It.IsAny<string[]>(), "m2"))
                .ReturnsAsync(new List<KeyModel>())
                .ReturnsAsync(new List<KeyModel> { new() { ItemId = "t-a", KeyName = "a", ModuleId = "m2" } });

            var result = await _service.DeleteModuleAsync(new DeleteModuleRequest { ItemId = "m1", TargetModuleId = "m2" });

            result.IsSuccess.Should().BeFalse();
            result.Errors.Should().ContainKey("TargetModuleId").WhoseValue.Should().StartWith("Keys with these names already exist in Target: a.");
            _calls.Should().Equal("move");
            VerifyNoCleanup();
        }

        [Fact]
        public async Task Delete_WithoutAnOption_AnyKey_RefusesWithTheExistingMessage_InOneRound()
        {
            ModuleExists("m1", "Checkout");
            HasKeys(true);

            var result = await _service.DeleteModuleAsync(new DeleteModuleRequest { ItemId = "m1" });

            result.Errors.Should().ContainKey("ItemId").WhoseValue.Should().Be(ModuleManagementService.ModuleHasKeysMessage);
            _keys.Verify(k => k.HasKeysInModuleAsync("m1"), Times.Once);
            VerifyNoCleanup();
        }

        // ---- Refusals remove no file (C8) ----

        public static TheoryData<string, DeleteModuleRequest> Refusals => new()
        {
            { "blank id", new DeleteModuleRequest { ItemId = " " } },
            { "both options", new DeleteModuleRequest { ItemId = "m1", TargetModuleId = "m2", DeleteKeys = true } },
            { "same target", new DeleteModuleRequest { ItemId = "m1", TargetModuleId = "m1" } },
            { "module not found", new DeleteModuleRequest { ItemId = "missing" } },
            { "target not found", new DeleteModuleRequest { ItemId = "m1", TargetModuleId = "missing" } }
        };

        [Theory]
        [MemberData(nameof(Refusals))]
        public async Task Delete_Refused_RemovesNoFile_C8(string reason, DeleteModuleRequest request)
        {
            _ = reason;
            ModuleExists("m1", "Checkout");

            var result = await _service.DeleteModuleAsync(request);

            result.IsSuccess.Should().BeFalse();
            _modules.Verify(m => m.DeleteAsync(It.IsAny<string>()), Times.Never);
            VerifyNoCleanup();
        }

        // ---- TagGlossary (H11, C10) ----

        [Fact]
        public async Task TagGlossary_UnknownModule_IsRefused_WithoutTouchingGlossariesOrTheNotifier_C10()
        {
            var result = await _service.TagGlossaryAsync(new TagGlossaryRequest { ModuleId = "nope", GlossaryIds = new List<string> { "g1" } });

            result.IsSuccess.Should().BeFalse();
            result.Errors.Should().Equal(new Dictionary<string, string> { { "ModuleId", "Module not found" } });
            _glossaries.Verify(g => g.GetByModuleIdAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            _glossaries.Verify(g => g.GetByIdsAsync(It.IsAny<List<string>>()), Times.Never);
            _glossaries.Verify(g => g.UpdateModuleTagsAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<IReadOnlyCollection<string>>()), Times.Never);
            _notifier.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task TagGlossary_ExistingModule_TagsAsBefore_H11()
        {
            ModuleExists("m1", "Checkout");
            _glossaries.Setup(g => g.GetByIdsAsync(It.IsAny<List<string>>()))
                .ReturnsAsync(new List<Glossary> { new() { ItemId = "g1", Name = "Term", ModuleIds = new List<string>() } });

            var result = await _service.TagGlossaryAsync(new TagGlossaryRequest { ModuleId = "m1", GlossaryIds = new List<string> { "g1" } });

            result.IsSuccess.Should().BeTrue();
            _glossaries.Verify(g => g.UpdateModuleTagsAsync("m1",
                It.Is<IReadOnlyCollection<string>>(add => add.SequenceEqual(new[] { "g1" })),
                It.Is<IReadOnlyCollection<string>>(remove => remove.Count == 0)), Times.Once);
            _notifier.Verify(n => n.NotifyAsync("mod-tenant", It.Is<IReadOnlyCollection<string>>(ids => ids.SequenceEqual(new[] { "g1" }))), Times.Once);
        }
    }
}
