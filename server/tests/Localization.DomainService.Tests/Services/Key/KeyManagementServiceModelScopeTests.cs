using System.Linq.Expressions;
using Blocks.Genesis;
using FluentAssertions;
using FluentValidation;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Shared.Events;
using Localization.DomainService.Tests.Shared;
using Microsoft.Extensions.Logging;
using Moq;
using StorageDriver;
using Xunit;
using KeyModel = Localization.DomainService.Services.Key;

namespace Localization.DomainService.Tests.Services.Key
{
    /// <summary>
    /// Spec #374 §6.6 (H8, P4, A4): Translate All (all pages), one bulk-translate event and one translate-one-key event
    /// each open exactly one model scope before their first AI call and dispose it when they end, also when they fail.
    /// </summary>
    public class KeyManagementServiceModelScopeTests
    {
        private const string Tenant = "scope-374-keys";

        private readonly Mock<IKeyRepository> _keyRepository = new();
        private readonly Mock<ILanguageManagementService> _languages = new();
        private readonly Mock<IAssistantService> _assistant = new();
        private readonly Mock<IGlossaryTerminologyService> _terminology = new();
        private readonly List<string> _events = new();
        private readonly KeyManagementService _service;

        private sealed class TrackedScope(List<string> events) : IAsyncDisposable
        {
            public ValueTask DisposeAsync()
            {
                lock (events) events.Add("scope-disposed");
                return ValueTask.CompletedTask;
            }
        }

        public KeyManagementServiceModelScopeTests()
        {
            TestBlocksContext.Set(Tenant);
            var storageDriver = new Mock<IStorageDriverService>();
            var timelines = new Mock<IKeyTimelineRepository>();
            _keyRepository.SetupTranslatedWrites();
            timelines.Setup(t => t.BulkSaveKeyTimelinesAsync(It.IsAny<List<KeyTimeline>>(), It.IsAny<string>())).Returns(Task.CompletedTask);
            _assistant.Setup(a => a.BeginModelScopeAsync()).Returns(() =>
            {
                lock (_events) _events.Add("scope-opened");
                return Task.FromResult<IAsyncDisposable>(new TrackedScope(_events));
            });
            _assistant.Setup(a => a.SuggestTranslation(It.IsAny<SuggestLanguageRequest>())).Returns((SuggestLanguageRequest request) =>
            {
                lock (_events) _events.Add("single");
                return Task.FromResult(new SuggestionResult { Content = "one " + request.SourceText });
            });
            _assistant.Setup(a => a.SuggestTranslations(It.IsAny<IReadOnlyList<SuggestLanguageRequest>>())).Returns((IReadOnlyList<SuggestLanguageRequest> queries) =>
            {
                lock (_events) _events.Add("batch");
                return Task.FromResult(new BatchSuggestionResult
                {
                    Results = queries.Select(q => new SuggestionResult { Content = "batch " + q.SourceText, Validated = true }).ToList(),
                    Stats = new BatchSuggestionStats()
                });
            });
            _languages.Setup(l => l.GetLanguagesAsync()).ReturnsAsync(new List<Language>
            {
                new() { LanguageCode = "l1", LanguageName = "Default language", IsDefault = true },
                new() { LanguageCode = "l2", LanguageName = "Second language" }
            });
            var serviceProvider = new Mock<IServiceProvider>();
            serviceProvider.Setup(x => x.GetService(typeof(IGlossaryTerminologyService))).Returns(_terminology.Object);
            _terminology.SetupGet(t => t.IsEnforcementEnabled).Returns(true);

            _service = new KeyManagementService(
                _keyRepository.Object,
                timelines.Object,
                new Mock<ILanguageFileGenerationHistoryRepository>().Object,
                new Mock<IValidator<KeyModel>>().Object,
                new Mock<ILogger<KeyManagementService>>().Object,
                _languages.Object,
                new Mock<IModuleManagementService>().Object,
                new Mock<IMessageClient>().Object,
                _assistant.Object,
                storageDriver.Object,
                new StorageHelper(new Mock<ILogger<StorageHelper>>().Object, storageDriver.Object),
                serviceProvider.Object,
                new Mock<INotificationService>().Object,
                new Mock<IGlossaryRepository>().Object);
        }

        private static BlocksLanguageKey Key(string itemId) => new()
        {
            ItemId = itemId,
            KeyName = "key_" + itemId,
            ModuleId = "m1",
            LastUpdateDate = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
            Resources = new[] { new Resource { Culture = "l1", Value = "Text " + itemId }, new Resource { Culture = "l2", Value = "" } }
        };

