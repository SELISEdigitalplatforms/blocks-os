using System.IO.Compression;
using System.Text;
using FluentAssertions;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Services.Import;
using Localization.DomainService.Tests.Shared;
using Xunit;
using BlocksLanguageKey = Localization.DomainService.Repositories.BlocksLanguageKey;

namespace Localization.DomainService.Tests.Services.Key.Import
{
    /// <summary>SPEC20 §6.1: the rules the review, the apply re-check and the worker share.</summary>
    public sealed class UilmImportAnalyzerTests
    {
        private static readonly string[] _languages = { "en-US", "de-DE" };
        private static readonly string[] _english = { "en-US" };
        private static readonly string[] _italianOnly = { "it-IT" };
        private static readonly string[] _threeLanguages = { "en-US", "de-DE", "fr-FR" };
        private static readonly string[] _sampleA = { "a" };
        private static readonly string[] _sampleModules = { "web", "fresh" };
        private readonly List<BlocksLanguageModule> _modules = new() { new() { ItemId = "m1", ModuleName = "web" } };
        private readonly List<BlocksLanguageKey> _keys = new()
        {
            UilmImportFixtures.StoredKey("m1", "btn.save", new Dictionary<string, string?> { ["en-US"] = "Save", ["de-DE"] = "Speichern" }),
        };

        public UilmImportAnalyzerTests() => TestBlocksContext.Set("tenant-analyzer");

        private Task<UilmImportAnalysis> Analyze(byte[] bytes, string fileName, IEnumerable<string>? languages = null) =>
            UilmImportAnalyzer.AnalyzeAsync(UilmImportFixtures.Parse(bytes, fileName), languages ?? _languages, _modules.Select(Clone),
                pairs => Task.FromResult<IReadOnlyList<BlocksLanguageKey>>(_keys.Where(k => pairs.Contains((k.ModuleId, k.KeyName))).ToList()));

        private static BlocksLanguageModule Clone(BlocksLanguageModule m) => new() { ItemId = m.ItemId, ModuleName = m.ModuleName };

        private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

        private static UilmImportException Refused(byte[] bytes, string fileName) =>
            FluentActions.Invoking(() => UilmImportFixtures.Parse(bytes, fileName)).Should().Throw<UilmImportException>().Which;

        private const string _example1 = "[{\"Module\":\"web\",\"KeyName\":\"btn.save\",\"Resources\":[{\"Culture\":\"de-DE\",\"Value\":\"Sichern\"},{\"Culture\":\"it-IT\",\"Value\":\"Salva\"}]}," +
                                        "{\"Module\":\"app\",\"KeyName\":\"title\",\"Resources\":[{\"Culture\":\"en-US\",\"Value\":\"Home\"}]}," +
                                        "{\"Module\":\"web\",\"KeyName\":\" \",\"Resources\":[]}]";

        // ---------------------------------------------------------------- spec F1 H4: cultures dropped at parse time

        private async Task<UilmImportAnalysis> AnalyzeParsedWithProjectCultures(byte[] bytes, string fileName) =>
            await UilmImportAnalyzer.AnalyzeAsync(
                await UilmImportStreamParser.ParseAsync(new MemoryStream(bytes), fileName, projectCultures: _languages).ConfigureAwait(false),
                _languages, _modules.Select(Clone),
                pairs => Task.FromResult<IReadOnlyList<BlocksLanguageKey>>(_keys.Where(k => pairs.Contains((k.ModuleId, k.KeyName))).ToList())).ConfigureAwait(false);

