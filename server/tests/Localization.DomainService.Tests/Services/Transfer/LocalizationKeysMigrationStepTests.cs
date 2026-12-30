using Blocks.DataTransfer.Migration;
using FluentAssertions;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.Transfer;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Localization.DomainService.Tests.Services.Transfer;

/// <summary>
/// The <c>localization-keys</c> migration step: the review counts modules and keys as the environment data copy would
/// write them, and the apply runs that copy with "Update existing" as its overwrite switch.
/// </summary>
public sealed class LocalizationKeysMigrationStepTests
{
    private const string Source = "source";
    private const string Target = "target";

    private readonly Mock<IKeyManagementService> _keys = new();
    private readonly Mock<IEnvironmentDataMigrationRepository> _repository = new();
    private readonly Mock<ILocalizationUniquenessRepository> _uniqueness = new();
    private readonly List<BlocksLanguageKey> _sourceKeys;

    public LocalizationKeysMigrationStepTests()
    {
        // Source: modules common and auth; keys save (twice, once untrimmed), cancel, login, a key of an unknown module
        // and a key without a name. Target: module common with key save.
        var common = new BlocksLanguageModule { ItemId = "sm1", ModuleName = "common" };
        var auth = new BlocksLanguageModule { ItemId = "sm2", ModuleName = "auth" };
        var targetCommon = new BlocksLanguageModule { ItemId = "tm1", ModuleName = "common" };
        var targetAuth = new BlocksLanguageModule { ItemId = "tm2", ModuleName = "auth" };
        _sourceKeys =
        [
            Key("k1", "sm1", "save"),
            Key("k2", "sm1", " save "),
            Key("k3", "sm1", "cancel"),
            Key("k4", "sm2", "login"),
            Key("k5", "unknown", "orphan"),
            Key("k6", "sm1", "  "),
        ];
        var existing = new BlocksLanguageKey { ItemId = "t1", ModuleId = "tm1", KeyName = "save" };

        _repository.Setup(r => r.GetAllModulesAsync(Source)).ReturnsAsync([common, auth]);
        var targetModules = new List<BlocksLanguageModule> { targetCommon };
        _repository.Setup(r => r.GetAllModulesAsync(Target)).ReturnsAsync(() => [.. targetModules]);
        _repository.Setup(r => r.GetExistingModulesByNamesAsync(It.IsAny<List<string>>(), Target)).ReturnsAsync([targetCommon]);
        _repository.Setup(r => r.BulkUpsertModulesByNameAsync(It.IsAny<List<BlocksLanguageModule>>(), It.IsAny<IReadOnlyList<BlocksLanguageModule>>(), Target, It.IsAny<bool>()))
            .Callback(() => targetModules.Add(targetAuth))
            .Returns(Task.CompletedTask);
        _repository.Setup(r => r.GetKeyRefsAsync(Source))
            .ReturnsAsync([.. _sourceKeys.Select(k => new SourceKeyRef(k.ItemId, k.ModuleId, k.KeyName, k.LastUpdateDate))]);
        _repository.Setup(r => r.GetExistingKeysByItemIdsAsync(It.IsAny<List<string>>(), Source))
            .ReturnsAsync((List<string> ids, string _) => [.. _sourceKeys.Where(k => ids.Contains(k.ItemId))]);
        _repository.Setup(r => r.GetExistingKeysByModuleNameAndKeyNameAsync(It.IsAny<List<(string, string)>>(), It.IsAny<Dictionary<string, string>>(), Target))
            .ReturnsAsync((List<(string ModuleName, string KeyName)> pairs, Dictionary<string, string> _, string _) =>
                pairs.Any(p => p.ModuleName == "common" && p.KeyName == "save") ? [existing] : []);
        _repository.Setup(r => r.BulkUpsertKeysByModuleNameAndKeyNameAsync(
                It.IsAny<List<BlocksLanguageKey>>(), It.IsAny<List<BlocksLanguageKey>>(), It.IsAny<Dictionary<string, string>>(), Target, It.IsAny<bool>()))
            .ReturnsAsync((List<BlocksLanguageKey> keys, List<BlocksLanguageKey> _, Dictionary<string, string> _, string _, bool _) =>
                new BulkUpsertResult { InsertedKeys = [.. keys.Where(k => k.KeyName != "save")] });
        _uniqueness.Setup(u => u.EnsureUniqueIndexesAsync(Target)).ReturnsAsync(new EnforceUniquenessResponse());
    }

    private static BlocksLanguageKey Key(string id, string moduleId, string name) =>
        new() { ItemId = id, ModuleId = moduleId, KeyName = name, LastUpdateDate = DateTime.UtcNow };

