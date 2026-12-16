using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using FluentAssertions;
using FluentValidation.Results;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Services.Transfer;
using Localization.DomainService.Shared;
using Moq;
using Xunit;
using Entry = Localization.DomainService.Services.Glossary;

namespace Localization.DomainService.Tests.Services.Transfer;

/// <summary>Glossary entries in a transfer file (story #258): export with module names, name keys, module checks, writes.</summary>
public sealed class GlossaryTransferItemsTests
{
    private readonly Mock<IGlossaryManagementService> _glossaries = new();
    private readonly Mock<IModuleManagementService> _modules = new();
    private readonly List<Entry> _here = [];
    private readonly List<Entry> _saved = [];

    public GlossaryTransferItemsTests()
    {
        _modules.Setup(m => m.GetModulesAsync(null)).ReturnsAsync(
        [
            new BlocksLanguageModule { ItemId = "m1", ModuleName = "common" },
            new BlocksLanguageModule { ItemId = "m2", ModuleName = "auth" },
        ]);
        _here.Add(new Entry
        {
            ItemId = "g1",
            Name = "Invoice",
            Language = "en-US",
            ModuleIds = ["m2", "gone"],
            Rule = "translate",
            CaseSensitive = false,
            Translations = [new GlossaryTranslationDto { Language = "de-DE", Value = "Rechnung", ForbiddenValues = ["Faktura"] }],
            Status = "approved",
            UsageExamples = ["Send the invoice"],
        });
        _here.Add(new Entry { ItemId = "g2", Name = "Blocks", IsGlobal = true, Rule = "keep" });
        _glossaries.Setup(g => g.GetGlossariesAsync(It.IsAny<GetGlossariesRequest>()))
            .ReturnsAsync((GetGlossariesRequest r) => new GetGlossariesResponse
            {
                Items = [.. _here.Skip(r.PageNumber * r.PageSize).Take(r.PageSize)],
                TotalCount = _here.Count,
            });
        _glossaries.Setup(g => g.SaveGlossaryAsync(It.IsAny<Entry>()))
            .Callback<Entry>(_saved.Add).ReturnsAsync(new ApiResponse());
    }

    private GlossaryTransferItems Sut() => new(_glossaries.Object, _modules.Object);

    [Fact]
    public async Task Export_writes_each_entry_with_its_terminology_and_its_modules_by_name()
    {
        var items = await Sut().ExportAsync(null, CancellationToken.None);

        items[0].ToJsonString().Should().Be(
            """{"name":"Invoice","language":"en-US","isGlobal":false,"modules":["auth"],"rule":"translate","caseSensitive":false,"translations":[{"language":"de-DE","value":"Rechnung","forbiddenValues":["Faktura"]}],"status":"approved","usageExamples":["Send the invoice"]}""");
        items[1].ToJsonString().Should().Be("""{"name":"Blocks","isGlobal":true,"rule":"keep"}""");
    }

    [Fact]
    public async Task Export_reads_every_page()
    {
        for (var i = 0; i < 150; i++) _here.Add(new Entry { ItemId = $"x{i}", Name = $"Term {i}" });

        (await Sut().ExportAsync(null, CancellationToken.None)).Should().HaveCount(152);
    }

    [Fact]
    public async Task Export_of_an_unknown_id_is_item_not_found()
    {
        var act = () => Sut().ExportAsync(["g1", "nope"], CancellationToken.None);

        (await act.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.ItemNotFound);
    }

    [Fact]
    public async Task Keys_are_the_trimmed_name_and_match_ignoring_case()
    {
        var sut = Sut();

        sut.KeyOf(new JsonObject { ["name"] = " invoice " }).Should().Be("invoice");
        sut.KeyOf(new JsonObject { ["name"] = " " }).Should().BeNull();
        (await sut.FindAsync(["INVOICE"], CancellationToken.None)).Single().Id.Should().Be("g1");
    }

    [Fact]
    public async Task An_entry_naming_a_module_not_here_is_blocked()
    {
        var item = new JsonObject { ["name"] = "Term", ["modules"] = new JsonArray("Common", "billing") };
        var reviews = new[] { new TransferItemReview(0, item, "term", null) };

        await Sut().CheckAsync(reviews, CancellationToken.None);

        reviews[0].BlockedCode.Should().Be(DataTransferCodes.ReferenceMissing);
        reviews[0].BlockedValues!["name"]!.GetValue<string>().Should().Be("billing");
    }

    [Fact]
    public async Task Create_saves_every_field_with_module_ids_and_clears_what_the_file_lacks()
    {
        var item = new JsonObject
        {
            ["name"] = "Term",
            ["modules"] = new JsonArray("COMMON"),
            ["rule"] = "forbidden",
            ["translations"] = new JsonArray(new JsonObject { ["language"] = "fr-FR", ["value"] = "Terme" }),
        };

        await Sut().CreateAsync(item, CancellationToken.None);

        var saved = _saved.Single();
        saved.ItemId.Should().BeNull();
        saved.ModuleIds.Should().Equal("m1");
        saved.Rule.Should().Be("forbidden");
        saved.Translations!.Single().Value.Should().Be("Terme");
        saved.Variants.Should().BeEmpty();
        saved.UsageExamples.Should().BeEmpty();
        saved.PartOfSpeech.Should().BeEmpty();
        saved.Version.Should().BeNull();
    }

    [Fact]
    public async Task Update_saves_over_the_found_entry()
    {
        var sut = Sut();
        var found = (await sut.FindAsync(["blocks"], CancellationToken.None)).Single();

        await sut.UpdateAsync(found, new JsonObject { ["name"] = "Blocks", ["isGlobal"] = false }, CancellationToken.None);

        _saved.Single().ItemId.Should().Be("g2");
        _saved.Single().IsGlobal.Should().BeFalse();
    }

    [Fact]
    public async Task A_save_the_service_refuses_is_a_validation_failure_naming_the_field()
    {
        _glossaries.Setup(g => g.SaveGlossaryAsync(It.IsAny<Entry>()))
            .ReturnsAsync(new ApiResponse(string.Empty, [new ValidationFailure("Translations", "bad")]));

        var act = () => Sut().CreateAsync(new JsonObject { ["name"] = "Term" }, CancellationToken.None);

        (await act.Should().ThrowAsync<DataTransferException>()).Which.Values!["field"].Should().Be("translations");
    }
}