        [Theory]
        [InlineData("keys.json")]
        [InlineData("keys.csv")]
        [InlineData("keys.xlsx")]
        public async Task F1_H4_skipped_cultures_are_reported_exactly_as_when_every_culture_was_parsed(string fileName)
        {
            ArgumentNullException.ThrowIfNull(fileName);
            var unknown = Enumerable.Range(0, 150).Select(i => "xx-" + i.ToString("D3", System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            var cultures = _languages.Concat(unknown).ToArray();
            var rows = Enumerable.Range(0, 3).Select(i => new FixtureRow(null, "web", "k" + i, cultures.ToDictionary(c => c, c => (string?)(c + " " + i)))).ToList();
            var bytes = fileName.EndsWith(".json", StringComparison.Ordinal) ? UilmImportFixtures.Json(rows)
                : fileName.EndsWith(".csv", StringComparison.Ordinal) ? UilmImportFixtures.CsvFile(rows, cultures)
                : UilmImportFixtures.Xlsx(rows, cultures);

            var before = await Analyze(bytes, fileName);
            var after = await AnalyzeParsedWithProjectCultures(bytes, fileName);

            after.Languages.Should().BeEquivalentTo(before.Languages, o => o.WithStrictOrdering());
            after.Languages.Unknown.Should().HaveCount(150);
            after.Languages.Imported.Should().Equal("de-DE", "en-US");
            after.Warnings.Should().BeEquivalentTo(before.Warnings, o => o.WithStrictOrdering());
            after.Warnings.Single(w => w.Code == "unknownLanguages").Should().BeEquivalentTo(new { Count = 150, Samples = unknown.Take(5).ToList() });
            after.ToResult().SkippedLanguages.Should().Equal(before.ToResult().SkippedLanguages);
            after.Fingerprint.Should().Be(before.Fingerprint);
            after.Rows.Should().BeEquivalentTo(before.Rows, o => o.WithStrictOrdering());
            after.Rows.SelectMany(r => r.Incoming ?? Array.Empty<ParsedImportResource>()).Should().OnlyContain(v => v.Culture == "en-US" || v.Culture == "de-DE");
        }

        // ---------------------------------------------------------------- Example 1, statuses, modules

        [Fact]
        public async Task Example1_mixed_json_is_classified_with_its_summary_modules_languages_and_warnings()
        {
            var analysis = await Analyze(Utf8(_example1), "keys.json");

            analysis.Format.Should().Be("json");
            analysis.Summary.Should().BeEquivalentTo(new UilmImportReviewSummary { TotalKeys = 3, NewKeys = 1, ChangedKeys = 1, UnchangedKeys = 0, BlockedKeys = 1, NewModules = 1 });
            analysis.Languages.Imported.Should().Equal("de-DE", "en-US");
            analysis.Languages.Unknown.Should().Equal("it-IT");
            analysis.Warnings.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Code = "unknownLanguages", Count = 1 });
            analysis.Modules.Select(m => (m.ModuleName, m.ModuleId, m.IsNew, m.NewKeys, m.ChangedKeys, m.UnchangedKeys, m.BlockedKeys))
                .Should().Equal(("app", null, true, 1, 0, 0, 0), ("web", "m1", false, 0, 1, 0, 1));

            var changed = analysis.Rows.Single(r => r.Row.Status == "changed").Row;
            changed.KeyName.Should().Be("btn.save");
            changed.Changes.Should().ContainSingle().Which.Should().BeEquivalentTo(new UilmImportKeyChange { Culture = "de-DE", Current = "Speichern", Incoming = "Sichern" });
            analysis.Rows.Select(r => r.Row.RowIndex).Should().Equal(1, 2, 3);
            analysis.Rows[2].Row.Should().BeEquivalentTo(new { Status = "blocked", ReasonCode = "emptyKeyName", ModuleName = "web" });
            analysis.Rows[1].Row.Changes.Should().ContainSingle().Which.Should().BeEquivalentTo(new UilmImportKeyChange { Culture = "en-US", Current = null, Incoming = "Home" });
            analysis.ToResult().Should().BeEquivalentTo(new UilmImportResult { Created = 1, Updated = 1, Unchanged = 0, Skipped = 1, NewModules = 1, SkippedLanguages = _italianOnly });
        }

        [Fact]
        public async Task H2_the_same_rows_give_the_same_counts_in_json_csv_and_xlsx()
        {
            var rows = new List<FixtureRow>
            {
                new("m1", "web", "btn.save", new Dictionary<string, string?> { ["en-US"] = "Save", ["de-DE"] = "Sichern" }),
                new(null, "web", "btn.cancel", new Dictionary<string, string?> { ["en-US"] = "Cancel", ["de-DE"] = "" }),
                new(null, "app", "title", new Dictionary<string, string?> { ["en-US"] = "Home", ["de-DE"] = "Start" }),
                new(null, null, "orphan", new Dictionary<string, string?> { ["en-US"] = "x" }),
            };
            var cultures = new[] { "en-US", "de-DE" };

            var json = await Analyze(UilmImportFixtures.Json(rows), "k.json");
            var csv = await Analyze(UilmImportFixtures.CsvFile(rows, cultures), "k.csv");
            var xlsx = await Analyze(UilmImportFixtures.Xlsx(rows, cultures), "k.xlsx");

            foreach (var analysis in new[] { json, csv, xlsx })
            {
                analysis.Summary.Should().BeEquivalentTo(new UilmImportReviewSummary { TotalKeys = 4, NewKeys = 2, ChangedKeys = 1, UnchangedKeys = 0, BlockedKeys = 1, NewModules = 1 });
                analysis.Rows.Single(r => r.Row.Status == "blocked").Row.ReasonCode.Should().Be("missingModule");
            }
            csv.Fingerprint.Should().Be(json.Fingerprint);
            xlsx.Fingerprint.Should().Be(json.Fingerprint);
        }

