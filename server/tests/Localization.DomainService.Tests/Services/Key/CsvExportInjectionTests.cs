using System.Text;
using FluentAssertions;
using Localization.DomainService.Services;
using Localization.DomainService.Services.Import;
using Localization.DomainService.Tests.Shared;
using Xunit;
using BlocksLanguage = Localization.DomainService.Repositories.BlocksLanguage;
using BlocksLanguageKey = Localization.DomainService.Repositories.BlocksLanguageKey;
using BlocksLanguageModule = Localization.DomainService.Repositories.BlocksLanguageModule;
using Resource = Localization.DomainService.Services.Resource;

namespace Localization.DomainService.Tests
{
    /// <summary>Spec F7 (H12, H13): the CSV export escapes spreadsheet formulas and the CSV import reads the escaped value back.</summary>
    public sealed class CsvExportInjectionTests
    {
        private static readonly string[] _dangerous =
        {
            "=HYPERLINK(\"http://x\",\"y\")", "+SUM(A1)", "-5", "@cmd", "\tTab", "\rReturn", "=1+1", "plain", "", "'quoted", "a=b",
        };

        private static readonly string[] _escaped = { "'=HYPERLINK(\"http://x\",\"y\")", "'+SUM(A1)", "'-5", "'@cmd", "'\tTab", "'\rReturn", "'=1+1", "'=web" };
        private static readonly string[] _unchanged = { "plain", "'quoted", "a=b", "de-DE_CharacterLength", "20" };

        public CsvExportInjectionTests() => TestBlocksContext.Set("tenant-csv-injection");

        private static List<BlocksLanguage> Languages() => new()
        {
            new() { LanguageCode = "en-US", LanguageName = "English", IsDefault = true },
            new() { LanguageCode = "de-DE", LanguageName = "German" },
        };

        private static List<BlocksLanguageKey> Keys() => _dangerous.Select((value, i) => new BlocksLanguageKey
        {
            ItemId = "id-" + i, ModuleId = "m1", KeyName = "key." + i,
            Resources = new[] { new Resource { Culture = "en-US", Value = value }, new Resource { Culture = "de-DE", Value = value, CharacterLength = 20 } },
        }).ToList();

        private static async Task<byte[]> Export(List<BlocksLanguageKey> keys, string moduleName = "web")
        {
            var stream = await new CsvOutputGeneratorService().GenerateAsync<MemoryStream>(
                Languages(), new List<BlocksLanguageModule> { new() { ItemId = "m1", ModuleName = moduleName } }, keys, "en-US").ConfigureAwait(false);
            using (stream)
            {
                return stream.ToArray();
            }
        }

        [Fact]
        public async Task F7_H12_no_exported_cell_starts_with_a_formula_character()
        {
            var fields = Fields(await Export(Keys(), moduleName: "=web"));

            fields.Should().NotContain(f => f.Length > 0 && "=+-@\t\r".Contains(f[0], StringComparison.Ordinal), "a cell never starts with a formula character");
            fields.Should().Contain(_escaped);
            fields.Should().Contain(_unchanged, "other values are written as before");
        }

        private static List<string> Fields(byte[] bytes)
        {
            using var reader = new CsvHelper.CsvReader(new StreamReader(new MemoryStream(bytes)), System.Globalization.CultureInfo.InvariantCulture);
            var fields = new List<string>();
            while (reader.Read())
            {
                for (var i = 0; reader.TryGetField<string>(i, out var field); i++)
                {
                    fields.Add(field!);
                }
            }
            return fields;
        }

        [Fact]
        public async Task F7_H13_an_exported_file_imports_back_with_its_exact_values()
        {
            var keys = Keys();
            var bytes = await Export(keys, moduleName: "=web");

            var parsed = await UilmImportStreamParser.ParseAsync(new MemoryStream(bytes), "export.csv");

            parsed.Rows.Should().HaveCount(keys.Count);
            foreach (var row in parsed.Rows)
            {
                var key = keys.Single(k => k.ItemId == row.ItemId);
                (row.ItemId, row.ModuleId, row.ModuleName, row.KeyName).Should().Be((key.ItemId, key.ModuleId, "=web", key.KeyName));
                row.Resources.Select(r => (r.Culture, r.Value ?? string.Empty)).Should().BeEquivalentTo(key.Resources!.Select(r => (r.Culture, r.Value ?? string.Empty)), key.KeyName);
                row.Resources.Single(r => r.Culture == "de-DE").CharacterLength.Should().Be(20);
            }
        }

        [Fact]
        public void F7_the_writer_escapes_injection()
        {
            CsvOutputGeneratorService.WriterConfiguration.InjectionOptions.Should().Be(CsvHelper.Configuration.InjectionOptions.Escape);
        }
    }
}
