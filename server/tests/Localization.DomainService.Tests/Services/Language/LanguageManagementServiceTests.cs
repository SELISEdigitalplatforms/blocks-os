using System.Reflection;
using Blocks.Genesis;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using FluentAssertions;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using Moq;
using System.Text.Json;
using Xunit;
using BlocksLanguage = Localization.DomainService.Repositories.BlocksLanguage;
using LanguageModel = Localization.DomainService.Services.Language;

namespace Localization.DomainService.Tests
{
    public class LanguageManagementServiceTests
    {
        private readonly Mock<ILogger<LanguageManagementService>> _loggerMock = new();
        private readonly Mock<ILanguageRepository> _repo = new();
        private readonly Mock<IValidator<LanguageModel>> _validatorMock = new();
        private readonly Mock<IActionPublisher> _actions = new();
        private readonly List<(string Action, string Json)> _published = new();
        private readonly LanguageManagementService _service;

        // Tenant languages for most tests: English (default) and German.
        private static BlocksLanguage English() => new() { ItemId = "a", LanguageName = "English", LanguageCode = "en-US", IsDefault = true, CreateDate = new DateTime(2026, 1, 1) };
        private static BlocksLanguage German() => new() { ItemId = "b", LanguageName = "German", LanguageCode = "de-DE", CreateDate = new DateTime(2026, 1, 2) };

