using ClosedXML.Excel;
using FluentAssertions;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Shared.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;
using System.Text;
using Xunit;

namespace Localization.DomainService.Tests.Services.Key.Export
{
    /// <summary>SPEC23 §6.7: the content rules shared by the JSON, CSV and XLSX exports.</summary>
    public sealed class UilmExportGeneratorTests
    {
        private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];

        private static readonly List<BlocksLanguage> Languages =
        [
            new() { LanguageCode = "fr-FR" },
            new() { LanguageCode = "en-US", IsDefault = true },
            new() { LanguageCode = "de-DE" },
        ];

        private static readonly List<BlocksLanguageModule> Modules =
        [
            new() { ItemId = "m-web", ModuleName = "web" },
            new() { ItemId = "m-common", ModuleName = "common" },
        ];

        /// <summary>Deliberately out of order: web before common, SAVE before EMPTY, and two keys with one name.</summary>
        private static List<BlocksLanguageKey> Keys() =>
        [
            new() { ItemId = "k4", ModuleId = "m-web", KeyName = "TITLE", TenantId = "t", Resources = [new Resource { Culture = "en-US", Value = "Title" }] },
            new()
            {
                ItemId = "k2", ModuleId = "m-common", KeyName = "SAVE", TenantId = "t", IsPartiallyTranslated = true, Routes = ["/a"],
                Resources =
                [
                    new Resource { Culture = "en-US", Value = "Save" },
                    new Resource { Culture = "de-DE", Value = "Speichern", CharacterLength = 12 },
                    new Resource { Culture = "fr-FR", Value = "Enregistrer", CharacterLength = 11 },
                    new Resource { Culture = "type", Value = "button" },
                    new Resource { Culture = "it-IT", Value = "Salva" },
                ]
            },
            new() { ItemId = "k1", ModuleId = "m-common", KeyName = "EMPTY", TenantId = "t", Resources = null },
            new() { ItemId = "k3b", ModuleId = "m-web", KeyName = "DUP", TenantId = "t", Resources = [] },
            new() { ItemId = "k3a", ModuleId = "m-web", KeyName = "DUP", TenantId = "t", Resources = [] },
        ];

        private static readonly string[] ExpectedOrder = ["k1", "k2", "k3a", "k3b", "k4"];

        private static async Task<byte[]> Csv(List<BlocksLanguage> languages, List<BlocksLanguageKey> keys)
        {
            using var stream = await new CsvOutputGeneratorService(NullLogger<CsvOutputGeneratorService>.Instance)
                .GenerateAsync<MemoryStream>(languages, Modules, keys, "en-US");
            return stream.ToArray();
        }

        private static async Task<byte[]> Json(List<BlocksLanguage> languages, List<BlocksLanguageKey> keys)
        {
            using var stream = await new JsonOutputGeneratorService(NullLogger<XlsxOutputGeneratorService>.Instance)
                .GenerateAsync<MemoryStream>(languages, Modules, keys, "en-US");
            return stream.ToArray();
        }

        private static Task<XLWorkbook> Xlsx(List<BlocksLanguage> languages, List<BlocksLanguageKey> keys) =>
            new XlsxOutputGeneratorService(NullLogger<XlsxOutputGeneratorService>.Instance)
                .GenerateAsync<XLWorkbook>(languages, Modules, keys, "en-US");

        private static string[] CsvLines(byte[] bytes) =>
            new UTF8Encoding(false).GetString(bytes, Bom.Length, bytes.Length - Bom.Length)
                .Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        // ---- H3, H4: languages ----

        [Fact]
        public async Task H3_json_writes_only_the_selected_languages_non_empty_values()
        {
            var json = JArray.Parse(Encoding.UTF8.GetString(await Json([new() { LanguageCode = "de-DE" }], Keys())));

            json.SelectMany(k => k["Resources"]!).Select(r => (string?)r["Culture"]).Should().OnlyContain(c => c == "de-DE");
            var save = json.Single(k => (string?)k["KeyName"] == "SAVE");
            save["Resources"]!.Should().ContainSingle();
            save["Resources"]![0]!["Value"]!.Value<string>().Should().Be("Speichern");
            save["Resources"]![0]!["CharacterLength"]!.Value<int>().Should().Be(12);
        }

