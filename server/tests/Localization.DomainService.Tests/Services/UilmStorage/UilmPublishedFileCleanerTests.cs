using FluentAssertions;
using Localization.DomainService.Repositories;
using Localization.DomainService.Repositories.UilmStorage;
using Localization.DomainService.Services;
using Localization.DomainService.Services.UilmStorage;
using Localization.DomainService.Tests.Shared;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Localization.DomainService.Tests.Services.UilmStorage
{
    /// <summary>The published-file cleaner's filters, skip rules, retire arguments and logs (spec 6.1; H3, H13, C3, C4, C12, C16).</summary>
    public class UilmPublishedFileCleanerTests
    {
        private readonly Mock<IKeyRepository> _keys = new();
        private readonly Mock<IModuleRepository> _modules = new();
        private readonly Mock<IUilmStoredFileRepository> _ledger = new();
        private readonly Mock<ILogger<UilmPublishedFileCleaner>> _logger = new();
        private readonly ManualTimeProvider _time = new();
        private readonly UilmPublishedFileCleaner _cleaner;

        public UilmPublishedFileCleanerTests()
        {
            _logger.Setup(l => l.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
            var infrastructure = new UilmStorageInfrastructure(new UilmStorageOptions(), Mock.Of<IHttpClientFactory>(), _time);
            _cleaner = new UilmPublishedFileCleaner(_keys.Object, _modules.Object, _ledger.Object, infrastructure, _logger.Object);
        }

        private DateTime Now => _time.GetUtcNow().UtcDateTime;

        private static UilmFile Row(string module, string language, string? fileId) => new()
        {
            Id = UilmFile.PointerId(module, language), ModuleName = module, Language = language, FileId = fileId
        };

        private void ModulesNamed(params string?[] names) =>
            _modules.Setup(m => m.GetAllAsync()).ReturnsAsync(names.Select((n, i) => new BlocksLanguageModule { ItemId = "m" + i, ModuleName = n! }).ToList());

        // ---- RemoveModuleAsync ----

        [Fact]
        public async Task RemoveModule_DeletesTheModulesRows_RetiresTheirDistinctFiles_AfterTheGracePeriod_H3()
        {
            var before = Now.AddSeconds(-5);
            _keys.Setup(k => k.DeleteUilmFilesOfModuleAsync("Checkout", before)).ReturnsAsync(new List<UilmFile>
            {
                Row("Checkout", "en-US", "f1"), Row("Checkout", "de-DE", "f2"), Row("Checkout", "key", null), Row("Checkout", "fr-FR", "f1")
            });

            var result = await _cleaner.RemoveModuleAsync("Checkout", before);

            result.Should().Be(new UilmCleanupResult(4, 2, 0));
            _ledger.Verify(l => l.RetireAsync(It.Is<IReadOnlyCollection<string>>(ids => ids.SequenceEqual(new[] { "f1", "f2" })), Now + TimeSpan.FromHours(24)), Times.Once);
        }

        [Fact]
        public async Task RemoveModule_LogsOneInformationLine_WithReasonAndCounts_NoContent_H13()
        {
            _keys.Setup(k => k.DeleteUilmFilesOfModuleAsync("Check\r\nout", It.IsAny<DateTime>()))
                .ReturnsAsync(new List<UilmFile> { Row("Check\r\nout", "en-US", "f1") });

            await _cleaner.RemoveModuleAsync("Check\r\nout", Now);

            _logger.LoggedMessages().Should().ContainSingle()
                .Which.Should().Be("UILM cleanup module-deleted: removed 1 pointers, retired 1 files (Checkout)");
        }

        [Fact]
        public async Task RemoveModule_NothingFound_RetiresNothing_AndLogsNothing()
        {
            _keys.Setup(k => k.DeleteUilmFilesOfModuleAsync("Empty", It.IsAny<DateTime>())).ReturnsAsync(new List<UilmFile>());

            (await _cleaner.RemoveModuleAsync("Empty", Now)).Should().Be(default(UilmCleanupResult));

            _ledger.Verify(l => l.RetireAsync(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<DateTime>()), Times.Never);
            _logger.LoggedMessages().Should().BeEmpty();
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public async Task RemoveModule_BlankName_RemovesNothing_AndWarns_C12(string? name)
        {
            (await _cleaner.RemoveModuleAsync(name!, Now)).Should().Be(default(UilmCleanupResult));

            _keys.Verify(k => k.DeleteUilmFilesOfModuleAsync(It.IsAny<string>(), It.IsAny<DateTime>()), Times.Never);
            _logger.VerifyLog(LogLevel.Warning, "UILM cleanup module-deleted skipped: the module name is blank");
        }

        [Fact]
        public async Task RemoveModule_PassesTheDeletesTimeAsTheCutoff_C3()
        {
            var cutoff = new DateTime(2026, 11, 4, 9, 59, 0, DateTimeKind.Utc);
            _keys.Setup(k => k.DeleteUilmFilesOfModuleAsync("Checkout", cutoff)).ReturnsAsync(new List<UilmFile>());

            await _cleaner.RemoveModuleAsync("Checkout", cutoff);

            _keys.Verify(k => k.DeleteUilmFilesOfModuleAsync("Checkout", cutoff), Times.Once);
        }

        [Fact]
        public async Task Remove_DatabaseError_IsThrown()
        {
            _keys.Setup(k => k.DeleteUilmFilesOfModuleAsync(It.IsAny<string>(), It.IsAny<DateTime>())).ThrowsAsync(new InvalidOperationException("db down"));

            await FluentActions.Awaiting(() => _cleaner.RemoveModuleAsync("Checkout", Now)).Should().ThrowAsync<InvalidOperationException>();
        }

        // ---- RemoveLanguageAsync ----

        [Fact]
        public async Task RemoveLanguage_DeletesTheLanguagesRows_AndRetiresTheirFiles_H3()
        {
            _keys.Setup(k => k.DeleteUilmFilesOfLanguageAsync("de-DE", It.IsAny<DateTime>()))
                .ReturnsAsync(new List<UilmFile> { Row("a", "de-DE", "f1"), Row("b", "de-DE", "f2"), Row("c", "de-DE", null) });

            var result = await _cleaner.RemoveLanguageAsync("de-DE", Now);

            result.Should().Be(new UilmCleanupResult(3, 2, 0));
            _ledger.Verify(l => l.RetireAsync(It.Is<IReadOnlyCollection<string>>(ids => ids.Count == 2), Now + TimeSpan.FromHours(24)), Times.Once);
            _logger.VerifyLog(LogLevel.Information, "UILM cleanup language-deleted: removed 3 pointers, retired 2 files (de-DE)");
        }

        [Theory]
        [InlineData("key")]
        [InlineData("")]
        [InlineData(" ")]
        [InlineData(null)]
        public async Task RemoveLanguage_KeyFileOrBlankCode_RemovesNothing_C12(string? code)
        {
            (await _cleaner.RemoveLanguageAsync(code!, Now)).Should().Be(default(UilmCleanupResult));

            _keys.Verify(k => k.DeleteUilmFilesOfLanguageAsync(It.IsAny<string>(), It.IsAny<DateTime>()), Times.Never);
        }

        // ---- RemoveDeletedModulesAsync ----

        [Fact]
        public async Task Prune_PassesTheExistingNames_TheRunsVersion_AndItsStartTime_H7()
        {
            ModulesNamed("auth", "billing", "", null, "auth");
            var start = Now;
            _keys.Setup(k => k.DeleteUilmFilesOfOtherModulesAsync(It.IsAny<IReadOnlyCollection<string>>(), 42, start, UilmPublishedFileCleaner.PrunePageSize))
                .ReturnsAsync(new List<UilmFile> { Row("old", "en-US", "f1"), Row("old", "key", "f2") });

            var result = await _cleaner.RemoveDeletedModulesAsync(42);

            result.Should().Be(new UilmCleanupResult(2, 2, 0));
            _keys.Verify(k => k.DeleteUilmFilesOfOtherModulesAsync(
                It.Is<IReadOnlyCollection<string>>(n => n.SequenceEqual(new[] { "auth", "billing" })), 42, start, UilmPublishedFileCleaner.PrunePageSize), Times.Once);
            _keys.Verify(k => k.CountUilmFilesOfOtherModulesAsync(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<int>(), It.IsAny<DateTime>()), Times.Never);
            _logger.VerifyLog(LogLevel.Information, "UILM cleanup module-pruned: removed 2 pointers, retired 2 files (module names that no longer exist)");
        }

        [Fact]
        public async Task Prune_NoOrphans_IsOneFind_AndLogsNothing()
        {
            ModulesNamed("auth");
            _keys.Setup(k => k.DeleteUilmFilesOfOtherModulesAsync(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<int>(), It.IsAny<DateTime>(), It.IsAny<int>()))
                .ReturnsAsync(new List<UilmFile>());

            (await _cleaner.RemoveDeletedModulesAsync(7)).Should().Be(default(UilmCleanupResult));

            _keys.Verify(k => k.DeleteUilmFilesOfOtherModulesAsync(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<int>(), It.IsAny<DateTime>(), It.IsAny<int>()), Times.Once);
            _ledger.Verify(l => l.RetireAsync(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<DateTime>()), Times.Never);
            _logger.LoggedMessages().Should().BeEmpty();
        }

        [Fact]
        public async Task Prune_EmptyModuleList_RemovesNothing_AndWarns_C4()
        {
            ModulesNamed();

            (await _cleaner.RemoveDeletedModulesAsync(7)).Should().Be(default(UilmCleanupResult));

            _keys.Verify(k => k.DeleteUilmFilesOfOtherModulesAsync(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<int>(), It.IsAny<DateTime>(), It.IsAny<int>()), Times.Never);
            _logger.VerifyLog(LogLevel.Warning, "UILM cleanup module-pruned skipped: no modules");
        }

        [Fact]
        public async Task Prune_OnlyBlankNames_CountsAsNoModules_C4()
        {
            ModulesNamed("", null);

            await _cleaner.RemoveDeletedModulesAsync(7);

            _keys.Verify(k => k.DeleteUilmFilesOfOtherModulesAsync(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<int>(), It.IsAny<DateTime>(), It.IsAny<int>()), Times.Never);
        }

        [Fact]
        public async Task Prune_PagesOf500_StopsAtTheCap_AndReportsWhatRemains_C16()
        {
            ModulesNamed("auth");
            var page = 0;
            _keys.Setup(k => k.DeleteUilmFilesOfOtherModulesAsync(It.IsAny<IReadOnlyCollection<string>>(), 9, It.IsAny<DateTime>(), It.IsAny<int>()))
                .ReturnsAsync((IReadOnlyCollection<string> _, int _, DateTime _, int limit) =>
                {
                    page++;
                    return Enumerable.Range(0, limit).Select(i => Row($"old{page}", $"l{i}", $"f{page}-{i}")).ToList();
                });
            _keys.Setup(k => k.CountUilmFilesOfOtherModulesAsync(It.IsAny<IReadOnlyCollection<string>>(), 9, It.IsAny<DateTime>())).ReturnsAsync(1_234);

            var result = await _cleaner.RemoveDeletedModulesAsync(9);

            result.Should().Be(new UilmCleanupResult(10_000, 10_000, 1_234));
            page.Should().Be(20);
            _keys.Verify(k => k.DeleteUilmFilesOfOtherModulesAsync(It.IsAny<IReadOnlyCollection<string>>(), 9, It.IsAny<DateTime>(), 500), Times.Exactly(20));
            _ledger.Verify(l => l.RetireAsync(It.Is<IReadOnlyCollection<string>>(ids => ids.Count == 500), It.IsAny<DateTime>()), Times.Exactly(20));
            _logger.VerifyLog(LogLevel.Information, "UILM cleanup module-pruned: 1234 pointers remain for the next full publish");
        }

        [Fact]
        public async Task Prune_StopsAfterAShortPage()
        {
            ModulesNamed("auth");
            _keys.SetupSequence(k => k.DeleteUilmFilesOfOtherModulesAsync(It.IsAny<IReadOnlyCollection<string>>(), 3, It.IsAny<DateTime>(), 500))
                .ReturnsAsync(Enumerable.Range(0, 500).Select(i => Row("old", $"a{i}", $"a{i}")).ToList())
                .ReturnsAsync(Enumerable.Range(0, 500).Select(i => Row("old", $"b{i}", $"b{i}")).ToList())
                .ReturnsAsync(Enumerable.Range(0, 50).Select(i => Row("old", $"c{i}", $"c{i}")).ToList());

            var result = await _cleaner.RemoveDeletedModulesAsync(3);

            result.Should().Be(new UilmCleanupResult(1_050, 1_050, 0));
            _keys.Verify(k => k.DeleteUilmFilesOfOtherModulesAsync(It.IsAny<IReadOnlyCollection<string>>(), 3, It.IsAny<DateTime>(), 500), Times.Exactly(3));
        }
    }
}
