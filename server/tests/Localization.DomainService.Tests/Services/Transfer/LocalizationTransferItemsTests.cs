using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using FluentAssertions;
using FluentValidation.Results;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Services.Transfer;
using Localization.DomainService.Shared;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Localization.DomainService.Tests.Services.Transfer;

/// <summary>Languages and modules in one transfer file (story #258): export, keys, rules and writes through the services.</summary>
public sealed class LocalizationTransferItemsTests
{
    private readonly Mock<ILanguageManagementService> _languages = new();
    private readonly Mock<IModuleManagementService> _modules = new();
    private readonly List<Language> _savedLanguages = [];
    private readonly List<SaveModuleRequest> _savedModules = [];

    public LocalizationTransferItemsTests()
    {
        _modules.Setup(m => m.GetModulesAsync(null)).ReturnsAsync(
        [
            new BlocksLanguageModule { ItemId = "m1", ModuleName = "common", Description = "Shared texts" },
            new BlocksLanguageModule { ItemId = "m2", ModuleName = "auth" },
        ]);
        _languages.Setup(l => l.GetLanguagesAsync()).ReturnsAsync(
        [
            new Language { ItemId = "l1", LanguageCode = "en-US", LanguageName = "English", IsDefault = true },
            new Language { ItemId = "l2", LanguageCode = "de-DE", LanguageName = "German" },
        ]);
        _modules.Setup(m => m.SaveModuleAsync(It.IsAny<SaveModuleRequest>()))
            .Callback<SaveModuleRequest>(_savedModules.Add).ReturnsAsync(new ApiResponse());
        _languages.Setup(l => l.SaveLanguageAsync(It.IsAny<Language>()))
            .Callback<Language>(_savedLanguages.Add).ReturnsAsync(new ApiResponse());
    }

    private LocalizationTransferItems Sut() => new(_languages.Object, _modules.Object);

    private static JsonObject Module(string name, string? description = null)
    {
        var item = new JsonObject { ["kind"] = "module", ["moduleName"] = name };
        if (description is not null) item["description"] = description;
        return item;
    }

    private static JsonObject LanguageItem(string code, string? name) =>
        new() { ["kind"] = "language", ["languageCode"] = code, ["languageName"] = name };

    [Fact]
    public async Task Export_writes_modules_then_languages_without_ids_or_the_default_flag()
    {
        var items = await Sut().ExportAsync(null, CancellationToken.None);

        items.Select(i => i.ToJsonString()).Should().Equal(
            """{"kind":"module","moduleName":"common","description":"Shared texts"}""",
            """{"kind":"module","moduleName":"auth"}""",
            """{"kind":"language","languageCode":"en-US","languageName":"English"}""",
            """{"kind":"language","languageCode":"de-DE","languageName":"German"}""");
    }

    [Fact]
    public async Task Export_of_chosen_ids_keeps_their_order_and_refuses_an_unknown_id()
    {
        (await Sut().ExportAsync(["l2", "m1"], CancellationToken.None)).Select(i => i["kind"]!.GetValue<string>()).Should().Equal("language", "module");

        var act = () => Sut().ExportAsync(["gone"], CancellationToken.None);
        (await act.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.ItemNotFound);
    }

    [Fact]
    public void Keys_are_the_kind_and_the_module_name_or_language_code()
    {
        var sut = Sut();

        sut.KeyOf(Module("common")).Should().Be("module:common");
        sut.KeyOf(LanguageItem("de-DE", "German")).Should().Be("language:de-DE");
        sut.KeyOf(new JsonObject { ["kind"] = "glossary", ["moduleName"] = "x" }).Should().BeNull();
        sut.KeyOf(Module(" ")).Should().BeNull();
        sut.NameOf(LanguageItem("de-DE", "German")).Should().Be("German");
    }

    [Fact]
    public async Task Find_matches_by_key_ignoring_case()
    {
        var found = await Sut().FindAsync(["module:COMMON", "language:de-de"], CancellationToken.None);

        found.Select(f => f.Id).Should().BeEquivalentTo(["m1", "l2"]);
    }

    [Fact]
    public async Task A_language_without_a_name_is_blocked()
    {
        var reviews = new[] { new TransferItemReview(0, LanguageItem("fr-FR", null), "language:fr-FR", null) };

        await Sut().CheckAsync(reviews, CancellationToken.None);

        reviews[0].BlockedCode.Should().Be(DataTransferCodes.ValidationFailed);
    }

    [Fact]
    public void Modules_are_written_before_languages()
    {
        Sut().OrderOf(Module("a")).Should().BeLessThan(Sut().OrderOf(LanguageItem("x", "X")));
    }

    [Fact]
    public async Task Create_saves_a_new_module_and_a_new_language_that_is_not_default()
    {
        await Sut().CreateAsync(Module("billing", "Bills"), CancellationToken.None);
        await Sut().CreateAsync(LanguageItem("fr-FR", "French"), CancellationToken.None);

        _savedModules.Single().Should().BeEquivalentTo(new SaveModuleRequest { ItemId = null, ModuleName = "billing", Description = "Bills" });
        _savedLanguages.Single().Should().BeEquivalentTo(new Language { ItemId = null, LanguageCode = "fr-FR", LanguageName = "French", IsDefault = false });
    }

    [Fact]
    public async Task Update_keeps_the_id_the_stored_code_and_the_default_language()
    {
        var sut = Sut();
        var here = await sut.FindAsync(["language:en-us", "module:auth"], CancellationToken.None);

        await sut.UpdateAsync(here.Single(h => h.Id == "l1"), LanguageItem("EN-us", "English (US)"), CancellationToken.None);
        await sut.UpdateAsync(here.Single(h => h.Id == "m2"), Module("auth"), CancellationToken.None);

        _savedLanguages.Single().Should().BeEquivalentTo(new Language { ItemId = "l1", LanguageCode = "en-US", LanguageName = "English (US)", IsDefault = true });
        _savedModules.Single().Should().BeEquivalentTo(new SaveModuleRequest { ItemId = "m2", ModuleName = "auth", Description = string.Empty });
    }

    [Fact]
    public async Task A_save_the_service_refuses_is_a_validation_failure_naming_the_field()
    {
        _languages.Setup(l => l.SaveLanguageAsync(It.IsAny<Language>()))
            .ReturnsAsync(new ApiResponse(string.Empty, [new ValidationFailure("LanguageName", "Language name already exists.")]));

        var act = () => Sut().CreateAsync(LanguageItem("fr-FR", "German"), CancellationToken.None);

        var error = (await act.Should().ThrowAsync<DataTransferException>()).Which;
        error.Code.Should().Be(DataTransferCodes.ValidationFailed);
        error.Values!["field"].Should().Be("languageName");
    }

    [Fact]
    public void The_area_is_a_name_key_tick_only_area_in_the_localization_folder_and_queue()
    {
        var area = new LocalizationTransferArea();

        area.Area.Should().Be("localization");
        area.KeyKind.Should().Be(TransferKeyKind.Name);
        area.RowChoice.Should().Be(TransferRowChoice.TickOnly);
        area.StorageFolder.Should().Be("Localization");
        area.JobQueue.Should().Be(Utilities.Constants.DataTransferQueue);
        new ServiceCollection().AddLocalizationTransfer().Should().Contain(d => d.ServiceType == typeof(LocalizationTransferItems));
    }
}
