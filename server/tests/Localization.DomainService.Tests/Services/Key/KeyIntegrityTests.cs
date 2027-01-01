using Blocks.Genesis;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Shared.Events;
using Localization.DomainService.Tests.Shared;
using FluentAssertions;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Newtonsoft.Json;
using StorageDriver;
using Xunit;
using KeyModel = Localization.DomainService.Services.Key;
using KeyTimeline = Localization.DomainService.Services.KeyTimeline;

namespace Localization.DomainService.Tests.Services.Key
{
    /// <summary>
    /// SPEC42 with mocked repositories: save order and publish failure (finding 4, D3), the resources rule (finding 1),
    /// the module check for new keys in bulk (finding 2), bulk delete results (finding 9), bulk translate queueing
    /// (finding 7), rollback (finding 8) and publishing tolerance of stored null resources (H3).
    /// </summary>
    public class KeyIntegrityTests
    {
        private readonly Mock<IKeyRepository> _keys = new();
        private readonly Mock<IKeyTimelineRepository> _timeline = new();
        private readonly Mock<IMessageClient> _messages = new();
        private readonly Mock<IModuleManagementService> _modules = new();
        private readonly Mock<INotificationService> _notifications = new();
        private readonly Mock<IServiceProvider> _provider = new();
        private readonly Mock<IGlossaryRepository> _glossaries = new();
        private readonly Mock<IGlossaryTerminologyService> _terminology = new();
        private readonly List<string> _order = new();
        private static readonly System.Text.Json.JsonSerializerOptions WebJson = new(System.Text.Json.JsonSerializerDefaults.Web);
        private static readonly string[] K1K2 = { "k1", "k2" };
        private readonly KeyManagementService _service;

        public KeyIntegrityTests()
        {
            TestBlocksContext.Set("tenant-1");
            ModuleMocks.AllExist(_modules, "m1");
            _keys.Setup(r => r.ReplaceKeyByIdAsync(It.IsAny<BlocksLanguageKey>(), It.IsAny<bool>()))
                .Callback(() => _order.Add("write")).ReturnsAsync(true);
            _keys.Setup(r => r.SaveKeyAsync(It.IsAny<BlocksLanguageKey>())).Callback(() => _order.Add("write")).Returns(Task.CompletedTask);
            _keys.Setup(r => r.GetKeysByNameAndModuleAsync(It.IsAny<IReadOnlyCollection<(string KeyName, string ModuleId)>>()))
                .ReturnsAsync(new List<BlocksLanguageKey>());
            _keys.Setup(r => r.BulkSaveKeysAsync(It.IsAny<IReadOnlyList<KeyBulkSave>>())).ReturnsAsync(Array.Empty<KeyBulkSaveError>());
            _timeline.Setup(t => t.SaveKeyTimelineAsync(It.IsAny<KeyTimeline>())).Callback(() => _order.Add("timeline")).Returns(Task.CompletedTask);
            _messages.Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<GenerateUilmFilesEvent>>()))
                .Callback(() => _order.Add("publish")).Returns(Task.CompletedTask);
            _notifications.Setup(n => n.NotifyTranslateBlocksLanguageKeyEvent(It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<int>()))
                .ReturnsAsync(true);
            _provider.Setup(p => p.GetService(typeof(IGlossaryRepository))).Returns(_glossaries.Object);