        public LanguageManagementServiceTests()
        {
            Localization.DomainService.Tests.Shared.TestBlocksContext.Set();
            _validatorMock.Setup(v => v.ValidateAsync(It.IsAny<LanguageModel>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ValidationResult());
            _actions.Setup(a => a.PublishAsync(It.IsAny<string>(), It.IsAny<object?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .Callback<string, object?, string?, CancellationToken>((name, data, _, _) => _published.Add((name, JsonSerializer.Serialize(data))))
                .Returns(Task.CompletedTask);

            // Defaults: an existing tenant with no conflicts, and every write succeeds.
            _repo.Setup(r => r.EnsureIndexesAsync()).ReturnsAsync(true);
            _repo.Setup(r => r.AnyLanguageAsync()).ReturnsAsync(true);
            _repo.Setup(r => r.UpdateNameAndCodeAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync(true);
            _repo.Setup(r => r.SetDefaultAsync(It.IsAny<string>())).ReturnsAsync(true);
            _repo.Setup(r => r.DeleteNonDefaultAsync(It.IsAny<string>())).ReturnsAsync(true);

            _service = new LanguageManagementService(_validatorMock.Object, _loggerMock.Object, _repo.Object, _actions.Object);
        }

        private string Tenant => BlocksContext.GetContext()!.TenantId;

        private string Event(string code, string change) =>
            $"{{\"projectKey\":\"{Tenant}\",\"language\":\"{code}\",\"change\":\"{change}\"}}";

        /// <summary>Repository calls in order, without the cached index ensure.</summary>
        private List<string> Calls => _repo.Invocations
            .Select(i => i.Method.Name)
            .Where(n => n != nameof(ILanguageRepository.EnsureIndexesAsync))
            .ToList();

        private static readonly string[] WriteMethods =
        {
            nameof(ILanguageRepository.InsertAsync), nameof(ILanguageRepository.UpdateNameAndCodeAsync),
            nameof(ILanguageRepository.ClearDefaultExceptAsync), nameof(ILanguageRepository.SetDefaultAsync),
            nameof(ILanguageRepository.DeleteNonDefaultAsync),
        };

        private List<string> Writes => Calls.Where(WriteMethods.Contains).ToList();

        private static MongoWriteException DuplicateKey()
        {
            // MongoWriteException has no public constructor; build one the way the driver does.
            var writeError = (WriteError)Activator.CreateInstance(
                typeof(WriteError), BindingFlags.NonPublic | BindingFlags.Instance, null,
                [ServerErrorCategory.DuplicateKey, 11000, "E11000 duplicate key error collection: BlocksLanguages", null], null)!;
            var connectionId = new MongoDB.Driver.Core.Connections.ConnectionId(
                new MongoDB.Driver.Core.Servers.ServerId(
                    new MongoDB.Driver.Core.Clusters.ClusterId(), new System.Net.DnsEndPoint("localhost", 27017)));
            return new MongoWriteException(connectionId, writeError, null, null);
        }

        private static void ShouldFailWith(Localization.DomainService.Shared.ApiResponse result, string property, string message)
        {
            result.Success.Should().BeFalse();
            result.ErrorMessage.Should().Be(message);
            result.ValidationErrors.Should().ContainSingle();
            result.ValidationErrors![0].PropertyName.Should().Be(property);
            result.ValidationErrors[0].ErrorMessage.Should().Be(message);
        }

        // ---- Save: new languages ----

        [Fact]
        public async Task Save_ReusedSingleton_UsesEachRequestsTenant()
        {
            var saved = new List<BlocksLanguage>();
            _repo.Setup(r => r.InsertAsync(It.IsAny<BlocksLanguage>())).Callback<BlocksLanguage>(saved.Add).Returns(Task.CompletedTask);

            Localization.DomainService.Tests.Shared.TestBlocksContext.Set("dev");
            await _service.SaveLanguageAsync(new LanguageModel { LanguageName = "English", LanguageCode = "en-US" });
            Localization.DomainService.Tests.Shared.TestBlocksContext.Set("other");
            await _service.SaveLanguageAsync(new LanguageModel { LanguageName = "French", LanguageCode = "fr-FR" });

            saved.Select(x => x.TenantId).Should().Equal("dev", "other");
        }

        [Fact]
        public async Task Save_NewLanguage_InsertsOneNonDefaultRow_AndPublishesAddedOnce() // H3
        {
            BlocksLanguage? inserted = null;
            _repo.Setup(r => r.InsertAsync(It.IsAny<BlocksLanguage>())).Callback<BlocksLanguage>(l => inserted = l).Returns(Task.CompletedTask);

            var result = await _service.SaveLanguageAsync(new LanguageModel { LanguageName = "French", LanguageCode = "fr-FR" });

            result.Success.Should().BeTrue();
            inserted.Should().NotBeNull();
            Guid.TryParse(inserted!.ItemId, out _).Should().BeTrue();
            inserted.IsDefault.Should().BeFalse();
            inserted.LanguageName.Should().Be("French");
            inserted.LanguageCode.Should().Be("fr-FR");
            inserted.CreateDate.Should().Be(inserted.LastUpdateDate);
            inserted.TenantId.Should().Be(Tenant);
            Writes.Should().Equal(nameof(ILanguageRepository.InsertAsync));
            _published.Should().ContainSingle().Which.Should().Be(("localization.language.changed", Event("fr-FR", "added")));
        }

        [Fact]
        public async Task Save_NewLanguage_StaysWithinTheRoundTripBudget() // §5: Save ≤ 6
        {
            _repo.Setup(r => r.InsertAsync(It.IsAny<BlocksLanguage>())).Returns(Task.CompletedTask);

            await _service.SaveLanguageAsync(new LanguageModel { ItemId = "unknown", LanguageName = "French", LanguageCode = "fr-FR" });

            Calls.Should().HaveCountLessThanOrEqualTo(6);
        }

        [Fact]
        public async Task Save_FirstLanguageOfAnEmptyTenant_BecomesTheDefault() // H7, A4
        {
            _repo.Setup(r => r.AnyLanguageAsync()).ReturnsAsync(false);
            BlocksLanguage? inserted = null;
            _repo.Setup(r => r.InsertAsync(It.IsAny<BlocksLanguage>())).Callback<BlocksLanguage>(l => inserted = l).Returns(Task.CompletedTask);

            var result = await _service.SaveLanguageAsync(new LanguageModel { LanguageName = "French", LanguageCode = "fr-FR" });

            result.Success.Should().BeTrue();
            _repo.Verify(r => r.SetDefaultAsync(inserted!.ItemId), Times.Once);
            _published.Select(p => p.Json).Should().Equal(Event("fr-FR", "added"), Event("fr-FR", "default"));
        }

        [Fact]
        public async Task Save_FirstLanguage_LosingTheDefaultRace_StillSucceeds() // A4: conflict ignored
        {
            _repo.Setup(r => r.AnyLanguageAsync()).ReturnsAsync(false);
            _repo.Setup(r => r.SetDefaultAsync(It.IsAny<string>())).ThrowsAsync(DuplicateKey());

            var result = await _service.SaveLanguageAsync(new LanguageModel { LanguageName = "French", LanguageCode = "fr-FR" });

            result.Success.Should().BeTrue();
            _published.Select(p => p.Json).Should().Equal(Event("fr-FR", "added"));
        }

        [Fact]
        public async Task Save_NewLanguageWithIsDefault_MakesItTheOnlyDefault() // H5
        {
            _repo.Setup(r => r.GetDefaultLanguageAsync()).ReturnsAsync(English());

            var result = await _service.SaveLanguageAsync(new LanguageModel { LanguageName = "French", LanguageCode = "fr-FR", IsDefault = true });

            result.Success.Should().BeTrue();
            Writes.Should().Equal(nameof(ILanguageRepository.InsertAsync), nameof(ILanguageRepository.ClearDefaultExceptAsync), nameof(ILanguageRepository.SetDefaultAsync));
            _published.Select(p => p.Json).Should().Equal(Event("fr-FR", "added"), Event("fr-FR", "default"));
        }

        // ---- Save: existing languages ----

        [Fact]
        public async Task Save_ByItemId_RenamesInPlace() // H1
        {
            _repo.Setup(r => r.GetLanguageByIdAsync("b")).ReturnsAsync(German());

            var result = await _service.SaveLanguageAsync(new LanguageModel { ItemId = "b", LanguageName = "Deutsch", LanguageCode = "de-DE" });

            result.Success.Should().BeTrue();
            _repo.Verify(r => r.UpdateNameAndCodeAsync("b", "Deutsch", "de-DE"), Times.Once);
            _repo.Verify(r => r.GetLanguageByNameAsync(It.IsAny<string>()), Times.Never);
            _repo.Verify(r => r.NameExistsAsync("Deutsch", "b"), Times.Once);
            _repo.Verify(r => r.CodeExistsAsync("de-DE", "b"), Times.Once);
            Writes.Should().Equal(nameof(ILanguageRepository.UpdateNameAndCodeAsync));
            _published.Should().BeEmpty();
        }

        [Fact]
        public async Task Save_UnknownItemId_FallsBackToTheName() // H2, C14
        {
            _repo.Setup(r => r.GetLanguageByIdAsync("not-in-this-tenant")).ReturnsAsync((BlocksLanguage?)null);
            _repo.Setup(r => r.GetLanguageByNameAsync("German")).ReturnsAsync(German());

            var result = await _service.SaveLanguageAsync(new LanguageModel { ItemId = "not-in-this-tenant", LanguageName = "German", LanguageCode = "de-DE" });

            result.Success.Should().BeTrue();
            _repo.Verify(r => r.UpdateNameAndCodeAsync("b", "German", "de-DE"), Times.Once);
            _repo.Verify(r => r.InsertAsync(It.IsAny<BlocksLanguage>()), Times.Never);
            _published.Should().BeEmpty();
        }

        [Fact]
        public async Task Save_ExistingLanguage_OnlyWritesNameCodeAndDate() // C15
        {
            _repo.Setup(r => r.GetLanguageByIdAsync("a")).ReturnsAsync(English());

            var result = await _service.SaveLanguageAsync(new LanguageModel { ItemId = "a", LanguageName = "British English", LanguageCode = "en-US", IsDefault = true });

            result.Success.Should().BeTrue();
            Writes.Should().Equal(nameof(ILanguageRepository.UpdateNameAndCodeAsync));
        }

        [Fact]
        public async Task Save_ResavingTheDefaultAsDefault_PublishesNoDefaultEvent() // H11
        {
            _repo.Setup(r => r.GetLanguageByNameAsync("English")).ReturnsAsync(English());

            var result = await _service.SaveLanguageAsync(new LanguageModel { LanguageName = "English", LanguageCode = "en-US", IsDefault = true });

            result.Success.Should().BeTrue();
            _repo.Verify(r => r.SetDefaultAsync(It.IsAny<string>()), Times.Never);
            _published.Should().BeEmpty();
        }

        [Fact]
        public async Task Save_ExistingLanguageWithIsDefault_MovesTheDefault_WithinBudget() // H5, §5
        {
            _repo.Setup(r => r.GetLanguageByIdAsync("b")).ReturnsAsync(German());
            _repo.Setup(r => r.GetDefaultLanguageAsync()).ReturnsAsync(English());

            var result = await _service.SaveLanguageAsync(new LanguageModel { ItemId = "b", LanguageName = "German", LanguageCode = "de-DE", IsDefault = true });

            result.Success.Should().BeTrue();
            Writes.Should().Equal(nameof(ILanguageRepository.UpdateNameAndCodeAsync), nameof(ILanguageRepository.ClearDefaultExceptAsync), nameof(ILanguageRepository.SetDefaultAsync));
            _repo.Verify(r => r.ClearDefaultExceptAsync("b"), Times.Once);
            _repo.Verify(r => r.SetDefaultAsync("b"), Times.Once);
            _published.Should().ContainSingle().Which.Json.Should().Be(Event("de-DE", "default"));
            // The write itself (≤ 6) plus Make default (≤ 3).
            Calls.Count.Should().BeLessThanOrEqualTo(6 + 3);
        }

        [Fact]
        public async Task Save_DefaultMoveConflict_ReportsThatTheLanguageWasSaved()
        {
            _repo.Setup(r => r.GetLanguageByIdAsync("b")).ReturnsAsync(German());
            _repo.Setup(r => r.SetDefaultAsync("b")).ThrowsAsync(DuplicateKey());

            var result = await _service.SaveLanguageAsync(new LanguageModel { ItemId = "b", LanguageName = "German", LanguageCode = "de-DE", IsDefault = true });

            ShouldFailWith(result, "IsDefault", LanguageManagementService.SavedButDefaultChangedMessage);
            _published.Should().BeEmpty();
        }

        [Fact]
        public async Task Save_NewLanguageWithIsDefault_DefaultChangeThrows_StillPublishesAdded_AndReportsSaved()
        {
            _repo.Setup(r => r.GetDefaultLanguageAsync()).ReturnsAsync(English());
            _repo.Setup(r => r.SetDefaultAsync(It.IsAny<string>())).ThrowsAsync(new TimeoutException("French"));

            var result = await _service.SaveLanguageAsync(new LanguageModel { LanguageName = "French", LanguageCode = "fr-FR", IsDefault = true });

            ShouldFailWith(result, "IsDefault", LanguageManagementService.SavedButDefaultChangedMessage);
            _repo.Verify(r => r.InsertAsync(It.IsAny<BlocksLanguage>()), Times.Once);
            _published.Select(p => p.Json).Should().Equal(Event("fr-FR", "added"));
        }

        [Fact]
        public async Task Save_ExistingLanguageWithIsDefault_DefaultChangeThrows_ReportsSaved()
        {
            _repo.Setup(r => r.GetLanguageByIdAsync("b")).ReturnsAsync(German());
            _repo.Setup(r => r.ClearDefaultExceptAsync("b")).ThrowsAsync(new TimeoutException());

            var result = await _service.SaveLanguageAsync(new LanguageModel { ItemId = "b", LanguageName = "German", LanguageCode = "de-DE", IsDefault = true });

            ShouldFailWith(result, "IsDefault", LanguageManagementService.SavedButDefaultChangedMessage);
            _published.Should().BeEmpty();
        }

        [Fact]
        public async Task Save_FirstLanguage_DefaultChangeThrows_StillSucceeds_AndPublishesAdded() // A4
        {
            _repo.Setup(r => r.AnyLanguageAsync()).ReturnsAsync(false);
            _repo.Setup(r => r.SetDefaultAsync(It.IsAny<string>())).ThrowsAsync(new TimeoutException());

            var result = await _service.SaveLanguageAsync(new LanguageModel { LanguageName = "French", LanguageCode = "fr-FR" });

            result.Success.Should().BeTrue();
            _published.Select(p => p.Json).Should().Equal(Event("fr-FR", "added"));
            _loggerMock.Invocations.Where(i => i.Method.Name == nameof(ILogger.Log))
                .Should().Contain(i => (LogLevel)i.Arguments[0] == LogLevel.Warning);
        }

        [Fact]
        public async Task Save_DefaultChangeThrows_LogsNoUserValues()
        {
            _repo.Setup(r => r.GetDefaultLanguageAsync()).ReturnsAsync(English());
            _repo.Setup(r => r.SetDefaultAsync(It.IsAny<string>())).ThrowsAsync(new TimeoutException());

            await _service.SaveLanguageAsync(new LanguageModel { LanguageName = "Klingon", LanguageCode = "tlh-QO", IsDefault = true });

            var messages = _loggerMock.Invocations.Where(i => i.Method.Name == nameof(ILogger.Log))
                .Select(i => i.Arguments[2]?.ToString() ?? string.Empty).ToList();
            messages.Should().NotBeEmpty();
            messages.Should().NotContain(m => m.Contains("Klingon") || m.Contains("tlh-QO"));
        }

        // ---- Save: refusals (C1-C6, H13) ----

        [Fact]
        public async Task Save_CodeUsedByAnotherLanguage_IsRefused() // C1
        {
            _repo.Setup(r => r.CodeExistsAsync("de-DE", null)).ReturnsAsync(true);

            var result = await _service.SaveLanguageAsync(new LanguageModel { LanguageName = "Swiss German", LanguageCode = "de-DE" });

            ShouldFailWith(result, "LanguageCode", "Language code already exists.");
            Writes.Should().BeEmpty();
            _published.Should().BeEmpty();
        }

        [Fact]
        public async Task Save_NameUsedByAnotherLanguage_IsRefused() // C2
        {
            _repo.Setup(r => r.GetLanguageByIdAsync("b")).ReturnsAsync(German());
            _repo.Setup(r => r.NameExistsAsync("english", "b")).ReturnsAsync(true);

            var result = await _service.SaveLanguageAsync(new LanguageModel { ItemId = "b", LanguageName = "english", LanguageCode = "de-DE" });

            ShouldFailWith(result, "LanguageName", "Language name already exists.");
            Writes.Should().BeEmpty();
        }

        [Fact]
        public async Task Save_ChangingTheCodeOfAnExistingLanguage_IsRefused() // C3
        {
            _repo.Setup(r => r.GetLanguageByNameAsync("German")).ReturnsAsync(German());

            var result = await _service.SaveLanguageAsync(new LanguageModel { LanguageName = "German", LanguageCode = "de-AT" });

            ShouldFailWith(result, "LanguageCode", "A language's code cannot be changed. Add a new language instead.");
            Writes.Should().BeEmpty();
        }

        [Fact]
        public async Task Save_SwitchingOffTheDefault_IsRefused() // C4
        {
            _repo.Setup(r => r.GetLanguageByNameAsync("English")).ReturnsAsync(English());

            var result = await _service.SaveLanguageAsync(new LanguageModel { LanguageName = "English", LanguageCode = "en-US", IsDefault = false });

            ShouldFailWith(result, "IsDefault", "This is the default language. Set another language as default first.");
            Writes.Should().BeEmpty();
        }

        [Fact]
        public async Task Save_DatabaseError_ReturnsTheGenericMessageOnly() // C6
        {
            _repo.Setup(r => r.GetLanguageByNameAsync("English")).ThrowsAsync(new Exception("E11000 duplicate key error MongoWriteException"));

            var result = await _service.SaveLanguageAsync(new LanguageModel { LanguageName = "English", LanguageCode = "en-US" });

            result.Success.Should().BeFalse();
            result.ErrorMessage.Should().Be("Could not save the language.");
            result.ValidationErrors.Should().BeNull();
        }

        [Fact]
        public async Task Save_InsertRefusedByTheIndex_ReportsTheConflictFoundOnRecheck() // C8, C6
        {
            _repo.SetupSequence(r => r.CodeExistsAsync("fr-FR", null)).ReturnsAsync(false).ReturnsAsync(true);
            _repo.Setup(r => r.InsertAsync(It.IsAny<BlocksLanguage>())).ThrowsAsync(DuplicateKey());

            var result = await _service.SaveLanguageAsync(new LanguageModel { LanguageName = "French", LanguageCode = "fr-FR" });

            ShouldFailWith(result, "LanguageCode", "Language code already exists.");
            _published.Should().BeEmpty();
        }

        [Fact]
        public async Task Save_UpdateRefusedByTheIndex_WithoutVisibleConflict_AsksToReload() // C6
        {
            _repo.Setup(r => r.GetLanguageByIdAsync("b")).ReturnsAsync(German());
            _repo.Setup(r => r.UpdateNameAndCodeAsync("b", "Deutsch", "de-DE")).ThrowsAsync(DuplicateKey());

            var result = await _service.SaveLanguageAsync(new LanguageModel { ItemId = "b", LanguageName = "Deutsch", LanguageCode = "de-DE" });

            ShouldFailWith(result, "LanguageName", LanguageManagementService.ConcurrentSaveMessage);
            result.ErrorMessage.Should().NotContain("E11000");
        }

        [Fact]
        public async Task Save_ValidatorFailure_SetsErrorMessageToTheFirstFailure() // H13
        {
            var invalid = new LanguageModel { LanguageName = "", LanguageCode = "x" };
            var failures = new ValidationResult(new[]
            {
                new ValidationFailure("LanguageName", "Language name is required."),
                new ValidationFailure("LanguageCode", "Language code must follow the format"),
            });
            _validatorMock.Setup(v => v.ValidateAsync(invalid, It.IsAny<CancellationToken>())).ReturnsAsync(failures);

            var result = await _service.SaveLanguageAsync(invalid);

            result.Success.Should().BeFalse();
            result.ErrorMessage.Should().Be("Language name is required.");
            result.ValidationErrors.Should().HaveCount(2);
            Calls.Should().BeEmpty();
            _published.Should().BeEmpty();
        }

        // ---- Delete ----

        [Fact]
        public async Task Delete_NonDefaultLanguage_DeletesItById_AndPublishesRemovedOnce() // H6
        {
            _repo.Setup(r => r.GetLanguageByNameAsync("German")).ReturnsAsync(German());

            var result = await _service.DeleteAsync(new DeleteLanguageRequest { LanguageName = "German" });

            result.IsSuccess.Should().BeTrue();
            _repo.Verify(r => r.DeleteNonDefaultAsync("b"), Times.Once);
            _published.Should().ContainSingle().Which.Should().Be(("localization.language.changed", Event("de-DE", "removed")));
            Calls.Should().HaveCountLessThanOrEqualTo(3);
        }

        [Fact]
        public async Task Delete_TheDefaultLanguage_IsRefused() // C5
        {
            _repo.Setup(r => r.GetLanguageByNameAsync("English")).ReturnsAsync(English());

            var result = await _service.DeleteAsync(new DeleteLanguageRequest { LanguageName = "English" });

            result.IsSuccess.Should().BeFalse();
            result.Errors.Should().Equal(new Dictionary<string, string>
            {
                { "languageName", "The default language cannot be deleted. Set another language as default first." }
            });
            Writes.Should().BeEmpty();
            _published.Should().BeEmpty();
        }

        [Fact]
        public async Task Delete_LanguageMadeDefaultMeanwhile_IsRefused() // C5 race
        {
            _repo.Setup(r => r.GetLanguageByNameAsync("German")).ReturnsAsync(German());
            _repo.Setup(r => r.DeleteNonDefaultAsync("b")).ReturnsAsync(false);
            var nowDefault = German();
            nowDefault.IsDefault = true;
            _repo.Setup(r => r.GetLanguageByIdAsync("b")).ReturnsAsync(nowDefault);

            var result = await _service.DeleteAsync(new DeleteLanguageRequest { LanguageName = "German" });

            result.IsSuccess.Should().BeFalse();
            result.Errors!["languageName"].Should().Be(LanguageManagementService.DeleteDefaultMessage);
            _published.Should().BeEmpty();
            Calls.Should().HaveCountLessThanOrEqualTo(3);
        }

        [Fact]
        public async Task Delete_LanguageDeletedMeanwhile_ReportsNotFound()
        {
            _repo.Setup(r => r.GetLanguageByNameAsync("German")).ReturnsAsync(German());
            _repo.Setup(r => r.DeleteNonDefaultAsync("b")).ReturnsAsync(false);
            _repo.Setup(r => r.GetLanguageByIdAsync("b")).ReturnsAsync((BlocksLanguage?)null);

            var result = await _service.DeleteAsync(new DeleteLanguageRequest { LanguageName = "German" });

            result.Errors!["languageName"].Should().Be("language not found");
            _published.Should().BeEmpty();
        }

        [Fact]
        public async Task Delete_NotFound_ReturnsTheExistingError()
        {
            var result = await _service.DeleteAsync(new DeleteLanguageRequest { LanguageName = "x" });

            result.IsSuccess.Should().BeFalse();
            result.Errors!["languageName"].Should().Be("language not found");
            Writes.Should().BeEmpty();
            _published.Should().BeEmpty();
        }

        [Fact]
        public async Task Delete_DatabaseError_ReturnsNoDatabaseText() // C6
        {
            _repo.Setup(r => r.GetLanguageByNameAsync("German")).ReturnsAsync(German());
            _repo.Setup(r => r.DeleteNonDefaultAsync("b")).ThrowsAsync(new Exception("MongoWriteException: boom"));

            var result = await _service.DeleteAsync(new DeleteLanguageRequest { LanguageName = "German" });

            result.IsSuccess.Should().BeFalse();
            result.Errors!["languageName"].Should().Be("Could not save the language.");
        }

        // ---- SetDefault ----

        [Fact]
        public async Task SetDefault_ClearsThenSets_Sequentially_AndPublishesDefaultOnce() // H4
        {
            _repo.Setup(r => r.GetLanguageByNameAsync("German")).ReturnsAsync(German());
            _repo.Setup(r => r.GetDefaultLanguageAsync()).ReturnsAsync(English());

            var result = await _service.SetDefaultLanguage(new SetDefaultLanguageRequest { LanguageName = "German" });

            result.IsSuccess.Should().BeTrue();
            Calls.Should().Equal(
                nameof(ILanguageRepository.GetLanguageByNameAsync),
                nameof(ILanguageRepository.GetDefaultLanguageAsync),
                nameof(ILanguageRepository.ClearDefaultExceptAsync),
                nameof(ILanguageRepository.SetDefaultAsync));
            _repo.Verify(r => r.ClearDefaultExceptAsync("b"), Times.Once);
            _repo.Verify(r => r.SetDefaultAsync("b"), Times.Once);
            Calls.Should().HaveCountLessThanOrEqualTo(5);
            _published.Should().ContainSingle().Which.Should().Be(("localization.language.changed", Event("de-DE", "default")));
        }

        [Fact]
        public async Task SetDefault_SetDoesNotStartBeforeTheClearFinished()
        {
            _repo.Setup(r => r.GetLanguageByNameAsync("German")).ReturnsAsync(German());
            var clear = new TaskCompletionSource();
            _repo.Setup(r => r.ClearDefaultExceptAsync("b")).Returns(clear.Task);

            var call = _service.SetDefaultLanguage(new SetDefaultLanguageRequest { LanguageName = "German" });
            await Task.Delay(50);
            _repo.Verify(r => r.SetDefaultAsync(It.IsAny<string>()), Times.Never);

            clear.SetResult();
            (await call).IsSuccess.Should().BeTrue();
            _repo.Verify(r => r.SetDefaultAsync("b"), Times.Once);
        }

        [Fact]
        public async Task SetDefault_AlreadyTheDefault_OnlyClearsStrayDefaults_AndPublishesNothing() // H8, C12
        {
            _repo.Setup(r => r.GetLanguageByNameAsync("English")).ReturnsAsync(English());

            var result = await _service.SetDefaultLanguage(new SetDefaultLanguageRequest { LanguageName = "English" });

            result.IsSuccess.Should().BeTrue();
            Writes.Should().Equal(nameof(ILanguageRepository.ClearDefaultExceptAsync));
            _repo.Verify(r => r.ClearDefaultExceptAsync("a"), Times.Once);
            _published.Should().BeEmpty();
        }

        [Fact]
        public async Task SetDefault_AnotherLanguageBecameDefaultMeanwhile_ReturnsTheConflict() // C7
        {
            _repo.Setup(r => r.GetLanguageByNameAsync("German")).ReturnsAsync(German());
            _repo.Setup(r => r.SetDefaultAsync("b")).ThrowsAsync(DuplicateKey());

            var result = await _service.SetDefaultLanguage(new SetDefaultLanguageRequest { LanguageName = "German" });

            result.IsSuccess.Should().BeFalse();
            result.Errors.Should().Equal(new Dictionary<string, string>
            {
                { "languageName", "The default language was changed at the same time. Reload and try again." }
            });
            _published.Should().BeEmpty();
        }

        [Fact]
        public async Task SetDefault_LanguageDeletedMeanwhile_RestoresThePreviousDefault() // C9
        {
            _repo.Setup(r => r.GetLanguageByNameAsync("German")).ReturnsAsync(German());
            _repo.Setup(r => r.GetDefaultLanguageAsync()).ReturnsAsync(English());
            _repo.Setup(r => r.SetDefaultAsync("b")).ReturnsAsync(false);

            var result = await _service.SetDefaultLanguage(new SetDefaultLanguageRequest { LanguageName = "German" });

            result.IsSuccess.Should().BeFalse();
            result.Errors!["languageName"].Should().Be("language not found");
            Writes.Should().Equal(nameof(ILanguageRepository.ClearDefaultExceptAsync), nameof(ILanguageRepository.SetDefaultAsync), nameof(ILanguageRepository.SetDefaultAsync));
            _repo.Verify(r => r.SetDefaultAsync("a"), Times.Once);
            _published.Should().BeEmpty();
        }

        [Fact]
        public async Task SetDefault_RestoreRefusedBecauseAnotherDefaultExists_IsIgnored()
        {
            _repo.Setup(r => r.GetLanguageByNameAsync("German")).ReturnsAsync(German());
            _repo.Setup(r => r.GetDefaultLanguageAsync()).ReturnsAsync(English());
            _repo.Setup(r => r.SetDefaultAsync("b")).ReturnsAsync(false);
            _repo.Setup(r => r.SetDefaultAsync("a")).ThrowsAsync(DuplicateKey());

            var result = await _service.SetDefaultLanguage(new SetDefaultLanguageRequest { LanguageName = "German" });

            result.Errors!["languageName"].Should().Be("language not found");
        }

        [Fact]
        public async Task SetDefault_SetThrowsAfterTheClear_RestoresThePreviousDefault_AndReportsTheError()
        {
            _repo.Setup(r => r.GetLanguageByNameAsync("German")).ReturnsAsync(German());
            _repo.Setup(r => r.GetDefaultLanguageAsync()).ReturnsAsync(English());
            _repo.Setup(r => r.SetDefaultAsync("b")).ThrowsAsync(new TimeoutException());

            var result = await _service.SetDefaultLanguage(new SetDefaultLanguageRequest { LanguageName = "German" });

            result.IsSuccess.Should().BeFalse();
            result.Errors!["languageName"].Should().Be("Could not save the language.");
            Writes.Should().Equal(nameof(ILanguageRepository.ClearDefaultExceptAsync), nameof(ILanguageRepository.SetDefaultAsync), nameof(ILanguageRepository.SetDefaultAsync));
            _repo.Verify(r => r.SetDefaultAsync("a"), Times.Once);
            _published.Should().BeEmpty();
        }

        [Fact]
        public async Task SetDefault_SetThrows_AndTheRestoreFails_StillReportsTheError()
        {
            _repo.Setup(r => r.GetLanguageByNameAsync("German")).ReturnsAsync(German());
            _repo.Setup(r => r.GetDefaultLanguageAsync()).ReturnsAsync(English());
            _repo.Setup(r => r.SetDefaultAsync("b")).ThrowsAsync(new TimeoutException());
            _repo.Setup(r => r.SetDefaultAsync("a")).ThrowsAsync(new TimeoutException());

            var result = await _service.SetDefaultLanguage(new SetDefaultLanguageRequest { LanguageName = "German" });

            result.IsSuccess.Should().BeFalse();
            result.Errors!["languageName"].Should().Be("Could not save the language.");
            _repo.Verify(r => r.SetDefaultAsync("a"), Times.Once);
        }

        [Fact]
        public async Task SetDefault_SetThrows_RestoreRefusedBecauseAnotherDefaultExists_StillReportsTheError()
        {
            _repo.Setup(r => r.GetLanguageByNameAsync("German")).ReturnsAsync(German());
            _repo.Setup(r => r.GetDefaultLanguageAsync()).ReturnsAsync(English());
            _repo.Setup(r => r.SetDefaultAsync("b")).ThrowsAsync(new TimeoutException());
            _repo.Setup(r => r.SetDefaultAsync("a")).ThrowsAsync(DuplicateKey());

            var result = await _service.SetDefaultLanguage(new SetDefaultLanguageRequest { LanguageName = "German" });

            result.Errors!["languageName"].Should().Be("Could not save the language.");
        }

        [Fact]
        public async Task SetDefault_NotFound_ReturnsTheExistingError()
        {
            var result = await _service.SetDefaultLanguage(new SetDefaultLanguageRequest { LanguageName = "x" });

            result.IsSuccess.Should().BeFalse();
            result.Errors!["languageName"].Should().Be("language not found");
            Writes.Should().BeEmpty();
            _published.Should().BeEmpty();
        }

        [Fact]
        public async Task SetDefault_DatabaseError_ReturnsNoDatabaseText() // C6
        {
            _repo.Setup(r => r.GetLanguageByNameAsync("German")).ReturnsAsync(German());
            _repo.Setup(r => r.ClearDefaultExceptAsync("b")).ThrowsAsync(new Exception("E11000 duplicate key"));

            var result = await _service.SetDefaultLanguage(new SetDefaultLanguageRequest { LanguageName = "German" });

            result.IsSuccess.Should().BeFalse();
            result.Errors!["languageName"].Should().Be("Could not save the language.");
        }

        // ---- Indexes and reads ----

        [Fact]
        public async Task EveryWrite_EnsuresTheIndexesFirst() // H9
        {
            _repo.Setup(r => r.GetLanguageByNameAsync(It.IsAny<string>())).ReturnsAsync(German());

            await _service.SaveLanguageAsync(new LanguageModel { LanguageName = "German", LanguageCode = "de-DE" });
            await _service.SetDefaultLanguage(new SetDefaultLanguageRequest { LanguageName = "German" });
            await _service.DeleteAsync(new DeleteLanguageRequest { LanguageName = "German" });

            _repo.Verify(r => r.EnsureIndexesAsync(), Times.Exactly(3));
            _repo.Invocations.Where(i => i.Method.Name == nameof(ILanguageRepository.EnsureIndexesAsync)).Should().HaveCount(3);
        }

        [Fact]
        public async Task GetLanguagesAsync_ReturnsAllLanguages() // H12
        {
            _repo.Setup(r => r.GetAllLanguagesAsync()).ReturnsAsync(new List<LanguageModel>
            {
                new() { ItemId = "a", LanguageName = "English", LanguageCode = "en-US", IsDefault = true },
                new() { ItemId = "b", LanguageName = "German", LanguageCode = "de-DE" }
            });

            var result = await _service.GetLanguagesAsync();

            result.Should().HaveCount(2);
            result.Select(l => l.ItemId).Should().Equal("a", "b");
        }
    }
}
