using System.Text.Json;
using Blocks.Genesis;
using FluentAssertions;
using FluentValidation;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Services.UilmStorage;
using Localization.DomainService.Tests.Shared;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using BlocksLanguage = Localization.DomainService.Repositories.BlocksLanguage;
using LanguageModel = Localization.DomainService.Services.Language;

namespace Localization.DomainService.Tests
{
    /// <summary>Language delete around the published-file cleanup (spec 6.4; H4–H6, C2, C11).</summary>
    public class LanguageManagementServiceCleanupTests
    {
        private readonly Mock<ILanguageRepository> _repo = new();
        private readonly Mock<IActionPublisher> _actions = new();
        private readonly Mock<IUilmPublishedFileCleaner> _cleaner = new();
        private readonly Mock<ILogger<LanguageManagementService>> _logger = new();
        private readonly List<string> _calls = new();
        private readonly LanguageManagementService _service;

        private static BlocksLanguage German() => new() { ItemId = "b", LanguageName = "German", LanguageCode = "de-DE" };

        public LanguageManagementServiceCleanupTests()
        {
            TestBlocksContext.Set("lang-tenant");
            _logger.Setup(l => l.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
            _repo.Setup(r => r.EnsureIndexesAsync()).ReturnsAsync(true);
            _repo.Setup(r => r.GetLanguageByNameAsync("German")).ReturnsAsync(German());
            _repo.Setup(r => r.DeleteNonDefaultAsync("b")).Callback(() => _calls.Add("delete")).ReturnsAsync(true);
            _actions.Setup(a => a.PublishAsync(It.IsAny<string>(), It.IsAny<object?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .Callback<string, object?, string?, CancellationToken>((name, data, _, _) => _calls.Add($"action {name} {JsonSerializer.Serialize(data)}"))
                .Returns(Task.CompletedTask);
            _cleaner.Setup(c => c.RemoveLanguageAsync(It.IsAny<string>(), It.IsAny<DateTime>()))
                .Callback(() => _calls.Add("cleanup"))
                .ReturnsAsync(new UilmCleanupResult(200, 200, 0));
            _service = new LanguageManagementService(Mock.Of<IValidator<LanguageModel>>(), _logger.Object, _repo.Object, _actions.Object, _cleaner.Object);
        }

        private static string Removed(string code) =>
            $"action localization.language.changed {{\"projectKey\":\"lang-tenant\",\"language\":\"{code}\",\"change\":\"removed\"}}";

        [Fact]
        public async Task Delete_RemovesTheLanguagesPublishedFiles_ThenPublishesTheActionAsToday_H4_H6()
        {
            var before = DateTime.UtcNow;

            var result = await _service.DeleteAsync(new DeleteLanguageRequest { LanguageName = "German" });

            result.IsSuccess.Should().BeTrue();
            _calls.Should().Equal("delete", "cleanup", Removed("de-DE"));
            _cleaner.Verify(c => c.RemoveLanguageAsync("de-DE", It.Is<DateTime>(t => t >= before && t <= DateTime.UtcNow)), Times.Once);
        }

        [Fact]
        public async Task Delete_TakesTheCutoffBeforeTheRowIsDeleted_C3()
        {
            DateTime? deletedAt = null;
            _repo.Setup(r => r.DeleteNonDefaultAsync("b")).Callback(() => deletedAt = DateTime.UtcNow).ReturnsAsync(true);

            await _service.DeleteAsync(new DeleteLanguageRequest { LanguageName = "German" });

            _cleaner.Verify(c => c.RemoveLanguageAsync("de-DE", It.Is<DateTime>(t => t <= deletedAt)), Times.Once);
        }

        [Fact]
        public async Task Delete_NeverTouchesTheKeysStoredTranslations_H5()
        {
            await _service.DeleteAsync(new DeleteLanguageRequest { LanguageName = "German" });

            // The service has no key repository: only the language row and the published files change.
            typeof(LanguageManagementService).GetConstructors().Single().GetParameters()
                .Select(p => p.ParameterType).Should().NotContain(typeof(IKeyRepository));
            _cleaner.Verify(c => c.RemoveLanguageAsync("de-DE", It.IsAny<DateTime>()), Times.Once);
            _cleaner.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task Delete_WhenTheCleanupThrows_StillSucceeds_LogsOneError_AndPublishesTheAction_C2()
        {
            _cleaner.Setup(c => c.RemoveLanguageAsync(It.IsAny<string>(), It.IsAny<DateTime>())).ThrowsAsync(new InvalidOperationException("db down"));

            var result = await _service.DeleteAsync(new DeleteLanguageRequest { LanguageName = "German" });

            result.IsSuccess.Should().BeTrue();
            _calls.Should().Equal("delete", Removed("de-DE"));
            _logger.VerifyLog(LogLevel.Error, "Language de-DE was deleted, but its published files were not removed");
        }

        [Fact]
        public async Task Delete_NotFound_RemovesNoFile_C11()
        {
            (await _service.DeleteAsync(new DeleteLanguageRequest { LanguageName = "x" })).IsSuccess.Should().BeFalse();

            _cleaner.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task Delete_DefaultLanguage_RemovesNoFile_C11()
        {
            _repo.Setup(r => r.GetLanguageByNameAsync("English"))
                .ReturnsAsync(new BlocksLanguage { ItemId = "a", LanguageName = "English", LanguageCode = "en-US", IsDefault = true });

            (await _service.DeleteAsync(new DeleteLanguageRequest { LanguageName = "English" })).IsSuccess.Should().BeFalse();

            _cleaner.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task Delete_ChangedConcurrently_RemovesNoFile_C11()
        {
            _repo.Setup(r => r.DeleteNonDefaultAsync("b")).ReturnsAsync(false);
            _repo.Setup(r => r.GetLanguageByIdAsync("b")).ReturnsAsync((BlocksLanguage?)null);

            (await _service.DeleteAsync(new DeleteLanguageRequest { LanguageName = "German" })).IsSuccess.Should().BeFalse();

            _cleaner.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task Delete_DatabaseError_RemovesNoFile_C11()
        {
            _repo.Setup(r => r.DeleteNonDefaultAsync("b")).ThrowsAsync(new InvalidOperationException("boom"));

            (await _service.DeleteAsync(new DeleteLanguageRequest { LanguageName = "German" })).IsSuccess.Should().BeFalse();

            _cleaner.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task Delete_WithoutACleaner_BehavesAsBefore()
        {
            var service = new LanguageManagementService(Mock.Of<IValidator<LanguageModel>>(), _logger.Object, _repo.Object, _actions.Object);

            (await service.DeleteAsync(new DeleteLanguageRequest { LanguageName = "German" })).IsSuccess.Should().BeTrue();

            _calls.Should().Equal("delete", Removed("de-DE"));
        }
    }
}