            var storageDriver = new Mock<IStorageDriverService>();
            _service = new KeyManagementService(_keys.Object, _timeline.Object, new Mock<ILanguageFileGenerationHistoryRepository>().Object,
                new KeyValidator(_keys.Object), NullLogger<KeyManagementService>.Instance, new Mock<ILanguageManagementService>().Object,
                _modules.Object, _messages.Object, new Mock<IAssistantService>().Object, storageDriver.Object,
                new StorageHelper(NullLogger<StorageHelper>.Instance, storageDriver.Object), _provider.Object,
                _notifications.Object, _glossaries.Object);
        }

        private static KeyModel NewKey(string name, string module = "m1", bool publish = false, Resource[]? resources = null) => new()
        {
            ItemId = "",
            KeyName = name,
            ModuleId = module,
            IsNewKey = true,
            ShouldPublish = publish,
            Resources = resources ?? new[] { new Resource { Culture = "en-US", Value = "Hello" } },
        };

        // ---- finding 4 / D3: order, publish failure, no exception text ----

        [Fact]
        public async Task H6_the_timeline_entry_is_written_before_the_publish_and_no_publish_error_is_reported()
        {
            var result = await _service.SaveKeyAsync(NewKey("greeting", publish: true));

            result.Success.Should().BeTrue();
            result.PublishErrorCode.Should().BeNull();
            _order.Should().Equal("write", "timeline", "publish");
        }

        [Fact]
        public async Task H5_C6_a_failed_publish_send_keeps_the_key_and_its_timeline_and_reports_PUBLISH_NOT_QUEUED()
        {
            _messages.Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<GenerateUilmFilesEvent>>()))
                .ThrowsAsync(new InvalidOperationException("broker down at 10.0.0.5"));

            var result = await _service.SaveKeyAsync(NewKey("greeting", publish: true));

            result.Success.Should().BeTrue();
            result.PublishErrorCode.Should().Be("PUBLISH_NOT_QUEUED");
            result.ErrorMessage.Should().BeNull();
            JsonConvert.SerializeObject(result).Should().NotContain("broker down");
            _order.Should().Equal("write", "timeline");
        }

        [Fact]
        public async Task C7_an_unexpected_save_exception_answers_a_fixed_message()
        {
            _keys.Setup(r => r.ReplaceKeyByIdAsync(It.IsAny<BlocksLanguageKey>(), It.IsAny<bool>()))
                .ThrowsAsync(new InvalidOperationException("connection string mongodb://secret"));

            var result = await _service.SaveKeyAsync(NewKey("greeting"));

            result.Success.Should().BeFalse();
            result.ErrorMessage.Should().Be("The key could not be saved. Try again.");
            JsonConvert.SerializeObject(result).Should().NotContain("secret");
        }

        [Fact]
        public async Task C7_bulk_read_and_write_failures_get_fixed_codes()
        {
            _keys.Setup(r => r.BulkSaveKeysAsync(It.IsAny<IReadOnlyList<KeyBulkSave>>())).ThrowsAsync(new InvalidOperationException("write secret"));

            var write = await _service.SaveKeysAsync(new List<KeyModel> { NewKey("a1") });

            write.ErrorMessage.Should().Contain("Key 'a1' in Module 'm1': KEY_SAVE_FAILED").And.NotContain("secret");

            _keys.Setup(r => r.GetKeysByNameAndModuleAsync(It.IsAny<IReadOnlyCollection<(string KeyName, string ModuleId)>>()))
                .ThrowsAsync(new InvalidOperationException("read secret"));

            var read = await _service.SaveKeysAsync(new List<KeyModel> { NewKey("a1") });

            read.ErrorMessage.Should().Contain("Key 'a1' in Module 'm1': KEY_READ_FAILED").And.NotContain("secret");
        }

        [Fact]
        public void SaveKeyResponse_never_serializes_the_conflict_flag()
        {
            var json = System.Text.Json.JsonSerializer.Serialize(new SaveKeyResponse { KeyChanged = true, PublishErrorCode = "PUBLISH_NOT_QUEUED" }, WebJson);

            json.Should().Contain("\"publishErrorCode\":\"PUBLISH_NOT_QUEUED\"").And.NotContain("keyChanged");
        }

        // ---- finding 1: the resources rule ----

        [Fact]
        public async Task C1_a_save_with_a_null_entry_is_refused_with_the_exact_message_and_stores_nothing()
        {
            var result = await _service.SaveKeyAsync(NewKey("title", resources: new Resource[] { null! }));

            result.Success.Should().BeFalse();
            result.ErrorMessage.Should().BeEmpty();
            result.ValidationErrors.Should().ContainSingle(e => e.PropertyName == "Resources" && e.ErrorMessage == "Resources must not contain empty entries.");
            _order.Should().BeEmpty();
        }

        [Fact]
        public async Task C1_a_bulk_entry_with_a_repeated_culture_gets_its_line_and_the_rest_are_saved()
        {
            var result = await _service.SaveKeysAsync(new List<KeyModel>
            {
                NewKey("bad", resources: new[] { new Resource { Culture = "en-US", Value = "x" }, new Resource { Culture = "EN-us", Value = "y" } }),
                NewKey("good"),
            });

            result.ErrorMessage.Should().Be("Bulk save completed with 1 errors out of 2 keys:\nKey 'bad' in Module 'm1': Resources: Resources must not repeat a culture.");
            _keys.Verify(r => r.BulkSaveKeysAsync(It.Is<IReadOnlyList<KeyBulkSave>>(s => s.Single().Key.KeyName == "good")), Times.Once);
        }

        // ---- finding 2: module check for new keys in bulk ----

        [Fact]
        public async Task C2_bulk_new_keys_into_a_missing_module_are_refused_with_one_module_read()
        {
            var result = await _service.SaveKeysAsync(new List<KeyModel> { NewKey("a1", "nope"), NewKey("b1", "m1"), NewKey("c1", "nope") });

            result.ErrorMessage.Should().Be("Bulk save completed with 2 errors out of 3 keys:\n"
                + "Key 'a1' in Module 'nope': ModuleId: Module does not exist.\nKey 'c1' in Module 'nope': ModuleId: Module does not exist.");
            _keys.Verify(r => r.BulkSaveKeysAsync(It.Is<IReadOnlyList<KeyBulkSave>>(s => s.Single().Key.KeyName == "b1")), Times.Once);
            _modules.Verify(m => m.GetModulesAsync(It.IsAny<string?>()), Times.Once);
        }

        // ---- finding 9: bulk delete ----

        private void DeleteResult(IEnumerable<string> deleted, Dictionary<string, string> errors) =>
            _keys.Setup(r => r.DeleteKeysWithSnapshotsAsync(It.IsAny<IReadOnlyCollection<string>>()))
                .ReturnsAsync(new BulkKeyDeleteResult(deleted.Select(id => new BlocksLanguageKey { ItemId = id, KeyName = id, ModuleId = "m1" }).ToList(), errors));

        [Fact]
        public async Task H12_every_key_deleted_reports_matched_and_deleted_counts()
        {
            DeleteResult(K1K2, new());

            var result = await _service.DeleteKeysAsync(new DeleteKeysRequest { ItemIds = new List<string> { "k1", "k2" } });

            result.IsSuccess.Should().BeTrue();
            result.MatchedCount.Should().Be(2);
            result.DeletedCount.Should().Be(2);
            result.Errors.Should().BeNull();
        }

        [Fact]
        public async Task H13_a_partial_delete_reports_the_deleted_count_and_one_error_per_failed_id_under_one_operation()
        {
            DeleteResult(K1K2, new() { ["gone"] = "Key not found" });
            List<KeyTimeline>? entries = null;
            _timeline.Setup(t => t.BulkSaveKeyTimelinesAsync(It.IsAny<List<KeyTimeline>>(), It.IsAny<string>()))
                .Callback<List<KeyTimeline>, string>((list, _) => entries = list).Returns(Task.CompletedTask);

            var result = await _service.DeleteKeysAsync(new DeleteKeysRequest { ItemIds = new List<string> { "k1", "k2", "gone" } });

            result.IsSuccess.Should().BeFalse();
            result.MatchedCount.Should().Be(3);
            result.DeletedCount.Should().Be(2);
            result.Errors.Should().Equal(new Dictionary<string, string> { ["gone"] = "Key not found" });
            entries.Should().NotBeNull();
            entries!.Select(e => e.EntityId).Should().Equal("k1", "k2");
            entries!.Select(e => e.OperationId).Distinct().Should().ContainSingle();
        }

        [Fact]
        public async Task C12_C22_a_delete_of_nothing_reports_zero_and_no_delete_ever_publishes()
        {
            DeleteResult(Array.Empty<string>(), new() { ["gone"] = "Key not found" });

            var result = await _service.DeleteKeysAsync(new DeleteKeysRequest { ItemIds = new List<string> { "gone" } });
            DeleteResult(K1K2.Take(1), new());
            await _service.DeleteAsync(new DeleteKeyRequest { ItemId = "k1" });

            result.DeletedCount.Should().Be(0);
            _messages.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<GenerateUilmFilesEvent>>()), Times.Never);
        }

        // ---- finding 7: bulk translate queueing ----

        private static TranslateBlocksLanguageKeysRequest Translate(int keys) => new()
        {
            KeyIds = Enumerable.Range(0, keys).Select(i => "k" + i).ToList(),
            MessageCoRelationId = "cor-1",
            ProjectKey = "tenant-1",
            DefaultLanguage = "en-US",
        };

        private void FailSendAt(int batchIndex)
        {
            var sent = 0;
            _messages.Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<TranslateBlocksLanguageKeysEvent>>()))
                .Returns(() => sent++ == batchIndex ? throw new InvalidOperationException("broker down") : Task.CompletedTask);
        }

        [Fact]
        public async Task H14_a_send_failing_after_some_batches_reports_the_queued_keys_and_records_the_expected_batches()
        {
            FailSendAt(2);
            _keys.Setup(r => r.SetBulkTranslateExpectedBatchesAsync(It.IsAny<string>(), 2))
                .ReturnsAsync(new BulkTranslateProgress(1, 0, false, ExpectedBatches: 2));

            var result = await _service.SendTranslateBlocksLanguageKeysEvent(Translate(2500));

            result.IsSuccess.Should().BeFalse();
            result.MatchedCount.Should().Be(2500);
            result.QueuedCount.Should().Be(2000);
            result.Errors.Should().Equal(new Dictionary<string, string> { ["Target"] = "PARTIALLY_QUEUED" });
            _keys.Verify(r => r.SetBulkTranslateExpectedBatchesAsync(It.IsAny<string>(), 2), Times.Once);
            // One queued batch is still running: its worker completes the operation, not the request.
            _keys.Verify(r => r.TryCompleteBulkTranslateAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task C15_a_first_send_failure_answers_QUEUE_UNAVAILABLE_and_leaves_no_progress_document()
        {
            FailSendAt(0);

            var result = await _service.SendTranslateBlocksLanguageKeysEvent(Translate(2500));

            result.IsSuccess.Should().BeFalse();
            result.QueuedCount.Should().Be(0);
            result.Errors.Should().Equal(new Dictionary<string, string> { ["Target"] = "QUEUE_UNAVAILABLE" });
            _keys.Verify(r => r.SetBulkTranslateExpectedBatchesAsync(It.IsAny<string>(), It.IsAny<int>()), Times.Never);
        }

        [Fact]
        public async Task C16_when_the_queued_batches_already_finished_the_request_claims_and_notifies_once()
        {
            FailSendAt(2);
            _keys.Setup(r => r.SetBulkTranslateExpectedBatchesAsync(It.IsAny<string>(), 2))
                .ReturnsAsync(new BulkTranslateProgress(2, 0, false, Skipped: 3, NotTranslated: 4, ExpectedBatches: 2));
            _keys.Setup(r => r.TryCompleteBulkTranslateAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync(true);

            await _service.SendTranslateBlocksLanguageKeysEvent(Translate(2500));

            _notifications.Verify(n => n.NotifyTranslateBlocksLanguageKeyEvent(false, "cor-1", 3, 4), Times.Once);
        }

        [Fact]
        public async Task C16_a_completion_already_claimed_by_a_worker_is_not_notified_again()
        {
            FailSendAt(2);
            _keys.Setup(r => r.SetBulkTranslateExpectedBatchesAsync(It.IsAny<string>(), 2))
                .ReturnsAsync(new BulkTranslateProgress(2, 0, false, ExpectedBatches: 2));
            _keys.Setup(r => r.TryCompleteBulkTranslateAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync(false);

            await _service.SendTranslateBlocksLanguageKeysEvent(Translate(2500));

            _notifications.Verify(n => n.NotifyTranslateBlocksLanguageKeyEvent(It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<int>()), Times.Never);
        }

        [Fact]
        public async Task C17_a_failure_to_record_the_expected_batches_still_answers_PARTIALLY_QUEUED()
        {
            FailSendAt(1);
            _keys.Setup(r => r.SetBulkTranslateExpectedBatchesAsync(It.IsAny<string>(), It.IsAny<int>())).ThrowsAsync(new TimeoutException());

            var result = await _service.SendTranslateBlocksLanguageKeysEvent(Translate(2500));

            result.Errors!["Target"].Should().Be("PARTIALLY_QUEUED");
            result.QueuedCount.Should().Be(1000);
        }

        [Fact]
        public async Task H14_a_worker_completes_a_partly_queued_operation_after_the_expected_batches_as_failed()
        {
            _keys.Setup(r => r.RecordBulkTranslateBatchAsync("op-1", "b1", true, 0, 0))
                .ReturnsAsync(new BulkTranslateProgress(2, 0, false, ExpectedBatches: 2));
            _keys.Setup(r => r.TryCompleteBulkTranslateAsync("op-1", It.IsAny<string>())).ReturnsAsync(true);
            var batch = new TranslateBlocksLanguageKeysEvent { MessageCoRelationId = "cor-1", DefaultLanguage = "en-US", OperationId = "op-1", BatchCount = 3, BatchIndex = 1, KeyIds = new List<string> { "k" } };

            var completion = await _service.CompleteTranslateBlocksLanguageKeysBatchAsync(batch, new TranslationRunResult(true, 0, 0, "en-US"));

            completion.Should().NotBeNull();
            completion!.Succeeded.Should().BeFalse();
        }

        [Fact]
        public async Task An_operation_with_every_batch_queued_completes_as_before()
        {
            _keys.Setup(r => r.RecordBulkTranslateBatchAsync("op-1", "b1", true, 0, 0)).ReturnsAsync(new BulkTranslateProgress(2, 0, false));
            var batch = new TranslateBlocksLanguageKeysEvent { MessageCoRelationId = "cor-1", DefaultLanguage = "en-US", OperationId = "op-1", BatchCount = 3, BatchIndex = 1, KeyIds = new List<string> { "k" } };

            (await _service.CompleteTranslateBlocksLanguageKeysBatchAsync(batch, new TranslationRunResult(true, 0, 0, "en-US"))).Should().BeNull();
        }

        [Fact]
        public async Task Every_send_succeeding_answers_as_before()
        {
            var result = await _service.SendTranslateBlocksLanguageKeysEvent(Translate(2500));

            result.IsSuccess.Should().BeTrue();
            result.MatchedCount.Should().Be(2500);
            result.QueuedCount.Should().BeNull();
            result.Errors.Should().BeNull();
        }

        // ---- finding 8: rollback ----

        private void RollbackTo(BlocksLanguageKey previous, BlocksLanguageKey current)
        {
            _timeline.Setup(t => t.GetTimelineByItemIdAsync("entry-1"))
                .ReturnsAsync(new KeyTimeline { EntityId = current.ItemId, LogFrom = LogFromConstants.KeySave, PreviousData = previous, CurrentData = current });
            _keys.Setup(r => r.GetUilmResourceKey(It.IsAny<System.Linq.Expressions.Expression<Func<BlocksLanguageKey, bool>>>(), ""))
                .ReturnsAsync(current);
        }

        [Fact]
        public async Task H15_C18_rollback_restores_context_the_glossary_ids_that_still_exist_and_recomputes_violations()
        {
            var previous = new BlocksLanguageKey
            {
                ItemId = "k1", KeyName = "greeting", ModuleId = "m1", Context = "On the login page",
                GlossaryIds = new List<string> { "g-live", "g-deleted" },
                Resources = new[] { new Resource { Culture = "en-US", Value = "Hello" } },
            };
            var current = new BlocksLanguageKey
            {
                ItemId = "k1", KeyName = "greeting", ModuleId = "m1", Context = "Changed", GlossaryIds = new List<string>(),
                Resources = new[] { new Resource { Culture = "en-US", Value = "Hi" } },
            };
            RollbackTo(previous, current);
            _glossaries.Setup(g => g.GetStoredByIdsAsync(It.IsAny<IEnumerable<string>>()))
                .ReturnsAsync(new List<BlocksGlossary> { new() { ItemId = "g-live", Name = "Live" } });
            var recomputed = new List<KeyGlossaryViolation> { new() { Culture = "en-US", GlossaryId = "g-live" } };
            _terminology.SetupGet(t => t.IsEnforcementEnabled).Returns(true);
            _terminology.Setup(t => t.ComputeKeyViolationsAsync(It.Is<BlocksLanguageKey>(k => k.Resources[0].Value == "Hello"))).ReturnsAsync(recomputed);
            _provider.Setup(p => p.GetService(typeof(IGlossaryTerminologyService))).Returns(_terminology.Object);
            BlocksLanguageKey? written = null;
            _keys.Setup(r => r.ReplaceKeyByIdAsync(It.IsAny<BlocksLanguageKey>(), false)).Callback<BlocksLanguageKey, bool>((k, _) => written = k).ReturnsAsync(true);

            var result = await _service.RollbackAsync(new RollbackRequest { ItemId = "entry-1" });

            result.IsSuccess.Should().BeTrue();
            written!.Context.Should().Be("On the login page");
            written.GlossaryIds.Should().Equal("g-live");
            written.GlossaryViolations.Should().BeSameAs(recomputed);
            written.Resources.Single().Value.Should().Be("Hello");
        }

        [Fact]
        public async Task Rollback_restores_a_null_context_and_keeps_stored_violations_with_enforcement_off()
        {
            var stored = new List<KeyGlossaryViolation> { new() { Culture = "de-DE", GlossaryId = "g1" } };
            var previous = new BlocksLanguageKey { ItemId = "k1", KeyName = "greeting", ModuleId = "m1", Context = null, GlossaryIds = null, Resources = Array.Empty<Resource>() };
            var current = new BlocksLanguageKey { ItemId = "k1", KeyName = "greeting", ModuleId = "m1", Context = "Later", GlossaryIds = new List<string> { "g1" }, GlossaryViolations = stored, Resources = Array.Empty<Resource>() };
            RollbackTo(previous, current);
            BlocksLanguageKey? written = null;
            _keys.Setup(r => r.ReplaceKeyByIdAsync(It.IsAny<BlocksLanguageKey>(), false)).Callback<BlocksLanguageKey, bool>((k, _) => written = k).ReturnsAsync(true);

            (await _service.RollbackAsync(new RollbackRequest { ItemId = "entry-1" })).IsSuccess.Should().BeTrue();

            written!.Context.Should().BeNull();
            written.GlossaryIds.Should().BeNull();
            written.GlossaryViolations.Should().BeSameAs(stored);
        }

        // ---- H3: publishing tolerates stored null resources ----

        [Fact]
        public void H3_a_stored_key_with_null_resources_or_a_null_entry_publishes_as_missing_instead_of_failing()
        {
            var keys = new List<KeyModel>
            {
                new() { KeyName = "no.resources", ModuleId = "m1", Resources = null! },
                new() { KeyName = "null.entry", ModuleId = "m1", Resources = new Resource[] { null!, new() { Culture = "de-DE", Value = "Hallo" } } },
                new() { KeyName = "fine", ModuleId = "m1", Resources = new[] { new Resource { Culture = "en-US", Value = "Fine" } } },
            };

            var files = _service.ProcessUilmFile(new GenerateUilmFilesEvent { ProjectKey = "tenant-1" },
                new List<Language> { new() { LanguageCode = "en-US", LanguageName = "English" } }, keys, new BlocksLanguageModule { ModuleName = "auth" });

            var english = JsonConvert.DeserializeObject<Dictionary<string, string>>(files.Single(f => f.Language == "en-US").Content)!;
            english["no.resources"].Should().Be("[ KEY MISSING ]");
            english["null.entry"].Should().Be("[ KEY MISSING ]");
            english["fine"].Should().Be("Fine");
        }
    }
}