        [Fact]
        public async Task H2_the_F10k_fixture_is_3000_new_3000_changed_4000_unchanged_in_every_format()
        {
            var (rows, modules, keys) = UilmImportFixtures.F10k();
            _modules.Clear(); _modules.AddRange(modules);
            _keys.Clear(); _keys.AddRange(keys);
            var languages = UilmImportFixtures.TenLanguages;

            foreach (var (bytes, name) in new[]
            {
                (UilmImportFixtures.Json(rows), "f10k.json"),
                (UilmImportFixtures.CsvFile(rows, languages), "f10k.csv"),
                (UilmImportFixtures.Xlsx(rows, languages), "f10k.xlsx"),
            })
            {
                var analysis = await Analyze(bytes, name, languages);
                analysis.Summary.Should().BeEquivalentTo(new UilmImportReviewSummary { TotalKeys = 10_000, NewKeys = 3_000, ChangedKeys = 3_000, UnchangedKeys = 4_000, BlockedKeys = 0, NewModules = 0 }, name);
                analysis.Modules.Should().HaveCount(50);
            }
        }

        // ---------------------------------------------------------------- merge (H6, Example 2)

        [Fact]
        public async Task Example2_an_xlsx_with_an_empty_cell_is_unchanged_and_the_merge_keeps_the_stored_value()
        {
            var rows = new List<FixtureRow> { new("m1", "web", "btn.save", new Dictionary<string, string?> { ["en-US"] = "Save", ["de-DE"] = "" }) };

            var analysis = await Analyze(UilmImportFixtures.Xlsx(rows, _languages), "keys.xlsx");

            analysis.Summary.UnchangedKeys.Should().Be(1);
            var identity = analysis.Identities.Single();
            UilmImportAnalyzer.Merge(identity.Existing!.Resources, identity.Values.Values).Select(r => (r.Culture, r.Value))
                .Should().BeEquivalentTo(new[] { ("en-US", "Save"), ("de-DE", "Speichern") });
        }

        [Fact]
        public void H6_merge_overwrites_only_non_empty_values_and_keeps_cultures_absent_from_the_file()
        {
            var stored = new[]
            {
                new Resource { Culture = "en-US", Value = "Save", CharacterLength = 4 },
                new Resource { Culture = "de-DE", Value = "Speichern", CharacterLength = 9 },
                new Resource { Culture = "fr-FR", Value = "Enregistrer", CharacterLength = 11 },
            };
            var incoming = new[]
            {
                new ParsedImportResource { Culture = "en-US", Value = "Store" },
                new ParsedImportResource { Culture = "de-DE", Value = "" },
                new ParsedImportResource { Culture = "it-IT", Value = "Salva", CharacterLength = 5 },
            };

            UilmImportAnalyzer.Merge(stored, incoming).Select(r => (r.Culture, r.Value, r.CharacterLength)).Should().BeEquivalentTo(new[]
            {
                ("en-US", "Store", 4), ("de-DE", "Speichern", 9), ("fr-FR", "Enregistrer", 11), ("it-IT", "Salva", 5),
            });
            stored[0].Value.Should().Be("Save", "the stored array is not changed in place");
        }

        // ---------------------------------------------------------------- languages, duplicates, modules, blocked