        [Fact]
        public async Task Json_with_all_languages_never_writes_the_type_culture_or_cultures_the_project_does_not_have()
        {
            var json = JArray.Parse(Encoding.UTF8.GetString(await Json(Languages, Keys())));

            var save = json.Single(k => (string?)k["KeyName"] == "SAVE");
            save["Resources"]!.Select(r => (string?)r["Culture"]).Should().BeEquivalentTo("en-US", "de-DE", "fr-FR");
        }

        [Fact]
        public async Task Json_keeps_the_bare_array_shape_and_field_names()
        {
            var bytes = await Json(Languages, Keys());

            bytes.Take(3).Should().NotEqual(Bom, "JSON is UTF-8 without a byte-order mark");
            var json = JArray.Parse(Encoding.UTF8.GetString(bytes));
            var save = (JObject)json.Single(k => (string?)k["KeyName"] == "SAVE");
            save.Properties().Select(p => p.Name).Should().Equal("_id", "TenantId", "ModuleId", "Module", "Routes", "KeyName", "IsPartiallyTranslated", "Resources");
            ((string?)save["Module"]).Should().Be("common");
            ((bool)save["IsPartiallyTranslated"]!).Should().BeTrue();
        }

        // ---- H5: order and determinism ----

        [Fact]
        public async Task H5_every_format_orders_rows_by_module_then_key_then_id()
        {
            var json = JArray.Parse(Encoding.UTF8.GetString(await Json(Languages, Keys())));
            json.Select(k => (string?)k["_id"]).Should().Equal(ExpectedOrder);

            CsvLines(await Csv(Languages, Keys())).Skip(1).Select(l => l.Split(',')[0]).Should().Equal(ExpectedOrder);

            using var workbook = await Xlsx(Languages, Keys());
            var sheet = workbook.Worksheet("Resources");
            Enumerable.Range(2, 5).Select(r => sheet.Cell(r, 1).GetString()).Should().Equal(ExpectedOrder);
        }

        [Fact]
        public async Task H5_two_exports_of_unchanged_data_are_identical()
        {
            (await Csv(Languages, Keys())).Should().Equal(await Csv(Languages, Keys().AsEnumerable().Reverse().ToList()));
            (await Json(Languages, Keys())).Should().Equal(await Json(Languages, Keys().AsEnumerable().Reverse().ToList()));

            using var first = await Xlsx(Languages, Keys());
            using var second = await Xlsx(Languages, Keys().AsEnumerable().Reverse().ToList());
            CellValues(first).Should().Equal(CellValues(second));
        }

        private static List<string> CellValues(XLWorkbook workbook) =>
            workbook.Worksheet("Resources").CellsUsed().Select(c => $"{c.Address}={c.GetString()}").ToList();

        // ---- H6: CSV ----

        [Fact]
        public async Task H6_csv_starts_with_a_bom_and_keeps_the_header()
        {
            var bytes = await Csv(Languages, Keys());

            bytes.Take(3).Should().Equal(Bom);
            CsvLines(bytes)[0].Should().Be("ItemId,ModuleId,Module,KeyName,de-DE,de-DE_CharacterLength,en-US,fr-FR,fr-FR_CharacterLength");
        }

        [Fact]
        public async Task Example2_csv_null_resources_row_has_empty_language_cells()
        {
            var lines = CsvLines(await Csv(Languages, Keys()));

            lines.Should().Contain("k1,m-common,common,EMPTY,,,,,");
            lines.Should().Contain("k2,m-common,common,SAVE,Speichern,12,Save,Enregistrer,11");
        }

        // ---- C5: null resources never fail ----

