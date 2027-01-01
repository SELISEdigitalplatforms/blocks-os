using System.Reflection;
using Blocks.Genesis;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Shared.Events;
using FluentAssertions;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using Moq;
using StorageDriver;
using Xunit;
using Localization.DomainService.Tests.Shared;
using KeyModel = Localization.DomainService.Services.Key;
using KeyTimeline = Localization.DomainService.Services.KeyTimeline;

namespace Localization.DomainService.Tests.Services.Key
{
    /// <summary>
    /// SPEC3: Key/Save and Key/SaveKeys update the key the caller names by ItemId (renames and moves keep the key),
    /// rollback of a renamed key writes by _id, and every save ensures the tenant's unique indexes first.
    /// </summary>
    public class KeyIdentitySaveTests
    {
        private readonly Mock<IKeyRepository> _keys = new();
        private readonly Mock<IKeyTimelineRepository> _timeline = new();
        private readonly Mock<IValidator<KeyModel>> _validator = new();
        private readonly Mock<IMessageClient> _messages = new();
        private readonly Mock<ILocalizationUniquenessRepository> _uniqueness = new();
        private readonly Mock<IModuleManagementService> _modules = new();
        private readonly List<string> _moduleIds = new() { "m1", "m2" };
        private readonly List<GenerateUilmFilesEvent> _sent = new();
        private readonly List<KeyTimeline> _timelines = new();
        private readonly List<string> _order = new();
        private readonly KeyManagementService _service;

        public KeyIdentitySaveTests()
        {
            TestBlocksContext.Set("tenant-1");
            _validator.Setup(v => v.ValidateAsync(It.IsAny<KeyModel>(), It.IsAny<CancellationToken>()))
                .Callback(() => _order.Add("validate"))
                .ReturnsAsync(new ValidationResult());
            _uniqueness.Setup(u => u.EnsureForWriteAsync(It.IsAny<string>(), It.IsAny<TimeSpan>()))
                .Callback(() => _order.Add("ensure"))
                .Returns(Task.CompletedTask);
            _keys.Setup(r => r.GetKeysByIdsAsync(It.IsAny<IReadOnlyCollection<string>>())).ReturnsAsync(new List<BlocksLanguageKey>());
            _keys.Setup(r => r.GetKeysByNameAndModuleAsync(It.IsAny<IReadOnlyCollection<(string KeyName, string ModuleId)>>()))
                .ReturnsAsync(new List<BlocksLanguageKey>());
            _keys.Setup(r => r.BulkSaveKeysAsync(It.IsAny<IReadOnlyList<KeyBulkSave>>())).ReturnsAsync(Array.Empty<KeyBulkSaveError>());
            _keys.Setup(r => r.SaveKeyAsync(It.IsAny<BlocksLanguageKey>())).Callback(() => _order.Add("write")).Returns(Task.CompletedTask);
            _keys.Setup(r => r.ReplaceKeyByIdAsync(It.IsAny<BlocksLanguageKey>(), It.IsAny<bool>())).Callback(() => _order.Add("write")).ReturnsAsync(true);
            _messages.Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<GenerateUilmFilesEvent>>()))
                .Callback((ConsumerMessage<GenerateUilmFilesEvent> m) => _sent.Add(m.Payload))
                .Returns(Task.CompletedTask);
            _timeline.Setup(t => t.SaveKeyTimelineAsync(It.IsAny<KeyTimeline>()))
                .Callback<KeyTimeline>(_timelines.Add)
                .Returns(Task.CompletedTask);
            _modules.Setup(m => m.GetModulesAsync(It.IsAny<string?>()))
                .ReturnsAsync((string? id) => _moduleIds.Where(m => id == null || m == id).Select(m => new BlocksLanguageModule { ItemId = m, ModuleName = m }).ToList());

            var provider = new Mock<IServiceProvider>();
            provider.Setup(p => p.GetService(typeof(ILocalizationUniquenessRepository))).Returns(_uniqueness.Object);