        [Fact]
        public async Task H5_cultures_match_the_project_case_insensitively_and_unknown_ones_are_dropped()
        {
            var analysis = await Analyze(Utf8("[{\"Module\":\"app\",\"KeyName\":\"k\",\"Resources\":[{\"Culture\":\"DE-de\",\"Value\":\"Hallo\"},{\"Culture\":\"zh-Hans\",\"Value\":\"x\"},{\"Culture\":\"it-IT\",\"Value\":\"y\"}]}]"), "k.json");

            analysis.Languages.Imported.Should().Equal("de-DE");
            analysis.Languages.Unknown.Should().Equal("it-IT", "zh-Hans");
            analysis.Warnings.Single(w => w.Code == "unknownLanguages").Count.Should().Be(2);
            analysis.Identities.Single().Values.Keys.Should().Equal("de-DE");
        }

        [Fact]
        public async Task H12_repeated_keys_are_folded_with_the_later_non_empty_value_and_warned_about()
        {
            var json = "[{\"Module\":\"web\",\"KeyName\":\"a\",\"Resources\":[{\"Culture\":\"en-US\",\"Value\":\"one\"},{\"Culture\":\"de-DE\",\"Value\":\"eins\"}]}," +
                       "{\"ModuleId\":\"m1\",\"Module\":\"web\",\"KeyName\":\"a\",\"Resources\":[{\"Culture\":\"en-US\",\"Value\":\"two\"},{\"Culture\":\"de-DE\",\"Value\":\"\"}]}," +
                       "{\"Module\":\"web\",\"KeyName\":\"a\",\"Resources\":[]}]";

            var analysis = await Analyze(Utf8(json), "k.json");

            analysis.Summary.TotalKeys.Should().Be(1);
            analysis.Identities.Single().Values.Values.Select(v => (v.Culture, v.Value)).Should().BeEquivalentTo(new[] { ("en-US", "two"), ("de-DE", "eins") });
            analysis.Warnings.Single(w => w.Code == "duplicateKeysInFile").Should().BeEquivalentTo(new { Count = 2, Samples = _sampleA });
            analysis.Rows.Single().Row.RowIndex.Should().Be(1);
        }

        [Fact]
        public async Task H13_a_module_id_that_is_not_found_resolves_by_name_or_creates_the_module_with_a_warning()
        {
            var json = "[{\"ModuleId\":\"gone\",\"Module\":\"web\",\"KeyName\":\"btn.save\",\"Resources\":[]}," +
                       "{\"ModuleId\":\"m-new\",\"Module\":\"fresh\",\"KeyName\":\"k\",\"Resources\":[]}]";

            var analysis = await Analyze(Utf8(json), "k.json");

            analysis.Identities[0].Module.ItemId.Should().Be("m1");
            analysis.Identities[0].Existing.Should().NotBeNull();
            analysis.Identities[1].ModuleIsNew.Should().BeTrue();
            analysis.NewModules.Should().ContainSingle().Which.Should().BeEquivalentTo(new { ItemId = "m-new", ModuleName = "fresh" });
            analysis.Warnings.Single(w => w.Code == "moduleIdNotFound").Should().BeEquivalentTo(new { Count = 2, Samples = _sampleModules });
        }

        [Fact]
        public async Task C14_rows_without_a_key_name_or_a_module_are_blocked_and_never_written()
        {
            var csv = "ItemId,ModuleId,Module,KeyName,en-US\n" +
                      ",,web,,Lost\n" +
                      ",,,orphan,Lost\n" +
                      ",,web,kept,Kept\n";

            var analysis = await Analyze(Utf8(csv), "k.csv");

            analysis.Rows.Select(r => (r.Row.RowIndex, r.Row.Status, r.Row.ReasonCode)).Should().Equal(
                (1, "blocked", "emptyKeyName"), (2, "blocked", "missingModule"), (3, "new", null));
            analysis.Identities.Should().ContainSingle().Which.KeyName.Should().Be("kept");
            analysis.Modules.Select(m => (m.ModuleName, m.BlockedKeys)).Should().Equal(("", 1), ("web", 1));
        }

        [Fact]
        public async Task The_partially_translated_flag_changes_a_key_only_when_the_file_carries_it()
        {
            _keys[0].IsPartiallyTranslated = true;
            var carried = await Analyze(Utf8("[{\"ModuleId\":\"m1\",\"Module\":\"web\",\"KeyName\":\"btn.save\",\"IsPartiallyTranslated\":false,\"Resources\":[]}]"), "k.json");
            var absent = await Analyze(Utf8("ItemId,ModuleId,Module,KeyName,en-US\n,m1,web,btn.save,Save\n"), "k.csv");

            carried.Summary.ChangedKeys.Should().Be(1);
            carried.Identities.Single().IsPartiallyTranslated.Should().BeFalse();
            absent.Summary.UnchangedKeys.Should().Be(1);
            absent.Identities.Single().IsPartiallyTranslated.Should().BeNull();
        }