        [Fact]
        public async Task C5_json_and_xlsx_write_a_key_without_resources()
        {
            var json = JArray.Parse(Encoding.UTF8.GetString(await Json(Languages, Keys())));
            json.Single(k => (string?)k["KeyName"] == "EMPTY")["Resources"]!.Should().BeEmpty();

            using var workbook = await Xlsx(Languages, Keys());
            workbook.Should().NotBeNull();
            var sheet = workbook.Worksheet("Resources");
            sheet.Cell(2, 4).GetString().Should().Be("EMPTY");
            Enumerable.Range(5, 5).Select(c => sheet.Cell(2, c).GetString()).Should().OnlyContain(v => v.Length == 0);
        }

        // ---- H13: zero keys ----

        [Fact]
        public async Task H13_no_keys_gives_a_header_only_file_or_an_empty_array()
        {
            CsvLines(await Csv(Languages, [])).Should().ContainSingle();
            JArray.Parse(Encoding.UTF8.GetString(await Json(Languages, []))).Should().BeEmpty();
            using var workbook = await Xlsx(Languages, []);
            workbook.Worksheet("Resources").LastRowUsed()!.RowNumber().Should().Be(1);
        }

        [Fact]
        public async Task Json_as_a_string_is_still_available_for_existing_callers()
        {
            var json = await new JsonOutputGeneratorService(NullLogger<XlsxOutputGeneratorService>.Instance)
                .GenerateAsync<string>(Languages, Modules, Keys(), "en-US");

            json.Should().Be(Encoding.UTF8.GetString(await Json(Languages, Keys())));
        }

        // ---- XLSX layout and C7 ----

        [Fact]
        public async Task Xlsx_keeps_the_sheet_hidden_columns_and_frozen_header()
        {
            using var workbook = await Xlsx(Languages, Keys());

            var sheet = workbook.Worksheet("Resources");
            sheet.Column(1).IsHidden.Should().BeTrue();
            sheet.Column(2).IsHidden.Should().BeTrue();
            sheet.SheetView.SplitRow.Should().Be(1);
            Enumerable.Range(1, 9).Select(c => sheet.Cell(1, c).GetString()).Should().Equal(
                "ItemId", "ModuleId", "Module", "KeyName", "de-DE", "de-DE_CharacterLength", "en-US", "fr-FR", "fr-FR_CharacterLength");
            // Row 3 is SAVE (row 2 is EMPTY): its values and character lengths are written.
            Enumerable.Range(4, 6).Select(c => sheet.Cell(3, c).GetString()).Should().Equal("SAVE", "Speichern", "12", "Save", "Enregistrer", "11");
        }

        [Fact]
        public async Task C7_a_value_longer_than_excel_allows_fails_with_the_module_key_and_culture()
        {
            var keys = Keys();
            keys.Add(new BlocksLanguageKey
            {
                ItemId = "k9", ModuleId = "m-common", KeyName = "LEGAL_TEXT",
                Resources = [new Resource { Culture = "de-DE", Value = new string('x', UilmExportErrorCodes.XlsxMaxCellLength + 1) }]
            });

            var act = () => Xlsx(Languages, keys);

            var error = (await act.Should().ThrowAsync<UilmExportException>()).Which;
            error.Code.Should().Be(UilmExportErrorCodes.XlsxCellTooLong);
            error.Message.Should().Be("Key common/LEGAL_TEXT has a de-DE value longer than Excel allows (32,767 characters). Export as CSV or JSON.");
        }

        [Fact]
        public async Task C7_a_value_of_exactly_the_limit_is_written_whole()
        {
            var value = new string('x', UilmExportErrorCodes.XlsxMaxCellLength);
            using var workbook = await Xlsx(Languages,
                [new BlocksLanguageKey { ItemId = "k", ModuleId = "m-common", KeyName = "K", Resources = [new Resource { Culture = "de-DE", Value = value }] }]);

            workbook.Worksheet("Resources").Cell(2, 5).GetString().Should().HaveLength(UilmExportErrorCodes.XlsxMaxCellLength);
        }
    }
}