    private LocalizationKeysMigrationStep Step() =>
        new(_keys.Object, _repository.Object, _uniqueness.Object, NullLogger<LocalizationKeysMigrationStep>.Instance);

    private static TransferMigrationRun Run(bool updateExisting) => new(Source, Target, updateExisting, CopySecrets: false, JobId: "job-1");

    [Fact]
    public void Step_IsLocalizationKeys_OnTheLocalizationTransferQueue()
    {
        Step().Area.Should().Be("localization-keys");
        Step().Queue.Should().Be(Localization.DomainService.Utilities.Constants.DataTransferQueue);
    }

    [Theory]
    [InlineData(false, 3, 0, 2)]
    [InlineData(true, 3, 2, 0)]
    public async Task Review_CountsModulesAndKeys_ExistingOnesByTheSwitch(bool updateExisting, int expectedNew, int expectedUpdate, int expectedUnchanged)
    {
        var review = await Step().ReviewAsync(Run(updateExisting), CancellationToken.None);

        // New: module auth, keys cancel and login. Existing: module common, key save (once, though twice in the source).
        review.Area.Should().Be("localization-keys");
        review.New.Should().Be(expectedNew);
        review.Update.Should().Be(expectedUpdate);
        review.Unchanged.Should().Be(expectedUnchanged);
        review.Blocked.Should().Be(0);
        _repository.Verify(r => r.BulkUpsertModulesByNameAsync(It.IsAny<List<BlocksLanguageModule>>(), It.IsAny<IReadOnlyList<BlocksLanguageModule>>(), It.IsAny<string>(), It.IsAny<bool>()), Times.Never);
        _repository.Verify(r => r.BulkUpsertKeysByModuleNameAndKeyNameAsync(
            It.IsAny<List<BlocksLanguageKey>>(), It.IsAny<List<BlocksLanguageKey>>(), It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<bool>()), Times.Never);
        _uniqueness.Verify(u => u.EnsureUniqueIndexesAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Apply_WithoutUpdate_InsertsOnlyNewRows_AndCountsTheRestSkipped()
    {
        var result = await Step().ApplyAsync(Run(updateExisting: false), CancellationToken.None);

        result.Format.Should().Be("localization-keys");
        result.Created.Should().Be(3);
        result.Updated.Should().Be(0);
        // Module common and key save left; the key without a name and the key of an unknown module not copied.
        result.Skipped.Should().Be(4);
        result.Failed.Should().Be(0);
        result.Rows.Should().BeEmpty();
        _uniqueness.Verify(u => u.EnsureUniqueIndexesAsync(Target), Times.Once);
        _repository.Verify(r => r.BulkUpsertModulesByNameAsync(It.IsAny<List<BlocksLanguageModule>>(), It.IsAny<IReadOnlyList<BlocksLanguageModule>>(), Target, false), Times.Once);
        _repository.Verify(r => r.BulkUpsertKeysByModuleNameAndKeyNameAsync(
            It.Is<List<BlocksLanguageKey>>(k => k.Count == 3), It.IsAny<List<BlocksLanguageKey>>(), It.IsAny<Dictionary<string, string>>(), Target, false), Times.Once);
    }

    [Fact]
    public async Task Apply_WithUpdate_OverwritesExistingRows()
    {
        var result = await Step().ApplyAsync(Run(updateExisting: true), CancellationToken.None);

        result.Created.Should().Be(3);
        result.Updated.Should().Be(2);
        result.Skipped.Should().Be(2);
        _repository.Verify(r => r.BulkUpsertModulesByNameAsync(It.IsAny<List<BlocksLanguageModule>>(), It.IsAny<IReadOnlyList<BlocksLanguageModule>>(), Target, true), Times.Once);
        _repository.Verify(r => r.BulkUpsertKeysByModuleNameAndKeyNameAsync(
            It.IsAny<List<BlocksLanguageKey>>(), It.IsAny<List<BlocksLanguageKey>>(), It.IsAny<Dictionary<string, string>>(), Target, true), Times.Once);
        _keys.Verify(k => k.CreateBulkKeyTimelineEntriesAsync(
            It.IsAny<IReadOnlyList<BlocksLanguageKey>>(), It.IsAny<IReadOnlyList<BlocksLanguageKey>>(), It.IsAny<string>(), Target, It.IsAny<string>()), Times.Once);
    }

    [Fact]
    public async Task Review_EmptySource_CountsNothing()
    {
        _repository.Setup(r => r.GetAllModulesAsync(Source)).ReturnsAsync([]);
        _repository.Setup(r => r.GetKeyRefsAsync(Source)).ReturnsAsync([]);

        var review = await Step().ReviewAsync(Run(updateExisting: true), CancellationToken.None);

        (review.New + review.Update + review.Unchanged).Should().Be(0);
    }
}