        private void StoredKeys(params BlocksLanguageKey[] keys)
        {
            _keyRepository.Setup(r => r.GetKeysByIdsAsync(It.IsAny<IReadOnlyCollection<string>>()))
                .ReturnsAsync((IReadOnlyCollection<string> ids) => keys.Where(k => ids.Contains(k.ItemId)).ToList());
            _keyRepository.Setup(r => r.GetUilmResourceKey(It.IsAny<Expression<Func<BlocksLanguageKey, bool>>>(), It.IsAny<string>()))
                .ReturnsAsync((Expression<Func<BlocksLanguageKey, bool>> filter, string _) => keys.FirstOrDefault(filter.Compile())!);
        }

        [Fact]
        public async Task H8_P4_Translate_All_opens_one_scope_for_all_its_pages_and_disposes_it_at_the_end()
        {
            var full = Enumerable.Range(0, KeyManagementService.ChangeAllPageSize).Select(i => Key("a" + i)).ToList();
            _keyRepository.SetupSequence(r => r.GetUilmResourceKeysAfterAsync(It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<string?>()))
                .ReturnsAsync(full)
                .ReturnsAsync(new List<BlocksLanguageKey> { Key("b1") });

            var result = await _service.ChangeAll(new TranslateAllEvent { MessageCoRelationId = "cor", ProjectKey = Tenant, DefaultLanguage = "l1" });

            result.Succeeded.Should().BeTrue();
            _events.Should().Equal("scope-opened", "batch", "batch", "scope-disposed");
            _assistant.Verify(a => a.BeginModelScopeAsync(), Times.Once);
        }

        [Fact]
        public async Task H8_P4_a_bulk_translate_event_opens_one_scope()
        {
            StoredKeys(Key("k1"), Key("k2"));

            var result = await _service.TranslateBlocksLanguageKeys(new TranslateBlocksLanguageKeysEvent
            {
                MessageCoRelationId = "cor", ProjectKey = Tenant, DefaultLanguage = "l1", KeyIds = new List<string> { "k1", "k2" }, OperationId = "op"
            });

            result.Succeeded.Should().BeTrue();
            _events.Should().Equal("scope-opened", "batch", "scope-disposed");
        }

        [Fact]
        public async Task H8_P4_a_translate_one_key_event_opens_one_scope()
        {
            StoredKeys(Key("k1"));

            var result = await _service.TranslateBlocksLanguageKey(new TranslateBlocksLanguageKeyEvent
            {
                MessageCoRelationId = "cor", ProjectKey = Tenant, DefaultLanguage = "l1", KeyId = "k1"
            });

            result.Succeeded.Should().BeTrue();
            _events.Should().Equal("scope-opened", "single", "scope-disposed");
        }

        [Fact]
        public async Task The_scope_is_disposed_when_a_job_fails()
        {
            _keyRepository.Setup(r => r.GetKeysByIdsAsync(It.IsAny<IReadOnlyCollection<string>>())).ThrowsAsync(new TimeoutException("db"));
            _keyRepository.Setup(r => r.GetUilmResourceKey(It.IsAny<Expression<Func<BlocksLanguageKey, bool>>>(), It.IsAny<string>()))
                .ThrowsAsync(new TimeoutException("db"));
            _keyRepository.Setup(r => r.GetUilmResourceKeysAfterAsync(It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<string?>()))
                .ThrowsAsync(new TimeoutException("db"));

            (await _service.TranslateBlocksLanguageKeys(new TranslateBlocksLanguageKeysEvent { MessageCoRelationId = "cor", OperationId = "op", ProjectKey = Tenant, DefaultLanguage = "l1", KeyIds = new List<string> { "k1" } }))
                .Succeeded.Should().BeFalse();
            (await _service.TranslateBlocksLanguageKey(new TranslateBlocksLanguageKeyEvent { MessageCoRelationId = "cor", ProjectKey = Tenant, DefaultLanguage = "l1", KeyId = "k1" }))
                .Succeeded.Should().BeFalse();
            var act = () => _service.ChangeAll(new TranslateAllEvent { MessageCoRelationId = "cor", ProjectKey = Tenant, DefaultLanguage = "l1" });
            await act.Should().ThrowAsync<TimeoutException>();

            _events.Should().Equal("scope-opened", "scope-disposed", "scope-opened", "scope-disposed", "scope-opened", "scope-disposed");
        }
    }
}