        // ---------------------------------------------------------------- #304: CharacterLength (D14), pair lookup

        [Fact]
        public async Task Issue304_H4_a_length_only_difference_is_changed_with_the_equal_value_on_both_sides()
        {
            _keys[0].Resources.Single(r => r.Culture == "en-US").CharacterLength = 10;

            var analysis = await Analyze(Utf8("ItemId,ModuleId,Module,KeyName,en-US,en-US_CharacterLength\n,m1,web,btn.save,Save,20\n"), "k.csv");

            analysis.Summary.ChangedKeys.Should().Be(1);
            analysis.Rows.Single().Row.Changes.Should().ContainSingle()
                .Which.Should().BeEquivalentTo(new UilmImportKeyChange { Culture = "en-US", Current = "Save", Incoming = "Save" });
            analysis.Identities.Single().Status.Should().Be(UilmImportKeyStatus.Changed);
            UilmImportAnalyzer.Merge(_keys[0].Resources, analysis.Identities.Single().Values.Values)
                .Single(r => r.Culture == "en-US").CharacterLength.Should().Be(20, "the merge writes the file's length");
        }

        [Theory]
        [InlineData("ItemId,ModuleId,Module,KeyName,en-US\n,m1,web,btn.save,Save\n", "k.csv")]
        [InlineData("ItemId,ModuleId,Module,KeyName,en-US,en-US_CharacterLength\n,m1,web,btn.save,Save,10\n", "k.csv")]
        [InlineData("ItemId,ModuleId,Module,KeyName,en-US,en-US_CharacterLength\n,m1,web,btn.save,Save,\n", "k.csv")]
        [InlineData("[{\"ModuleId\":\"m1\",\"Module\":\"web\",\"KeyName\":\"btn.save\",\"Resources\":[{\"Culture\":\"en-US\",\"Value\":\"Save\",\"CharacterLength\":10}]}]", "k.json")]
        public async Task Issue304_C8_no_length_or_the_same_length_is_unchanged(string content, string fileName)
        {
            _keys[0].Resources.Single(r => r.Culture == "en-US").CharacterLength = 10;

            var analysis = await Analyze(Utf8(content), fileName);

            analysis.Summary.UnchangedKeys.Should().Be(1);
            analysis.Rows.Single().Row.Changes.Should().BeEmpty();
        }

        [Fact]
        public async Task Issue304_H4_a_json_length_change_is_changed()
        {
            var analysis = await Analyze(Utf8("[{\"ModuleId\":\"m1\",\"Module\":\"web\",\"KeyName\":\"btn.save\",\"Resources\":[{\"Culture\":\"en-US\",\"Value\":\"Save\",\"CharacterLength\":7}]}]"), "k.json");

            analysis.Summary.ChangedKeys.Should().Be(1);
            analysis.Rows.Single().Row.Changes.Should().ContainSingle().Which.Current.Should().Be("Save");
        }

        [Fact]
        public async Task Issue304_C8_a_flag_only_difference_stays_changed_without_change_entries()
        {
            _keys[0].IsPartiallyTranslated = true;

            var analysis = await Analyze(Utf8("[{\"ModuleId\":\"m1\",\"Module\":\"web\",\"KeyName\":\"btn.save\",\"IsPartiallyTranslated\":false,\"Resources\":[{\"Culture\":\"en-US\",\"Value\":\"Save\"}]}]"), "k.json");

            analysis.Summary.ChangedKeys.Should().Be(1);
            analysis.Rows.Single().Row.Changes.Should().BeEmpty();
        }