            var storageDriver = new Mock<IStorageDriverService>();
            _service = new KeyManagementService(_keys.Object, _timeline.Object, new Mock<ILanguageFileGenerationHistoryRepository>().Object,
                _validator.Object, new Mock<ILogger<KeyManagementService>>().Object, new Mock<ILanguageManagementService>().Object,
                _modules.Object, _messages.Object, new Mock<IAssistantService>().Object, storageDriver.Object,
                new StorageHelper(new Mock<ILogger<StorageHelper>>().Object, storageDriver.Object), provider.Object,
                new Mock<INotificationService>().Object, new Mock<IGlossaryRepository>().Object);
        }

        private static readonly DateTime Created = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private static BlocksLanguageKey Stored(string id, string name, string module, string german = "OK") => new()
        {
            ItemId = id,
            KeyName = name,
            ModuleId = module,
            TenantId = "tenant-1",
            CreateDate = Created,
            Resources = new[] { new Resource { Culture = "de-DE", Value = german } },
            Routes = new List<string>(),
            GlossaryViolations = new List<KeyGlossaryViolation> { new() { Culture = "de-DE", GlossaryId = "g1", Term = "OK" } },
        };

        private static KeyModel Request(string? id, string name, string module, bool isNew = false, bool publish = false, string german = "Bestätigen") => new()
        {
            ItemId = id,
            KeyName = name,
            ModuleId = module,
            IsNewKey = isNew,
            ShouldPublish = publish,
            Resources = new[] { new Resource { Culture = "de-DE", Value = german } },
            Routes = new List<string>(),
        };

        private void StoreById(params BlocksLanguageKey[] stored) =>
            _keys.Setup(r => r.GetKeysByIdsAsync(It.IsAny<IReadOnlyCollection<string>>()))
                .ReturnsAsync((IReadOnlyCollection<string> ids) => stored.Where(k => ids.Contains(k.ItemId)).ToList());

        private void StoreByName(params BlocksLanguageKey[] stored)
        {
            foreach (var key in stored)
                _keys.Setup(r => r.GetKeyByNameAsync(key.KeyName, key.ModuleId)).ReturnsAsync(key);
            _keys.Setup(r => r.GetKeysByNameAndModuleAsync(It.IsAny<IReadOnlyCollection<(string KeyName, string ModuleId)>>()))
                .ReturnsAsync((IReadOnlyCollection<(string KeyName, string ModuleId)> pairs) =>
                    stored.Where(k => pairs.Contains((k.KeyName, k.ModuleId))).ToList());
        }

        private static MongoWriteException DuplicateKey()
        {
            var writeError = (WriteError)Activator.CreateInstance(
                typeof(WriteError), BindingFlags.NonPublic | BindingFlags.Instance, null,
                [ServerErrorCategory.DuplicateKey, 11000, "E11000 duplicate key error collection: BlocksLanguageKeys", null], null)!;
            var connectionId = new MongoDB.Driver.Core.Connections.ConnectionId(
                new MongoDB.Driver.Core.Servers.ServerId(
                    new MongoDB.Driver.Core.Clusters.ClusterId(), new System.Net.DnsEndPoint("localhost", 27017)));
            return new MongoWriteException(connectionId, writeError, null, null);
        }

        private static void ShouldBeDuplicateFailure(Localization.DomainService.Shared.ApiResponse result)
        {
            result.Success.Should().BeFalse();
            result.ErrorMessage.Should().NotContain("E11000");
            result.ValidationErrors.Should().ContainSingle();
            result.ValidationErrors![0].PropertyName.Should().Be("IsNewKey");
            result.ValidationErrors[0].ErrorMessage.Should().Be(KeyManagementService.DuplicateKeyMessage);
        }

        private List<BlocksLanguageKey> ReplacedById(bool upsert) => _keys.Invocations
            .Where(i => i.Method.Name == nameof(IKeyRepository.ReplaceKeyByIdAsync) && (bool)i.Arguments[1] == upsert)
            .Select(i => (BlocksLanguageKey)i.Arguments[0])
            .ToList();

        private int Calls(string method) => _keys.Invocations.Count(i => i.Method.Name == method);

        // ---- Key/Save ----

        [Fact]
        public async Task Save_rename_by_ItemId_updates_the_key_in_place() // H3, H5, H14
        {
            StoreById(Stored("k1", "btn.ok", "m1"));

            var result = await _service.SaveKeyAsync(Request("k1", "btn.confirm", "m1"));

            result.Success.Should().BeTrue();
            var written = ReplacedById(upsert: true).Should().ContainSingle().Subject;
            written.ItemId.Should().Be("k1");
            written.KeyName.Should().Be("btn.confirm");
            written.CreateDate.Should().Be(Created);
            written.TenantId.Should().Be("tenant-1");
            written.Resources.Single().Value.Should().Be("Bestätigen");
            written.GlossaryViolations.Should().ContainSingle(v => v.GlossaryId == "g1");
            _keys.Verify(r => r.SaveKeyAsync(It.IsAny<BlocksLanguageKey>()), Times.Never);

            var entry = _timelines.Should().ContainSingle().Subject;
            entry.LogFrom.Should().Be(LogFromConstants.KeySave);
            entry.EntityId.Should().Be("k1");
            entry.PreviousData!.KeyName.Should().Be("btn.ok");
            entry.PreviousData.Resources.Single().Value.Should().Be("OK");
            entry.CurrentData!.KeyName.Should().Be("btn.confirm");
            entry.PreviousData.Should().NotBeSameAs(entry.CurrentData);
        }

        [Fact]
        public async Task Save_reads_at_most_one_key_by_id_and_one_by_name() // §5
        {
            StoreById(Stored("k1", "btn.ok", "m1"));

            await _service.SaveKeyAsync(Request("k1", "btn.confirm", "m1"));

            Calls(nameof(IKeyRepository.GetKeysByIdsAsync)).Should().Be(1);
            Calls(nameof(IKeyRepository.GetKeyByNameAsync)).Should().Be(1);
        }

        [Fact]
        public async Task Save_move_publishes_the_new_and_the_previous_module() // H4, H6
        {
            StoreById(Stored("k1", "btn.ok", "m1"));

            var result = await _service.SaveKeyAsync(Request("k1", "btn.ok", "m2", publish: true));

            result.Success.Should().BeTrue();
            var written = ReplacedById(upsert: true).Should().ContainSingle().Subject;
            written.ItemId.Should().Be("k1");
            written.ModuleId.Should().Be("m2");
            _sent.Select(e => e.ModuleId).Should().Equal("m2", "m1");
            _timelines.Should().ContainSingle().Which.PreviousData!.ModuleId.Should().Be("m1");
        }

        [Fact]
        public async Task Save_unchanged_edit_updates_the_key_with_one_publish() // H8
        {
            StoreById(Stored("k1", "btn.ok", "m1"));

            var result = await _service.SaveKeyAsync(Request("k1", "btn.ok", "m1", publish: true));

            result.Success.Should().BeTrue();
            ReplacedById(upsert: true).Should().ContainSingle().Which.Resources.Single().Value.Should().Be("Bestätigen");
            Calls(nameof(IKeyRepository.GetKeyByNameAsync)).Should().Be(0, "an unchanged pair needs no collision check");
            _sent.Select(e => e.ModuleId).Should().Equal("m1");
            _timelines.Should().ContainSingle().Which.LogFrom.Should().Be(LogFromConstants.KeySave);
        }

        [Fact]
        public async Task Save_new_key_inserts_with_a_new_id_and_a_create_entry() // H9
        {
            var result = await _service.SaveKeyAsync(Request("", "btn.new", "m1", isNew: true));

            result.Success.Should().BeTrue();
            // Insert-only: written by its fresh _id, never through the name-filtered upsert that could overwrite a row.
            var written = ReplacedById(upsert: true).Should().ContainSingle().Subject;
            Guid.TryParse(written.ItemId, out _).Should().BeTrue();
            written.KeyName.Should().Be("btn.new");
            _keys.Verify(r => r.SaveKeyAsync(It.IsAny<BlocksLanguageKey>()), Times.Never);
            _timelines.Should().ContainSingle().Which.LogFrom.Should().Be(LogFromConstants.KeyCreate);
        }

        [Fact]
        public async Task Save_rename_onto_a_pair_another_key_holds_is_refused() // C4 (read check)
        {
            StoreById(Stored("k1", "btn.ok", "m1"));
            StoreByName(Stored("k2", "btn.cancel", "m1"));

            var result = await _service.SaveKeyAsync(Request("k1", "btn.cancel", "m1"));

            ShouldBeDuplicateFailure(result);
            _keys.Verify(r => r.ReplaceKeyByIdAsync(It.IsAny<BlocksLanguageKey>(), It.IsAny<bool>()), Times.Never);
            _keys.Verify(r => r.SaveKeyAsync(It.IsAny<BlocksLanguageKey>()), Times.Never);
            _timelines.Should().BeEmpty();
        }

        [Fact]
        public async Task Save_rename_caught_by_the_unique_index_returns_the_duplicate_failure() // C4 (index), C11
        {
            StoreById(Stored("k1", "btn.ok", "m1"));
            _keys.Setup(r => r.ReplaceKeyByIdAsync(It.IsAny<BlocksLanguageKey>(), true)).ThrowsAsync(DuplicateKey());

            var result = await _service.SaveKeyAsync(Request("k1", "btn.cancel", "m1"));

            ShouldBeDuplicateFailure(result);
            _timelines.Should().BeEmpty();
        }

        [Fact]
        public async Task Save_new_key_with_an_ItemId_ignores_the_ItemId() // C8
        {
            StoreById(Stored("k1", "btn.ok", "m1"));

            var result = await _service.SaveKeyAsync(Request("k1", "btn.new", "m1", isNew: true));

            result.Success.Should().BeTrue();
            Calls(nameof(IKeyRepository.GetKeysByIdsAsync)).Should().Be(0);
            var written = ReplacedById(upsert: true).Should().ContainSingle().Subject;
            written.ItemId.Should().NotBe("k1");
            written.KeyName.Should().Be("btn.new");
        }

        [Fact]
        public async Task Save_new_key_whose_pair_appeared_after_validation_is_a_duplicate() // C1 race
        {
            StoreByName(Stored("k1", "race.x", "m1"));

            var result = await _service.SaveKeyAsync(Request("", "race.x", "m1", isNew: true));

            ShouldBeDuplicateFailure(result);
            _keys.Verify(r => r.ReplaceKeyByIdAsync(It.IsAny<BlocksLanguageKey>(), It.IsAny<bool>()), Times.Never);
            _keys.Verify(r => r.SaveKeyAsync(It.IsAny<BlocksLanguageKey>()), Times.Never);
        }

        [Fact]
        public async Task Save_new_key_losing_the_insert_race_is_a_duplicate() // C1 race past the read check
        {
            _keys.Setup(r => r.ReplaceKeyByIdAsync(It.IsAny<BlocksLanguageKey>(), true)).ThrowsAsync(DuplicateKey());

            var result = await _service.SaveKeyAsync(Request("", "race.x", "m1", isNew: true, publish: true));

            ShouldBeDuplicateFailure(result);
            _timelines.Should().BeEmpty();
            _sent.Should().BeEmpty();
        }

        [Fact]
        public async Task Save_not_marked_new_and_not_found_keeps_the_name_filtered_upsert() // A5
        {
            var result = await _service.SaveKeyAsync(Request("", "gone", "m1", isNew: false));

            result.Success.Should().BeTrue();
            _keys.Verify(r => r.SaveKeyAsync(It.Is<BlocksLanguageKey>(k => k.KeyName == "gone")), Times.Once);
            _keys.Verify(r => r.ReplaceKeyByIdAsync(It.IsAny<BlocksLanguageKey>(), It.IsAny<bool>()), Times.Never);
        }

        [Fact]
        public async Task Save_with_an_unknown_ItemId_falls_back_to_the_name() // C9
        {
            StoreByName(Stored("k1", "btn.ok", "m1"));

            var result = await _service.SaveKeyAsync(Request("other-tenants-id", "btn.ok", "m1"));

            result.Success.Should().BeTrue();
            // Found by name, so written by name as before SPEC3: by _id it would undo a concurrent rename.
            _keys.Verify(r => r.SaveKeyAsync(It.Is<BlocksLanguageKey>(k => k.ItemId == "k1" && k.KeyName == "btn.ok")), Times.Once);
            _keys.Verify(r => r.ReplaceKeyByIdAsync(It.IsAny<BlocksLanguageKey>(), It.IsAny<bool>()), Times.Never);
        }

        [Fact]
        public async Task Save_of_a_key_found_by_name_without_ItemId_writes_by_name() // review finding 4
        {
            StoreByName(Stored("k1", "btn.ok", "m1"));

            var result = await _service.SaveKeyAsync(Request(null, "btn.ok", "m1"));

            result.Success.Should().BeTrue();
            _keys.Verify(r => r.SaveKeyAsync(It.Is<BlocksLanguageKey>(k => k.ItemId == "k1")), Times.Once);
            _keys.Verify(r => r.ReplaceKeyByIdAsync(It.IsAny<BlocksLanguageKey>(), It.IsAny<bool>()), Times.Never);
            _timelines.Should().ContainSingle().Which.LogFrom.Should().Be(LogFromConstants.KeySave);
        }

        [Fact]
        public async Task Save_tag_only_of_a_key_found_by_ItemId_sets_the_tags_and_falls_back_by_id() // review finding 2
        {
            StoreById(Stored("k1", "btn.ok", "m1"));
            _keys.Setup(r => r.SetGlossaryIdsAsync(It.IsAny<BlocksLanguageKey>(), It.IsAny<bool>())).ReturnsAsync(false);
            var request = Request("k1", "btn.ok", "m1");
            request.GlossaryIdsOnly = true;

            (await _service.SaveKeyAsync(request)).Success.Should().BeTrue();

            _keys.Verify(r => r.SetGlossaryIdsAsync(It.Is<BlocksLanguageKey>(k => k.ItemId == "k1"), It.IsAny<bool>()), Times.Once);
            ReplacedById(upsert: true).Should().ContainSingle().Which.ItemId.Should().Be("k1");
            _keys.Verify(r => r.SaveKeyAsync(It.IsAny<BlocksLanguageKey>()), Times.Never);
        }

        [Fact]
        public async Task Save_tag_only_of_a_key_found_by_name_falls_back_by_name() // review findings 2, 4
        {
            StoreByName(Stored("k1", "btn.ok", "m1"));
            _keys.Setup(r => r.SetGlossaryIdsAsync(It.IsAny<BlocksLanguageKey>(), It.IsAny<bool>())).ReturnsAsync(false);
            var request = Request(null, "btn.ok", "m1");
            request.GlossaryIdsOnly = true;

            (await _service.SaveKeyAsync(request)).Success.Should().BeTrue();

            _keys.Verify(r => r.SetGlossaryIdsAsync(It.Is<BlocksLanguageKey>(k => k.ItemId == "k1"), It.IsAny<bool>()), Times.Once);
            _keys.Verify(r => r.SaveKeyAsync(It.Is<BlocksLanguageKey>(k => k.ItemId == "k1")), Times.Once);
            _keys.Verify(r => r.ReplaceKeyByIdAsync(It.IsAny<BlocksLanguageKey>(), It.IsAny<bool>()), Times.Never);
        }

        [Fact]
        public async Task Save_move_to_a_module_that_does_not_exist_is_refused() // review finding 3
        {
            StoreById(Stored("k1", "btn.ok", "m1"));

            var result = await _service.SaveKeyAsync(Request("k1", "btn.ok", "gone", publish: true));

            result.Success.Should().BeFalse();
            var failure = result.ValidationErrors.Should().ContainSingle().Subject;
            failure.PropertyName.Should().Be("ModuleId");
            failure.ErrorMessage.Should().Be("Module does not exist.");
            _keys.Verify(r => r.ReplaceKeyByIdAsync(It.IsAny<BlocksLanguageKey>(), It.IsAny<bool>()), Times.Never);
            _keys.Verify(r => r.SaveKeyAsync(It.IsAny<BlocksLanguageKey>()), Times.Never);
            _timelines.Should().BeEmpty();
            _sent.Should().BeEmpty();
        }

        [Fact]
        public async Task Save_that_edits_without_moving_never_reads_modules() // review finding 3: editing unchanged
        {
            StoreById(Stored("k1", "btn.ok", "m1"));

            (await _service.SaveKeyAsync(Request("k1", "btn.confirm", "m1"))).Success.Should().BeTrue();

            _modules.Invocations.Should().BeEmpty();
        }

        [Fact]
        public async Task Save_of_a_new_key_into_a_missing_module_is_refused_with_one_module_read() // SPEC42 C2
        {
            var result = await _service.SaveKeyAsync(Request("", "btn.new", "not-a-module", isNew: true));

            result.Success.Should().BeFalse();
            result.ValidationErrors.Should().ContainSingle(e => e.PropertyName == "ModuleId" && e.ErrorMessage == "Module does not exist.");
            _modules.Invocations.Should().ContainSingle();
            _keys.Verify(r => r.ReplaceKeyByIdAsync(It.IsAny<BlocksLanguageKey>(), It.IsAny<bool>()), Times.Never);
            _keys.Verify(r => r.SaveKeyAsync(It.IsAny<BlocksLanguageKey>()), Times.Never);
            _timelines.Should().BeEmpty();
        }

        [Fact]
        public async Task Save_of_a_new_key_into_an_existing_module_creates_it() // SPEC42 H4
        {
            (await _service.SaveKeyAsync(Request("", "btn.new", "m1", isNew: true))).Success.Should().BeTrue();

            _keys.Verify(r => r.ReplaceKeyByIdAsync(It.Is<BlocksLanguageKey>(k => k.KeyName == "btn.new" && k.ModuleId == "m1"), true), Times.Once);
        }

        [Fact]
        public async Task Save_without_a_tenant_id_skips_the_ensure() // review finding 5
        {
            TestBlocksContext.Set("");
            StoreById(Stored("k1", "btn.ok", "m1"));

            await _service.SaveKeyAsync(Request("k1", "btn.ok", "m1"));
            await _service.SaveKeysAsync(new List<KeyModel> { Request("k1", "btn.ok", "m1") });

            _uniqueness.Verify(u => u.EnsureForWriteAsync(It.IsAny<string>(), It.IsAny<TimeSpan>()), Times.Never);
        }

        [Fact]
        public async Task Save_ensures_the_indexes_once_after_validation_and_before_the_write()
        {
            await _service.SaveKeyAsync(Request("", "btn.new", "m1", isNew: true));

            _order.Should().Equal("validate", "ensure", "write");
            _uniqueness.Verify(u => u.EnsureForWriteAsync("tenant-1", LocalizationUniquenessRepository.EnsureWaitCap), Times.Once);
        }

        [Fact]
        public async Task Save_that_fails_validation_does_not_ensure()
        {
            _validator.Setup(v => v.ValidateAsync(It.IsAny<KeyModel>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ValidationResult(new[] { new ValidationFailure("KeyName", "required") }));

            await _service.SaveKeyAsync(Request("", "", "m1", isNew: true));

            _uniqueness.Verify(u => u.EnsureForWriteAsync(It.IsAny<string>(), It.IsAny<TimeSpan>()), Times.Never);
        }

        [Fact]
        public async Task Save_continues_when_the_ensure_throws() // C7
        {
            _uniqueness.Setup(u => u.EnsureForWriteAsync(It.IsAny<string>(), It.IsAny<TimeSpan>())).ThrowsAsync(new TimeoutException("slow"));

            var result = await _service.SaveKeyAsync(Request("", "btn.new", "m1", isNew: true));

            result.Success.Should().BeTrue();
            ReplacedById(upsert: true).Should().ContainSingle();
        }

        // ---- Key/SaveKeys ----

        private List<KeyBulkSave> BulkSaves() => _keys.Invocations
            .Where(i => i.Method.Name == nameof(IKeyRepository.BulkSaveKeysAsync))
            .SelectMany(i => (IReadOnlyList<KeyBulkSave>)i.Arguments[0])
            .ToList();

        [Fact]
        public async Task SaveKeys_renames_by_ItemId_in_place_with_one_id_read() // H7
        {
            StoreById(Stored("k1", "a", "m1"), Stored("k2", "b", "m1"));

            var result = await _service.SaveKeysAsync(new List<KeyModel> { Request("k1", "a2", "m1"), Request("k2", "b2", "m1") });

            result.Success.Should().BeTrue();
            Calls(nameof(IKeyRepository.GetKeysByIdsAsync)).Should().Be(1);
            BulkSaves().Select(s => (s.Key.ItemId, s.Key.KeyName, s.MatchById)).Should().Equal(("k1", "a2", true), ("k2", "b2", true));
            _timelines.Select(t => (t.PreviousData!.KeyName, t.CurrentData!.KeyName)).Should().Equal(("a", "a2"), ("b", "b2"));
            _uniqueness.Verify(u => u.EnsureForWriteAsync("tenant-1", It.IsAny<TimeSpan>()), Times.Once);
        }

        [Fact]
        public async Task SaveKeys_new_keys_are_written_insert_only_by_their_fresh_id()
        {
            await _service.SaveKeysAsync(new List<KeyModel> { Request("", "new", "m1", isNew: true) });

            var save = BulkSaves().Should().ContainSingle().Subject;
            save.MatchById.Should().BeTrue();
            Guid.TryParse(save.Key.ItemId, out _).Should().BeTrue();
            Calls(nameof(IKeyRepository.GetKeysByIdsAsync)).Should().Be(0);
        }

        [Fact]
        public async Task SaveKeys_an_existing_key_not_marked_new_and_not_found_keeps_the_name_filtered_upsert() // A5
        {
            await _service.SaveKeysAsync(new List<KeyModel> { Request("", "gone", "m1", isNew: false) });

            BulkSaves().Should().ContainSingle().Which.MatchById.Should().BeFalse();
        }

        [Fact]
        public async Task SaveKeys_two_keys_renamed_to_the_same_pair_refuse_the_later_one() // C5
        {
            StoreById(Stored("k1", "a", "m1"), Stored("k2", "b", "m1"));

            var result = await _service.SaveKeysAsync(new List<KeyModel> { Request("k1", "x", "m1"), Request("k2", "x", "m1") });

            result.Success.Should().BeFalse();
            result.ErrorMessage.Should().Contain($"Key 'x' in Module 'm1': IsNewKey: {KeyManagementService.DuplicateKeyMessage}")
                .And.Contain("with 1 errors out of 2 keys");
            BulkSaves().Should().ContainSingle().Which.Key.ItemId.Should().Be("k1");
        }

        [Fact]
        public async Task SaveKeys_a_rename_after_a_new_key_entry_for_the_same_pair_is_refused() // C5
        {
            StoreById(Stored("k1", "a", "m1"));

            var result = await _service.SaveKeysAsync(new List<KeyModel> { Request("", "x", "m1", isNew: true), Request("k1", "x", "m1") });

            result.ErrorMessage.Should().Contain("with 1 errors out of 2 keys");
            var saved = BulkSaves().Should().ContainSingle().Subject;
            saved.Key.KeyName.Should().Be("x");
            saved.Key.ItemId.Should().NotBe("k1", "the earlier new-key entry is the one saved");
        }

        [Fact]
        public async Task SaveKeys_a_swap_onto_stored_names_is_refused_for_both_entries() // C5
        {
            var a = Stored("k1", "a", "m1");
            var b = Stored("k2", "b", "m1");
            StoreById(a, b);
            StoreByName(a, b);

            var result = await _service.SaveKeysAsync(new List<KeyModel> { Request("k1", "b", "m1"), Request("k2", "a", "m1") });

            result.ErrorMessage.Should().Contain("with 2 errors out of 2 keys");
            BulkSaves().Should().BeEmpty();
        }

        [Fact]
        public async Task SaveKeys_a_moved_key_publishes_its_previous_module_too() // H6 (bulk)
        {
            StoreById(Stored("k1", "a", "m1"));

            await _service.SaveKeysAsync(new List<KeyModel> { Request("k1", "a", "m2", publish: true) });

            _sent.Select(e => e.ModuleId).Should().BeEquivalentTo("m2", "m1");
        }

        [Fact]
        public async Task SaveKeys_an_unchanged_existing_key_is_saved_as_before() // H8 (bulk)
        {
            StoreByName(Stored("k1", "a", "m1"));

            var result = await _service.SaveKeysAsync(new List<KeyModel> { Request(null, "a", "m1") });

            result.Success.Should().BeTrue();
            var saved = BulkSaves().Should().ContainSingle().Subject;
            saved.Key.ItemId.Should().Be("k1");
            saved.Key.Resources.Single().Value.Should().Be("Bestätigen");
            saved.MatchById.Should().BeFalse("a key found by name is written by name, as before SPEC3");
            _timelines.Should().ContainSingle().Which.LogFrom.Should().Be(LogFromConstants.KeyBulkSave);
        }

        [Fact]
        public async Task SaveKeys_a_key_with_an_unknown_ItemId_found_by_name_is_written_by_name() // review finding 4 (C9)
        {
            StoreByName(Stored("k1", "a", "m1"));

            await _service.SaveKeysAsync(new List<KeyModel> { Request("unknown", "a", "m1") });

            var saved = BulkSaves().Should().ContainSingle().Subject;
            saved.Key.ItemId.Should().Be("k1");
            saved.MatchById.Should().BeFalse();
        }

        [Fact]
        public async Task SaveKeys_moves_to_a_missing_module_are_refused_with_one_module_read() // review finding 3 (bulk)
        {
            StoreById(Stored("k1", "a", "m1"), Stored("k2", "b", "m1"), Stored("k3", "c", "m1"));

            var result = await _service.SaveKeysAsync(new List<KeyModel>
            {
                Request("k1", "a", "gone"), Request("k2", "b", "m2"), Request("k3", "c", "gone2"), Request("", "d", "gone", isNew: true),
            });

            result.Success.Should().BeFalse();
            // A new key into a missing module is refused too (SPEC42 C2), with the same single module read.
            result.ErrorMessage.Should().Contain("with 3 errors out of 4 keys")
                .And.Contain("Key 'a' in Module 'gone': ModuleId: Module does not exist.")
                .And.Contain("Key 'c' in Module 'gone2': ModuleId: Module does not exist.")
                .And.Contain("Key 'd' in Module 'gone': ModuleId: Module does not exist.");
            BulkSaves().Select(s => s.Key.KeyName).Should().Equal("b");
            _modules.Invocations.Should().ContainSingle();
            _timelines.Should().HaveCount(1);
        }

        // ---- Key/Rollback ----

        private void RollbackTo(BlocksLanguageKey previous, BlocksLanguageKey current)
        {
            _timeline.Setup(t => t.GetTimelineByItemIdAsync("entry-1"))
                .ReturnsAsync(new KeyTimeline { EntityId = current.ItemId, LogFrom = LogFromConstants.KeySave, PreviousData = previous });
            _keys.Setup(r => r.GetUilmResourceKey(It.IsAny<System.Linq.Expressions.Expression<Func<BlocksLanguageKey, bool>>>(), ""))
                .ReturnsAsync(current);
        }

        [Fact]
        public async Task Rollback_of_a_rename_restores_the_name_by_id() // H13
        {
            RollbackTo(Stored("k1", "btn.ok", "m1", "OK"), Stored("k1", "btn.confirm", "m1", "Bestätigen"));

            var result = await _service.RollbackAsync(new RollbackRequest { ItemId = "entry-1" });

            result.IsSuccess.Should().BeTrue();
            var written = ReplacedById(upsert: false).Should().ContainSingle().Subject;
            written.ItemId.Should().Be("k1");
            written.KeyName.Should().Be("btn.ok");
            written.Resources.Single().Value.Should().Be("OK");
            _keys.Verify(r => r.SaveKeyAsync(It.IsAny<BlocksLanguageKey>()), Times.Never);
            _timelines.Should().ContainSingle().Which.LogFrom.Should().Be(LogFromConstants.Rollback);
        }

        [Fact]
        public async Task Rollback_of_a_move_is_refused() // C14
        {
            RollbackTo(Stored("k1", "btn.ok", "m1"), Stored("k1", "btn.ok", "m2"));

            var result = await _service.RollbackAsync(new RollbackRequest { ItemId = "entry-1" });

            result.IsSuccess.Should().BeFalse();
            result.Errors.Should().Equal(new Dictionary<string, string>
            {
                { "ItemId", "A move cannot be reverted. Move the key back to its previous module instead." }
            });
            _keys.Verify(r => r.ReplaceKeyByIdAsync(It.IsAny<BlocksLanguageKey>(), It.IsAny<bool>()), Times.Never);
            _timelines.Should().BeEmpty();
        }

        private void RollbackEntry(BlocksLanguageKey previous, BlocksLanguageKey entryCurrent, BlocksLanguageKey current)
        {
            _timeline.Setup(t => t.GetTimelineByItemIdAsync("entry-1"))
                .ReturnsAsync(new KeyTimeline { EntityId = current.ItemId, LogFrom = LogFromConstants.KeySave, PreviousData = previous, CurrentData = entryCurrent });
            _keys.Setup(r => r.GetUilmResourceKey(It.IsAny<System.Linq.Expressions.Expression<Func<BlocksLanguageKey, bool>>>(), ""))
                .ReturnsAsync(current);
        }

        [Fact]
        public async Task Rollback_of_an_edit_made_before_a_later_move_restores_it_in_the_current_module() // review finding 1
        {
            RollbackEntry(Stored("k1", "btn.ok", "m1", "OK"), Stored("k1", "btn.confirm", "m1", "Bestätigen"), Stored("k1", "btn.confirm", "m2", "Bestätigen"));

            var result = await _service.RollbackAsync(new RollbackRequest { ItemId = "entry-1" });

            result.IsSuccess.Should().BeTrue();
            var written = ReplacedById(upsert: false).Should().ContainSingle().Subject;
            written.ModuleId.Should().Be("m2");
            written.KeyName.Should().Be("btn.ok");
            written.Resources.Single().Value.Should().Be("OK");
            _keys.Verify(r => r.GetKeyByNameAsync("btn.ok", "m2"), Times.Once);
        }

        [Fact]
        public async Task Rollback_of_an_edit_before_a_move_checks_the_name_in_the_current_module() // review finding 1
        {
            RollbackEntry(Stored("k1", "btn.ok", "m1"), Stored("k1", "btn.confirm", "m1"), Stored("k1", "btn.confirm", "m2"));
            StoreByName(Stored("k2", "btn.ok", "m2"));

            var result = await _service.RollbackAsync(new RollbackRequest { ItemId = "entry-1" });

            result.IsSuccess.Should().BeFalse();
            result.Errors.Should().Equal(new Dictionary<string, string> { { "KeyName", KeyManagementService.DuplicateKeyMessage } });
            _keys.Verify(r => r.ReplaceKeyByIdAsync(It.IsAny<BlocksLanguageKey>(), It.IsAny<bool>()), Times.Never);
        }

        [Fact]
        public async Task Rollback_of_an_entry_that_moved_the_key_is_refused() // review finding 1
        {
            // The key was moved back since; the entry itself is still a move.
            RollbackEntry(Stored("k1", "btn.ok", "m1"), Stored("k1", "btn.ok", "m2"), Stored("k1", "btn.ok", "m1"));

            var result = await _service.RollbackAsync(new RollbackRequest { ItemId = "entry-1" });

            result.IsSuccess.Should().BeFalse();
            result.Errors.Should().Equal(new Dictionary<string, string>
            {
                { "ItemId", "A move cannot be reverted. Move the key back to its previous module instead." }
            });
            _keys.Verify(r => r.ReplaceKeyByIdAsync(It.IsAny<BlocksLanguageKey>(), It.IsAny<bool>()), Times.Never);
        }

        [Fact]
        public async Task Rollback_to_a_name_another_key_now_holds_is_refused() // C15 (read check)
        {
            RollbackTo(Stored("k1", "btn.ok", "m1"), Stored("k1", "btn.confirm", "m1"));
            StoreByName(Stored("k2", "btn.ok", "m1"));

            var result = await _service.RollbackAsync(new RollbackRequest { ItemId = "entry-1" });

            result.IsSuccess.Should().BeFalse();
            result.Errors.Should().Equal(new Dictionary<string, string> { { "KeyName", KeyManagementService.DuplicateKeyMessage } });
            _keys.Verify(r => r.ReplaceKeyByIdAsync(It.IsAny<BlocksLanguageKey>(), It.IsAny<bool>()), Times.Never);
            _timelines.Should().BeEmpty();
        }

        [Fact]
        public async Task Rollback_caught_by_the_unique_index_is_refused_without_database_text() // C15 (index), C11
        {
            RollbackTo(Stored("k1", "btn.ok", "m1"), Stored("k1", "btn.confirm", "m1"));
            _keys.Setup(r => r.ReplaceKeyByIdAsync(It.IsAny<BlocksLanguageKey>(), false)).ThrowsAsync(DuplicateKey());

            var result = await _service.RollbackAsync(new RollbackRequest { ItemId = "entry-1" });

            result.IsSuccess.Should().BeFalse();
            result.Errors.Should().Equal(new Dictionary<string, string> { { "KeyName", KeyManagementService.DuplicateKeyMessage } });
            _timelines.Should().BeEmpty();
        }
    }
}
