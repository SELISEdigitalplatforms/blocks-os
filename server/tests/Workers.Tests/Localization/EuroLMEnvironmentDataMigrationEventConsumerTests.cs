using Blocks.Genesis;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Shared.Entities;
using Localization.DomainService.Shared.Events;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using Moq;
using Localization.Worker.Consumers;
using Xunit;

namespace Workers.Tests.LocalizationHost
{
    public class EuroLMEnvironmentDataMigrationEventConsumerTests
    {
        private readonly Mock<IKeyManagementService> _keyManagementService = new();
        private readonly Mock<IEnvironmentDataMigrationRepository> _migrationRepository = new();
        private readonly Mock<ILogger<EuroLMEnvironmentDataMigrationEventConsumer>> _logger = new();
        private readonly Mock<IMessageClient> _messageClient = new();
        private readonly Mock<ILocalizationUniquenessRepository> _uniquenessRepository = new();
        private readonly EuroLMEnvironmentDataMigrationEventConsumer _consumer;

        public EuroLMEnvironmentDataMigrationEventConsumerTests()
        {
            // The consumer's source-generated log methods only write when the level is enabled.
            _logger.Setup(x => x.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
            _consumer = new EuroLMEnvironmentDataMigrationEventConsumer(
                _keyManagementService.Object,
                _migrationRepository.Object,
                _logger.Object,
                _messageClient.Object,
                _uniquenessRepository.Object);
        }

        private static EnvironmentDataMigrationEvent Event(bool overwrite = false, string? trackerId = "tracker-1") =>
            new EnvironmentDataMigrationEvent
            {
                ProjectKey = "source",
                TargetedProjectKey = "target",
                ShouldOverWriteExistingData = overwrite,
                TrackerId = trackerId
            };

        private void SetupModulesAndKeys(bool overwrite, BulkUpsertResult? upsertResult = null)
        {
            var sourceModules = new List<BlocksLanguageModule>
            {
                new BlocksLanguageModule { ItemId = "sm1", ModuleName = "auth", Name = "Auth" }
            };
            var targetModules = new List<BlocksLanguageModule>
            {
                new BlocksLanguageModule { ItemId = "tm1", ModuleName = "auth", Name = "Auth" }
            };
            var sourceKeys = new List<BlocksLanguageKey>
            {
                new BlocksLanguageKey { ItemId = "sk1", ModuleId = "sm1", KeyName = "welcome", Value = "Hi", LastUpdateDate = DateTime.UtcNow }
            };

            _migrationRepository.Setup(x => x.GetAllModulesAsync("source")).ReturnsAsync(sourceModules);
            _migrationRepository.Setup(x => x.GetAllModulesAsync("target")).ReturnsAsync(targetModules);
            _migrationRepository.Setup(x => x.GetExistingModulesByNamesAsync(It.IsAny<List<string>>(), "target"))
                .ReturnsAsync(new List<BlocksLanguageModule>());
            _migrationRepository.Setup(x => x.BulkUpsertModulesByNameAsync(
                    It.IsAny<List<BlocksLanguageModule>>(), It.IsAny<IReadOnlyList<BlocksLanguageModule>>(), "target", overwrite))
                .Returns(Task.CompletedTask);
            SetupSourceKeys(sourceKeys);
            _migrationRepository.Setup(x => x.GetExistingKeysByModuleNameAndKeyNameAsync(
                    It.IsAny<List<(string, string)>>(), It.IsAny<Dictionary<string, string>>(), "target"))
                .ReturnsAsync(new List<BlocksLanguageKey>());
            _migrationRepository.Setup(x => x.BulkUpsertKeysByModuleNameAndKeyNameAsync(
                    It.IsAny<List<BlocksLanguageKey>>(), It.IsAny<List<BlocksLanguageKey>>(),
                    It.IsAny<Dictionary<string, string>>(), "target", overwrite))
                .ReturnsAsync(upsertResult ?? new BulkUpsertResult());
        }

        /// <summary>The source keys: their references, and the full documents fetched by id per batch.</summary>
        private void SetupSourceKeys(List<BlocksLanguageKey> sourceKeys)
        {
            _migrationRepository.Setup(x => x.GetKeyRefsAsync("source")).ReturnsAsync(sourceKeys
                .OrderBy(k => k.ItemId, StringComparer.Ordinal)
                .Select(k => new SourceKeyRef(k.ItemId, k.ModuleId, k.KeyName, k.LastUpdateDate))
                .ToList());
            _migrationRepository.Setup(x => x.GetExistingKeysByItemIdsAsync(It.IsAny<List<string>>(), "source"))
                .ReturnsAsync((List<string> ids, string _) => sourceKeys.Where(k => ids.Contains(k.ItemId)).ToList());
        }

        [Fact]
        public async Task Consume_PreservesTrackerOwner_WhenSourceAndDestinationAreDifferentTenants()
        {
            SetupModulesAndKeys(false);
            string? completionOwner = null;
            _messageClient.Setup(x => x.SendToMassConsumerAsync(It.IsAny<ConsumerMessage<MigrationCompletionEvent>>()))
                .Callback(() => completionOwner = BlocksContext.GetContext()?.TenantId)
                .Returns(Task.CompletedTask);
            TestBlocksContext.Set("tracker-owner");
            try
            {
                await _consumer.Consume(Event());
                Assert.Equal("tracker-owner", completionOwner);
                _migrationRepository.Verify(r => r.GetAllModulesAsync("source"), Times.Exactly(2));
                _migrationRepository.Verify(r => r.BulkUpsertModulesByNameAsync(
                    It.Is<List<BlocksLanguageModule>>(modules => modules.All(m => m.TenantId == "target")),
                    It.IsAny<IReadOnlyList<BlocksLanguageModule>>(), "target", false), Times.Once);
                _migrationRepository.Verify(r => r.GetAllModulesAsync("tracker-owner"), Times.Never);
            }
            finally { BlocksContext.ClearContext(); }
        }

        [Fact]
        public async Task Consume_WithNoModulesOrKeys_CompletesAndNotifiesSuccess()
        {
            _migrationRepository.Setup(x => x.GetAllModulesAsync(It.IsAny<string>())).ReturnsAsync(new List<BlocksLanguageModule>());
            _migrationRepository.Setup(x => x.GetKeyRefsAsync(It.IsAny<string>())).ReturnsAsync(new List<SourceKeyRef>());
            ConsumerMessage<MigrationCompletionEvent>? captured = null;
            _messageClient.Setup(x => x.SendToMassConsumerAsync(It.IsAny<ConsumerMessage<MigrationCompletionEvent>>()))
                .Callback<ConsumerMessage<MigrationCompletionEvent>>(m => captured = m)
                .Returns(Task.CompletedTask);

            await _consumer.Consume(Event());

            _migrationRepository.Verify(x => x.BulkUpsertModulesByNameAsync(
                It.IsAny<List<BlocksLanguageModule>>(), It.IsAny<IReadOnlyList<BlocksLanguageModule>>(), It.IsAny<string>(), It.IsAny<bool>()), Times.Never);
            _migrationRepository.Verify(x => x.BulkUpsertKeysByModuleNameAndKeyNameAsync(
                It.IsAny<List<BlocksLanguageKey>>(), It.IsAny<List<BlocksLanguageKey>>(),
                It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<bool>()), Times.Never);
            _keyManagementService.Verify(x => x.CreateBulkKeyTimelineEntriesAsync(
                It.IsAny<IReadOnlyList<BlocksLanguageKey>>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            captured.Should().NotBeNull();
            captured!.Payload.IsSuccess.Should().BeTrue();
            captured.Payload.ServiceName.Should().Be("Language");
        }

        [Fact]
        public async Task Consume_WithoutTrackerId_DoesNotNotifyOnSuccess()
        {
            _migrationRepository.Setup(x => x.GetAllModulesAsync(It.IsAny<string>())).ReturnsAsync(new List<BlocksLanguageModule>());
            _migrationRepository.Setup(x => x.GetKeyRefsAsync(It.IsAny<string>())).ReturnsAsync(new List<SourceKeyRef>());

            await _consumer.Consume(Event(trackerId: null));

            _messageClient.Verify(x => x.SendToMassConsumerAsync(It.IsAny<ConsumerMessage<MigrationCompletionEvent>>()), Times.Never);
        }

        [Fact]
        public async Task Consume_Overwrite_MigratesAndCreatesTimelineWithPreviousData()
        {
            SetupModulesAndKeys(overwrite: true);

            await _consumer.Consume(Event(overwrite: true));

            _migrationRepository.Verify(x => x.BulkUpsertModulesByNameAsync(
                It.Is<List<BlocksLanguageModule>>(m => m.Count == 1 && m[0].ModuleName == "auth" && m[0].TenantId == "target"),
                It.IsAny<IReadOnlyList<BlocksLanguageModule>>(), "target", true), Times.Once);
            _migrationRepository.Verify(x => x.BulkUpsertKeysByModuleNameAndKeyNameAsync(
                It.Is<List<BlocksLanguageKey>>(k => k.Count == 1 && k[0].KeyName == "welcome" && k[0].ModuleId == "tm1"),
                It.IsAny<List<BlocksLanguageKey>>(), It.IsAny<Dictionary<string, string>>(), "target", true), Times.Once);
            _keyManagementService.Verify(x => x.CreateBulkKeyTimelineEntriesAsync(
                It.IsAny<IReadOnlyList<BlocksLanguageKey>>(), It.IsAny<IReadOnlyList<BlocksLanguageKey>>(),
                LogFromConstants.EnvironmentDataMigration, "target", It.IsAny<string>()), Times.Once);
        }

        [Fact]
        public async Task Consume_NotOverwrite_WithInsertedKeys_CreatesTimelineForInsertedOnly()
        {
            var inserted = new List<BlocksLanguageKey> { new BlocksLanguageKey { ItemId = "nk1", KeyName = "welcome", ModuleId = "tm1" } };
            SetupModulesAndKeys(overwrite: false, upsertResult: new BulkUpsertResult { InsertedKeys = inserted });

            await _consumer.Consume(Event(overwrite: false));

            _keyManagementService.Verify(x => x.CreateBulkKeyTimelineEntriesAsync(
                inserted, LogFromConstants.EnvironmentDataMigration, "target", It.IsAny<string>()), Times.Once);
            // The overwrite overload (with previous keys) must NOT be used.
            _keyManagementService.Verify(x => x.CreateBulkKeyTimelineEntriesAsync(
                It.IsAny<IReadOnlyList<BlocksLanguageKey>>(), It.IsAny<IReadOnlyList<BlocksLanguageKey>>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task Consume_NotOverwrite_WithNoInsertedKeys_DoesNotCreateTimeline()
        {
            SetupModulesAndKeys(overwrite: false, upsertResult: new BulkUpsertResult { InsertedKeys = new List<BlocksLanguageKey>() });

            await _consumer.Consume(Event(overwrite: false));

            _keyManagementService.Verify(x => x.CreateBulkKeyTimelineEntriesAsync(
                It.IsAny<IReadOnlyList<BlocksLanguageKey>>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task Consume_WhenRepositoryThrows_NotifiesFailureAndRethrows()
        {
            _migrationRepository.Setup(x => x.GetAllModulesAsync(It.IsAny<string>()))
                .ThrowsAsync(new InvalidOperationException("boom"));
            ConsumerMessage<MigrationCompletionEvent>? captured = null;
            _messageClient.Setup(x => x.SendToMassConsumerAsync(It.IsAny<ConsumerMessage<MigrationCompletionEvent>>()))
                .Callback<ConsumerMessage<MigrationCompletionEvent>>(m => captured = m)
                .Returns(Task.CompletedTask);

            var act = async () => await _consumer.Consume(Event());

            await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("boom");
            captured.Should().NotBeNull();
            captured!.Payload.IsSuccess.Should().BeFalse();
            captured.Payload.ErrorMessage.Should().Be("boom");
            _keyManagementService.Verify(x => x.PublishEnvironmentDataMigrationNotification(
                false, "tracker-1", "source", "target"), Times.Once);
        }

        private void SetupEmptySource()
        {
            _migrationRepository.Setup(x => x.GetAllModulesAsync(It.IsAny<string>())).ReturnsAsync(new List<BlocksLanguageModule>());
            _migrationRepository.Setup(x => x.GetKeyRefsAsync(It.IsAny<string>())).ReturnsAsync(new List<SourceKeyRef>());
        }

        [Fact]
        public async Task Consume_OnSuccess_MarksTrackerCompletedAndPublishesSuccessNotification()
        {
            SetupEmptySource();

            await _consumer.Consume(Event());

            _migrationRepository.Verify(x => x.UpdateMigrationTrackerAsync("tracker-1",
                It.Is<ServiceMigrationStatus>(st => st.IsCompleted && st.CompletedAt != null && st.ErrorMessage == null)), Times.Once);
            _keyManagementService.Verify(x => x.PublishEnvironmentDataMigrationNotification(
                true, "tracker-1", "source", "target"), Times.Once);
        }

        [Fact]
        public async Task Consume_WithoutTrackerId_NotifiesSuccessOnceWithoutUpdatingTheTracker()
        {
            SetupEmptySource();

            await _consumer.Consume(Event(trackerId: null));

            // Success is reported like failure (SPEC7 H6): the notification always, tracker steps only with a TrackerId.
            _migrationRepository.Verify(x => x.UpdateMigrationTrackerAsync(It.IsAny<string>(), It.IsAny<ServiceMigrationStatus>()), Times.Never);
            _messageClient.Verify(x => x.SendToMassConsumerAsync(It.IsAny<ConsumerMessage<MigrationCompletionEvent>>()), Times.Never);
            _keyManagementService.Verify(x => x.PublishEnvironmentDataMigrationNotification(
                true, null, "source", "target"), Times.Once);
            _keyManagementService.Verify(x => x.PublishEnvironmentDataMigrationNotification(
                It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<string>()), Times.Once);
        }

        [Fact]
        public async Task Consume_WhenSuccessReportFails_DoesNotMarkMigrationFailed()
        {
            SetupEmptySource();
            _messageClient.Setup(x => x.SendToMassConsumerAsync(It.IsAny<ConsumerMessage<MigrationCompletionEvent>>()))
                .ThrowsAsync(new InvalidOperationException("broker down"));
            var sent = new List<bool>();
            _keyManagementService.Setup(x => x.PublishEnvironmentDataMigrationNotification(
                    It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<string>()))
                .Callback<bool, string?, string, string>((ok, _, _, _) => sent.Add(ok))
                .Returns(Task.CompletedTask);

            await _consumer.Consume(Event());

            sent.Should().Equal(true);
            _keyManagementService.Verify(x => x.PublishEnvironmentDataMigrationNotification(
                false, It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task Consume_WhenMigrationFails_MarksTrackerFailedWithError()
        {
            _migrationRepository.Setup(x => x.GetAllModulesAsync(It.IsAny<string>()))
                .ThrowsAsync(new InvalidOperationException("boom"));

            var act = async () => await _consumer.Consume(Event());

            await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("boom");
            _migrationRepository.Verify(x => x.UpdateMigrationTrackerAsync("tracker-1",
                It.Is<ServiceMigrationStatus>(st => !st.IsCompleted && st.ErrorMessage == "boom")), Times.Once);
        }

        [Fact]
        public async Task Consume_WhenFailureReportStepsThrow_StillSendsAllStepsAndRethrowsOriginal()
        {
            _migrationRepository.Setup(x => x.GetAllModulesAsync(It.IsAny<string>()))
                .ThrowsAsync(new InvalidOperationException("boom"));
            _migrationRepository.Setup(x => x.UpdateMigrationTrackerAsync(It.IsAny<string>(), It.IsAny<ServiceMigrationStatus>()))
                .ThrowsAsync(new Exception("tracker down"));
            _messageClient.Setup(x => x.SendToMassConsumerAsync(It.IsAny<ConsumerMessage<MigrationCompletionEvent>>()))
                .ThrowsAsync(new Exception("broker down"));

            var act = async () => await _consumer.Consume(Event());

            await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("boom");
            _keyManagementService.Verify(x => x.PublishEnvironmentDataMigrationNotification(
                false, "tracker-1", "source", "target"), Times.Once);
        }

        [Fact]
        public async Task Consume_WhenMigrationFailsWithoutTrackerId_StillPublishesFailureNotification()
        {
            _migrationRepository.Setup(x => x.GetAllModulesAsync(It.IsAny<string>()))
                .ThrowsAsync(new InvalidOperationException("boom"));

            var act = async () => await _consumer.Consume(Event(trackerId: null));

            await act.Should().ThrowAsync<InvalidOperationException>();
            _messageClient.Verify(x => x.SendToMassConsumerAsync(It.IsAny<ConsumerMessage<MigrationCompletionEvent>>()), Times.Never);
            _keyManagementService.Verify(x => x.PublishEnvironmentDataMigrationNotification(
                false, null, "source", "target"), Times.Once);
        }

        // ---- Overwrite correctness and batched key copy (SPEC8) ----

        private void VerifyLogged(LogLevel level, string fragment, Func<Times>? times = null) =>
            _logger.Verify(x => x.Log(level, It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, _) => v.ToString()!.Contains(fragment)),
                It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()), times ?? Times.AtLeastOnce);

        private List<List<BlocksLanguageModule>> CaptureModuleWrites()
        {
            var writes = new List<List<BlocksLanguageModule>>();
            _migrationRepository.Setup(x => x.BulkUpsertModulesByNameAsync(
                    It.IsAny<List<BlocksLanguageModule>>(), It.IsAny<IReadOnlyList<BlocksLanguageModule>>(), "target", It.IsAny<bool>()))
                .Callback<List<BlocksLanguageModule>, IReadOnlyList<BlocksLanguageModule>, string, bool>((m, _, _, _) => writes.Add(m))
                .Returns(Task.CompletedTask);
            return writes;
        }

        private sealed class KeyFixture
        {
            public List<List<string>> FetchedIds { get; } = new();
            public List<List<(string ModuleName, string KeyName)>> Lookups { get; } = new();
            public List<List<BlocksLanguageKey>> Writes { get; } = new();
            public List<(int Count, string OperationId)> Timelines { get; } = new();
        }

        /// <summary>
        /// One source module "sm1" (common) mapped to target "tm1"; the given keys in it; the target keys returned
        /// by the lookups; every repository and timeline call captured.
        /// </summary>
        private KeyFixture SetupKeys(bool overwrite, List<BlocksLanguageKey> sourceKeys, List<BlocksLanguageKey>? targetKeys = null,
            List<BlocksLanguageModule>? sourceModules = null, List<BlocksLanguageModule>? targetModules = null,
            Func<int, Exception?>? failWrite = null, Func<List<string>, List<string>>? fetchFilter = null)
        {
            var fixture = new KeyFixture();
            targetKeys ??= new List<BlocksLanguageKey>();
            _migrationRepository.Setup(x => x.GetAllModulesAsync("source")).ReturnsAsync(sourceModules
                ?? new List<BlocksLanguageModule> { new BlocksLanguageModule { ItemId = "sm1", ModuleName = "common", Name = "Common" } });
            _migrationRepository.Setup(x => x.GetAllModulesAsync("target")).ReturnsAsync(targetModules
                ?? new List<BlocksLanguageModule> { new BlocksLanguageModule { ItemId = "tm1", ModuleName = "common", Name = "Common" } });
            _migrationRepository.Setup(x => x.GetExistingModulesByNamesAsync(It.IsAny<List<string>>(), "target"))
                .ReturnsAsync(new List<BlocksLanguageModule>());
            _migrationRepository.Setup(x => x.GetKeyRefsAsync("source")).ReturnsAsync(sourceKeys
                .OrderBy(k => k.ItemId, StringComparer.Ordinal)
                .Select(k => new SourceKeyRef(k.ItemId, k.ModuleId, k.KeyName, k.LastUpdateDate))
                .ToList());
            _migrationRepository.Setup(x => x.GetExistingKeysByItemIdsAsync(It.IsAny<List<string>>(), "source"))
                .ReturnsAsync((List<string> ids, string _) =>
                {
                    fixture.FetchedIds.Add(ids);
                    var returned = fetchFilter?.Invoke(ids) ?? ids;
                    return sourceKeys.Where(k => returned.Contains(k.ItemId)).ToList();
                });
            _migrationRepository.Setup(x => x.GetExistingKeysByModuleNameAndKeyNameAsync(
                    It.IsAny<List<(string, string)>>(), It.IsAny<Dictionary<string, string>>(), "target"))
                .ReturnsAsync((List<(string ModuleName, string KeyName)> pairs, Dictionary<string, string> map, string _) =>
                {
                    fixture.Lookups.Add(pairs);
                    var wanted = pairs.Select(p => (map[p.ModuleName], p.KeyName)).ToHashSet();
                    return targetKeys.Where(k => wanted.Contains((k.ModuleId, k.KeyName))).ToList();
                });
            _migrationRepository.Setup(x => x.BulkUpsertKeysByModuleNameAndKeyNameAsync(
                    It.IsAny<List<BlocksLanguageKey>>(), It.IsAny<List<BlocksLanguageKey>>(),
                    It.IsAny<Dictionary<string, string>>(), "target", overwrite))
                .ReturnsAsync((List<BlocksLanguageKey> keys, List<BlocksLanguageKey> existing, Dictionary<string, string> _, string _, bool _) =>
                {
                    fixture.Writes.Add(keys);
                    var error = failWrite?.Invoke(fixture.Writes.Count);
                    if (error != null) throw error;
                    var existingPairs = existing.Select(k => (k.ModuleId, k.KeyName)).ToHashSet();
                    var inserted = keys.Where(k => !existingPairs.Contains((k.ModuleId, k.KeyName))).ToList();
                    return new BulkUpsertResult { InsertedKeys = inserted, UpsertedKeys = overwrite ? keys : inserted };
                });
            _keyManagementService.Setup(x => x.CreateBulkKeyTimelineEntriesAsync(
                    It.IsAny<IReadOnlyList<BlocksLanguageKey>>(), It.IsAny<IReadOnlyList<BlocksLanguageKey>>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Callback<IReadOnlyList<BlocksLanguageKey>, IReadOnlyList<BlocksLanguageKey>, string, string, string>((k, _, _, _, op) => fixture.Timelines.Add((k.Count, op)))
                .Returns(Task.CompletedTask);
            _keyManagementService.Setup(x => x.CreateBulkKeyTimelineEntriesAsync(
                    It.IsAny<IReadOnlyList<BlocksLanguageKey>>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Callback<IReadOnlyList<BlocksLanguageKey>, string, string, string>((k, _, _, op) => fixture.Timelines.Add((k.Count, op)))
                .Returns(Task.CompletedTask);
            return fixture;
        }

        private static List<BlocksLanguageKey> SourceKeys(int count, string moduleId = "sm1") =>
            Enumerable.Range(0, count).Select(i => new BlocksLanguageKey
            {
                ItemId = $"sk{i:D6}", ModuleId = moduleId, KeyName = $"key{i}", Value = $"v{i}",
                LastUpdateDate = new DateTime(2026, 1, 1)
            }).ToList();

        [Fact]
        public async Task Source_modules_with_the_same_name_become_one_target_module_from_the_latest()
        {
            var writes = CaptureModuleWrites();
            var sourceModules = new List<BlocksLanguageModule>
            {
                new BlocksLanguageModule { ItemId = "m1", ModuleName = "common", Name = "Old", LastUpdateDate = new DateTime(2026, 1, 1) },
                new BlocksLanguageModule { ItemId = "m2", ModuleName = "common", Name = "New", LastUpdatedBy = "u2", LastUpdateDate = new DateTime(2026, 2, 1) },
                new BlocksLanguageModule { ItemId = "m3", ModuleName = "auth", Name = "Auth", LastUpdateDate = new DateTime(2026, 1, 1) }
            };
            SetupKeys(true, new List<BlocksLanguageKey>(), sourceModules: sourceModules);

            await _consumer.Consume(Event(overwrite: true));

            var written = writes.Single();
            written.Select(m => m.ModuleName).Should().Equal("common", "auth");
            written[0].Name.Should().Be("New");
            written[0].LastUpdatedBy.Should().Be("u2");
            VerifyLogged(LogLevel.Information, "Deduplicated 1 source modules with the same ModuleName");
        }

        [Fact]
        public async Task Source_modules_with_the_same_name_and_update_date_keep_the_smallest_ItemId()
        {
            var writes = CaptureModuleWrites();
            var date = new DateTime(2026, 1, 1);
            SetupKeys(true, new List<BlocksLanguageKey>(), sourceModules: new List<BlocksLanguageModule>
            {
                new BlocksLanguageModule { ItemId = "m9", ModuleName = "common", Name = "Nine", LastUpdateDate = date },
                new BlocksLanguageModule { ItemId = "m1", ModuleName = "common", Name = "One", LastUpdateDate = date }
            });

            await _consumer.Consume(Event(overwrite: true));

            writes.Single().Single().Name.Should().Be("One");
        }

        [Fact]
        public async Task A_target_with_duplicate_module_rows_updates_the_oldest_and_warns_once()
        {
            var writes = CaptureModuleWrites();
            SetupKeys(true, new List<BlocksLanguageKey>());
            var existing = new List<BlocksLanguageModule>
            {
                new BlocksLanguageModule { ItemId = "t2", ModuleName = "common", CreateDate = new DateTime(2025, 6, 1) },
                new BlocksLanguageModule { ItemId = "t1", ModuleName = "common", CreateDate = new DateTime(2025, 1, 1) }
            };
            _migrationRepository.Setup(x => x.GetExistingModulesByNamesAsync(It.IsAny<List<string>>(), "target")).ReturnsAsync(existing);

            await _consumer.Consume(Event(overwrite: true));

            var module = writes.Single().Single();
            module.ItemId.Should().Be("t1");
            module.CreateDate.Should().Be(new DateTime(2025, 1, 1));
            _migrationRepository.Verify(x => x.BulkUpsertModulesByNameAsync(
                It.IsAny<List<BlocksLanguageModule>>(), existing, "target", true), Times.Once);
            VerifyLogged(LogLevel.Warning, "has 1 module names with duplicate rows", Times.Once);
        }

        [Fact]
        public async Task Keys_under_source_modules_sharing_a_name_land_in_the_one_target_module()
        {
            var sourceModules = new List<BlocksLanguageModule>
            {
                new BlocksLanguageModule { ItemId = "m1", ModuleName = "common", LastUpdateDate = new DateTime(2026, 1, 1) },
                new BlocksLanguageModule { ItemId = "m2", ModuleName = "common", LastUpdateDate = new DateTime(2026, 2, 1) }
            };
            var keys = new List<BlocksLanguageKey>
            {
                new BlocksLanguageKey { ItemId = "k1", ModuleId = "m1", KeyName = "save" },
                new BlocksLanguageKey { ItemId = "k2", ModuleId = "m2", KeyName = "cancel" }
            };
            var fixture = SetupKeys(true, keys, sourceModules: sourceModules);

            await _consumer.Consume(Event(overwrite: true));

            fixture.Writes.Single().Select(k => (k.ModuleId, k.KeyName)).Should().BeEquivalentTo(new[] { ("tm1", "save"), ("tm1", "cancel") });
        }

        [Fact]
        public async Task A_target_with_duplicate_module_rows_receives_keys_under_the_oldest_row()
        {
            var fixture = SetupKeys(true, SourceKeys(1), targetModules: new List<BlocksLanguageModule>
            {
                new BlocksLanguageModule { ItemId = "t-new", ModuleName = "common", CreateDate = new DateTime(2025, 6, 1) },
                new BlocksLanguageModule { ItemId = "t-old", ModuleName = "common", CreateDate = new DateTime(2025, 1, 1) }
            });

            await _consumer.Consume(Event(overwrite: true));

            fixture.Writes.Single().Single().ModuleId.Should().Be("t-old");
        }

        [Fact]
        public async Task A_target_key_with_duplicate_rows_is_written_with_the_oldest_rows_id()
        {
            var targetKeys = new List<BlocksLanguageKey>
            {
                new BlocksLanguageKey { ItemId = "k2", ModuleId = "tm1", KeyName = "key0", CreateDate = new DateTime(2025, 3, 1) },
                new BlocksLanguageKey { ItemId = "k1", ModuleId = "tm1", KeyName = "key0", CreateDate = new DateTime(2025, 1, 1), CreatedBy = "first" }
            };
            var fixture = SetupKeys(true, SourceKeys(1), targetKeys);

            await _consumer.Consume(Event(overwrite: true));

            var key = fixture.Writes.Single().Single();
            key.ItemId.Should().Be("k1");
            key.CreatedBy.Should().Be("first");
        }

        [Fact]
        public async Task Duplicate_source_keys_with_the_same_update_date_keep_the_smallest_ItemId()
        {
            var date = new DateTime(2026, 1, 1);
            var fixture = SetupKeys(true, new List<BlocksLanguageKey>
            {
                new BlocksLanguageKey { ItemId = "kb", ModuleId = "sm1", KeyName = "save", Value = "B", LastUpdateDate = date },
                new BlocksLanguageKey { ItemId = "ka", ModuleId = "sm1", KeyName = " save", Value = "A", LastUpdateDate = date },
                new BlocksLanguageKey { ItemId = "kc", ModuleId = "sm1", KeyName = "save", Value = "C", LastUpdateDate = date.AddDays(-1) }
            });

            await _consumer.Consume(Event(overwrite: true));

            fixture.Writes.Single().Single().Value.Should().Be("A");
            fixture.FetchedIds.Single().Should().Equal("ka");
            VerifyLogged(LogLevel.Information, "Deduplicated 2 keys");
        }

        [Theory]
        [InlineData(0, new int[0])]
        [InlineData(1, new[] { 1 })]
        [InlineData(1000, new[] { 1000 })]
        [InlineData(1001, new[] { 1000, 1 })]
        [InlineData(2500, new[] { 1000, 1000, 500 })]
        public async Task Keys_are_copied_in_batches_of_at_most_1000(int keyCount, int[] expectedBatches)
        {
            var fixture = SetupKeys(true, SourceKeys(keyCount));

            await _consumer.Consume(Event(overwrite: true));

            fixture.FetchedIds.Select(ids => ids.Count).Should().Equal(expectedBatches);
            fixture.Lookups.Select(pairs => pairs.Count).Should().Equal(expectedBatches);
            fixture.Writes.Select(keys => keys.Count).Should().Equal(expectedBatches);
            fixture.Timelines.Select(t => t.Count).Should().Equal(expectedBatches);
            fixture.Timelines.Select(t => t.OperationId).Distinct().Should().HaveCount(expectedBatches.Length == 0 ? 0 : 1);
            // Batches follow ItemId order, and every key is copied once.
            fixture.FetchedIds.SelectMany(ids => ids).Should().BeInAscendingOrder(StringComparer.Ordinal).And.OnlyHaveUniqueItems().And.HaveCount(keyCount);
            _migrationRepository.Verify(x => x.GetAllKeysAsync(It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task Overwrite_batches_pass_each_batchs_previous_data_to_the_timeline()
        {
            var targetKeys = new List<BlocksLanguageKey> { new BlocksLanguageKey { ItemId = "t5", ModuleId = "tm1", KeyName = "key1500" } };
            var previous = new List<IReadOnlyList<BlocksLanguageKey>>();
            var fixture = SetupKeys(true, SourceKeys(2000), targetKeys);
            _keyManagementService.Setup(x => x.CreateBulkKeyTimelineEntriesAsync(
                    It.IsAny<IReadOnlyList<BlocksLanguageKey>>(), It.IsAny<IReadOnlyList<BlocksLanguageKey>>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Callback<IReadOnlyList<BlocksLanguageKey>, IReadOnlyList<BlocksLanguageKey>, string, string, string>((_, p, _, _, _) => previous.Add(p))
                .Returns(Task.CompletedTask);

            await _consumer.Consume(Event(overwrite: true));

            previous.Should().HaveCount(2);
            previous.SelectMany(p => p).Should().ContainSingle().Which.ItemId.Should().Be("t5");
            fixture.Writes.SelectMany(w => w).Single(k => k.KeyName == "key1500").ItemId.Should().Be("t5");
        }

        [Fact]
        public async Task Without_overwrite_only_inserted_keys_get_timelines_under_one_operation_id()
        {
            var keys = SourceKeys(2500);
            var targetKeys = keys.Take(1200).Select(k => new BlocksLanguageKey { ItemId = "t-" + k.ItemId, ModuleId = "tm1", KeyName = k.KeyName }).ToList();
            var fixture = SetupKeys(false, keys, targetKeys);

            await _consumer.Consume(Event(overwrite: false));

            fixture.Timelines.Sum(t => t.Count).Should().Be(1300);
            fixture.Timelines.Select(t => t.OperationId).Distinct().Should().ContainSingle();
            _keyManagementService.Verify(x => x.CreateBulkKeyTimelineEntriesAsync(
                It.IsAny<IReadOnlyList<BlocksLanguageKey>>(), It.IsAny<IReadOnlyList<BlocksLanguageKey>>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            VerifyLogged(LogLevel.Information, "BlocksLanguageKey migration completed from source to target: bulk inserted new 1300 keys");
        }

        [Fact]
        public async Task Each_run_uses_its_own_operation_id()
        {
            var fixture = SetupKeys(true, SourceKeys(3));

            await _consumer.Consume(Event(overwrite: true));
            await _consumer.Consume(Event(overwrite: true));

            fixture.Timelines.Select(t => t.OperationId).Distinct().Should().HaveCount(2);
        }

        [Fact]
        public async Task A_key_deleted_from_the_source_after_its_reference_was_read_is_skipped()
        {
            var fixture = SetupKeys(true, SourceKeys(5), fetchFilter: ids => ids.Where(id => id != "sk000002").ToList());

            await _consumer.Consume(Event(overwrite: true));

            fixture.Writes.Single().Select(k => k.KeyName).Should().Equal("key0", "key1", "key3", "key4");
            VerifyLogged(LogLevel.Warning, "Skipped 1 keys: 0 due to missing module mapping in target environment, 1 deleted from source project source", Times.Once);
            _migrationRepository.Verify(x => x.UpdateMigrationTrackerAsync("tracker-1",
                It.Is<ServiceMigrationStatus>(st => st.IsCompleted)), Times.Once);
        }

        [Fact]
        public async Task A_batch_whose_keys_were_all_deleted_writes_nothing()
        {
            var fixture = SetupKeys(true, SourceKeys(3), fetchFilter: _ => new List<string>());

            await _consumer.Consume(Event(overwrite: true));

            fixture.Lookups.Should().BeEmpty();
            fixture.Writes.Should().BeEmpty();
            fixture.Timelines.Should().BeEmpty();
            VerifyLogged(LogLevel.Warning, "Skipped 3 keys: 0 due to missing module mapping in target environment, 3 deleted", Times.Once);
        }

        [Fact]
        public async Task Keys_whose_module_has_no_target_module_are_skipped_and_counted()
        {
            var sourceModules = new List<BlocksLanguageModule>
            {
                new BlocksLanguageModule { ItemId = "sm1", ModuleName = "common" },
                new BlocksLanguageModule { ItemId = "sm2", ModuleName = "only-in-source" }
            };
            var keys = SourceKeys(2).Concat(SourceKeys(3, "sm2").Select(k => { k.ItemId = "x" + k.ItemId; return k; }))
                .Append(new BlocksLanguageKey { ItemId = "orphan", ModuleId = "missing", KeyName = "o" }).ToList();
            var fixture = SetupKeys(true, keys, sourceModules: sourceModules);

            await _consumer.Consume(Event(overwrite: true));

            fixture.Writes.Single().Should().HaveCount(2);
            VerifyLogged(LogLevel.Warning, "Skipped 4 keys: 4 due to missing module mapping in target environment, 0 deleted", Times.Once);
        }

        [Fact]
        public async Task Keys_deleted_between_reads_are_included_in_the_one_skipped_count()
        {
            // C2 + C3: 4 keys without a target module and 2 keys deleted from the source after their references
            // were read are reported in one skipped total.
            var sourceModules = new List<BlocksLanguageModule>
            {
                new BlocksLanguageModule { ItemId = "sm1", ModuleName = "common" },
                new BlocksLanguageModule { ItemId = "sm2", ModuleName = "only-in-source" }
            };
            var keys = SourceKeys(5).Concat(SourceKeys(4, "sm2").Select(k => { k.ItemId = "x" + k.ItemId; return k; })).ToList();
            var fixture = SetupKeys(true, keys, sourceModules: sourceModules,
                fetchFilter: ids => ids.Where(id => id != "sk000001" && id != "sk000003").ToList());

            await _consumer.Consume(Event(overwrite: true));

            fixture.Writes.Single().Select(k => k.KeyName).Should().Equal("key0", "key2", "key4");
            VerifyLogged(LogLevel.Warning,
                "Skipped 6 keys: 4 due to missing module mapping in target environment, 2 deleted from source project source", Times.Once);
            VerifyLogged(LogLevel.Warning, "Skipped", Times.Once);
            _migrationRepository.Verify(x => x.UpdateMigrationTrackerAsync("tracker-1",
                It.Is<ServiceMigrationStatus>(st => st.IsCompleted)), Times.Once);
        }

        [Fact]
        public async Task A_failing_batch_stops_the_run_keeps_earlier_batches_and_reports_failure()
        {
            var fixture = SetupKeys(true, SourceKeys(2500),
                failWrite: call => call == 2 ? new MongoException("write failed") : null);

            var act = async () => await _consumer.Consume(Event(overwrite: true));

            await act.Should().ThrowAsync<MongoException>().WithMessage("write failed");
            fixture.Writes.Should().HaveCount(2);
            fixture.Timelines.Select(t => t.Count).Should().Equal(1000);
            _migrationRepository.Verify(x => x.UpdateMigrationTrackerAsync("tracker-1",
                It.Is<ServiceMigrationStatus>(st => !st.IsCompleted && st.ErrorMessage == "write failed")), Times.Once);
        }

        [Fact]
        public async Task The_untrimmed_count_runs_once_before_the_first_batch_over_all_target_modules()
        {
            var order = new List<string>();
            var fixture = SetupKeys(true, SourceKeys(1500));
            _migrationRepository.Setup(x => x.CountUntrimmedKeyNamesAsync(It.IsAny<IEnumerable<string>>(), "target"))
                .Callback(() => order.Add("count"))
                .ReturnsAsync(0);
            _migrationRepository.Setup(x => x.GetExistingKeysByItemIdsAsync(It.IsAny<List<string>>(), "source"))
                .Callback(() => order.Add("batch"))
                .ReturnsAsync(new List<BlocksLanguageKey>());

            await _consumer.Consume(Event(overwrite: true));

            order.Should().Equal("count", "batch", "batch");
            _migrationRepository.Verify(x => x.CountUntrimmedKeyNamesAsync(
                It.Is<IEnumerable<string>>(ids => ids.SequenceEqual(new[] { "tm1" })), "target"), Times.Once);
        }
    }
}