        [Fact]
        public async Task Issue304_H11_the_loader_gets_the_distinct_exact_pairs_of_existing_modules_only()
        {
            _modules.Add(new BlocksLanguageModule { ItemId = "m2", ModuleName = "app" });
            IReadOnlyCollection<(string ModuleId, string KeyName)>? requested = null;
            var file = Utf8("[{\"ModuleId\":\"m1\",\"Module\":\"web\",\"KeyName\":\"a\"},{\"ModuleId\":\"m2\",\"Module\":\"app\",\"KeyName\":\"b\"}," +
                            "{\"ModuleId\":\"m1\",\"Module\":\"web\",\"KeyName\":\"a\"},{\"Module\":\"fresh\",\"KeyName\":\"c\"}]");

            await UilmImportAnalyzer.AnalyzeAsync(UilmImportFixtures.Parse(file, "k.json"), _languages, _modules.Select(Clone), pairs =>
            {
                requested = pairs;
                return Task.FromResult<IReadOnlyList<BlocksLanguageKey>>(Array.Empty<BlocksLanguageKey>());
            });

            requested.Should().BeEquivalentTo(new[] { ("m1", "a"), ("m2", "b") });
        }

        // ---------------------------------------------------------------- limits (C4, C5) and structure (C6, C7)

        [Fact]
        public void D3_a_file_over_the_size_limit_is_refused_with_413_while_it_is_read()
        {
            // Whitespace parses until the limit, so the size check (not a parse error) refuses it.
            var bytes = new byte[UilmImportLimits.MaxFileBytes + 1];
            Array.Fill(bytes, (byte)' ');
            var refused = Refused(bytes, "big.json");
            refused.Code.Should().Be("FILE_TOO_LARGE");
            refused.StatusCode.Should().Be(413);
        }

        [Fact]
        public void D3_more_rows_than_the_key_limit_are_refused_in_every_format_and_the_limit_is_accepted()
        {
            static List<FixtureRow> Rows(int count) => Enumerable.Range(0, count)
                .Select(i => new FixtureRow(null, "m", "k" + i, new Dictionary<string, string?> { ["en-US"] = "v" })).ToList();
            var tooMany = Rows(UilmImportLimits.MaxKeyRows + 1);

            Refused(UilmImportFixtures.Json(tooMany), "f.json").Code.Should().Be("TOO_MANY_KEYS");
            Refused(UilmImportFixtures.CsvFile(tooMany, _english), "f.csv").Code.Should().Be("TOO_MANY_KEYS");
            Refused(UilmImportFixtures.Xlsx(tooMany, _english), "f.xlsx").Code.Should().Be("TOO_MANY_KEYS");
            UilmImportFixtures.Parse(UilmImportFixtures.Json(Rows(UilmImportLimits.MaxKeyRows)), "limit.json").Rows.Should().HaveCount(UilmImportLimits.MaxKeyRows);
        }

        [Fact]
        public void C5_an_xlsx_that_expands_beyond_its_limit_is_refused_before_it_is_loaded()
        {
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                using var entry = zip.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.SmallestSize).Open();
                var zeros = new byte[1024 * 1024];
                for (var i = 0; i <= UilmImportLimits.MaxXlsxUncompressedBytes / zeros.Length; i++) entry.Write(zeros);
            }

            var bytes = buffer.ToArray();
            bytes.LongLength.Should().BeLessThan(UilmImportLimits.MaxFileBytes);
            var refused = Refused(bytes, "bomb.xlsx");
            refused.Code.Should().Be("INVALID_FILE");
            refused.Problems.Single().Message.Should().Be(UilmImportStreamParser.WorkbookTooLargeMessage);
        }

        [Theory]
        [InlineData("{ not json", "keys.json")]
        [InlineData("{\"KeyName\":\"a\"}", "keys.json")]
        [InlineData("[{\"Module\":\"m\",\"KeyName\":\"a\",\"Resources\":\"x\"}]", "keys.json")]
        [InlineData("[{\"Module\":\"m\",\"KeyName\":\"a\",\"Resources\":[1]}]", "keys.json")]
        [InlineData("[1]", "keys.json")]
        [InlineData("not a workbook", "keys.xlsx")]
        public void C6_a_malformed_file_is_refused_as_invalid_with_problems(string content, string fileName)
        {
            var refused = Refused(Utf8(content), fileName);
            refused.Code.Should().Be("INVALID_FILE");
            refused.StatusCode.Should().Be(400);
            refused.Problems.Should().NotBeEmpty();
        }

        [Fact]
        public void C6_problems_are_capped_at_20()
        {
            var json = "[" + string.Join(',', Enumerable.Repeat("1", 30)) + "]";
            Refused(Utf8(json), "k.json").Problems.Should().HaveCount(20);
        }

        [Fact]
        public void Example6_a_csv_without_the_key_name_column_names_the_missing_column()
        {
            var refused = Refused(Utf8("ItemId,ModuleId,Module,en-US\n1,m1,web,Save\n"), "keys.csv");

            refused.Code.Should().Be("MISSING_COLUMNS");
            refused.Problems.Should().ContainSingle().Which.Should().BeEquivalentTo(new UilmImportProblem { Row = 0, Message = "KeyName" });
        }

        [Fact]
        public void C6_an_xlsx_without_required_columns_lists_each_one()
        {
            var bytes = UilmImportFixtures.Xlsx(new List<FixtureRow>(), _english, s => { s.Cell(1, 1).Value = "Id"; s.Cell(1, 4).Value = "Key"; s.Cell(2, 5).Value = "x"; });
            var refused = Refused(bytes, "k.xlsx");
            refused.Code.Should().Be("MISSING_COLUMNS");
            refused.Problems.Select(p => p.Message).Should().Equal("ItemId", "KeyName");
        }

        [Theory]
        [InlineData("[]", "keys.json")]
        [InlineData("ItemId,ModuleId,Module,KeyName,en-US\n", "keys.csv")]
        [InlineData("", "keys.csv")]
        public void C6_a_file_without_key_rows_is_empty(string content, string fileName)
        {
            Refused(Utf8(content), fileName).Code.Should().Be("EMPTY_FILE");
        }

        [Theory]
        [InlineData("notes.txt")]
        [InlineData("keys.xliff")] // #416: .xlf is a format now; XLIFF under another extension is not.
        [InlineData("keys")]
        public void C7_other_extensions_are_unsupported(string fileName)
        {
            Refused(Utf8("[]"), fileName).Code.Should().Be("UNSUPPORTED_FILE_TYPE");
        }

        [Theory]
        [InlineData("KEYS.JSON", "json")]
        [InlineData("keys.Csv", "csv")]
        [InlineData("keys.XLSX", "xlsx")]
        public void The_format_is_chosen_by_a_case_insensitive_extension(string fileName, string format)
        {
            UilmImportAnalyzer.FormatOf(fileName).Should().Be(format);
        }

        // ---------------------------------------------------------------- fingerprint (C9)

        [Fact]
        public async Task C9_the_fingerprint_is_stable_and_changes_with_each_dependency_of_the_review()
        {
            var file = Utf8(_example1);
            var baseline = (await Analyze(file, "k.json")).Fingerprint;
            (await Analyze(file, "k.json")).Fingerprint.Should().Be(baseline, "the same project gives the same fingerprint");

            // A key outside the file changes: no effect.
            _keys.Add(UilmImportFixtures.StoredKey("m1", "other", new Dictionary<string, string?> { ["en-US"] = "x" }));
            (await Analyze(file, "k.json")).Fingerprint.Should().Be(baseline);

            // A language is added.
            (await Analyze(file, "k.json", _threeLanguages)).Fingerprint.Should().NotBe(baseline);

            // A reviewed key is edited.
            var saved = _keys[0];
            saved.LastUpdateDate = saved.LastUpdateDate.AddSeconds(1);
            var edited = (await Analyze(file, "k.json")).Fingerprint;
            edited.Should().NotBe(baseline);

            // A key the review saw as new now exists (its module was created meanwhile).
            _modules.Add(new BlocksLanguageModule { ItemId = "m2", ModuleName = "app" });
            var moduleCreated = (await Analyze(file, "k.json")).Fingerprint;
            moduleCreated.Should().NotBe(edited);
            _keys.Add(UilmImportFixtures.StoredKey("m2", "title", new Dictionary<string, string?> { ["en-US"] = "Home" }));
            (await Analyze(file, "k.json")).Fingerprint.Should().NotBe(moduleCreated);

            var current = (await Analyze(file, "k.json")).Fingerprint;

            // A referenced module is renamed.
            _modules[0].ModuleName = "web-renamed";
            (await Analyze(file, "k.json")).Fingerprint.Should().NotBe(current);
            _modules[0].ModuleName = "web";
            (await Analyze(file, "k.json")).Fingerprint.Should().Be(current);

            // A referenced module is deleted.
            _modules.RemoveAt(0);
            (await Analyze(file, "k.json")).Fingerprint.Should().NotBe(current);
        }
    }
}
