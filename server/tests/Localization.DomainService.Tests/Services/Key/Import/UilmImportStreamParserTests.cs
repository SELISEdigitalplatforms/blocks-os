using System.IO.Compression;
using System.Text;
using ClosedXML.Excel;
using FluentAssertions;
using Localization.DomainService.Services.Import;
using Localization.DomainService.Tests.Shared;
using Xunit;

namespace Localization.DomainService.Tests.Services.Key.Import
{
    /// <summary>
    /// #305 §6.8 (H11, C12): the streaming parser reads every fixture exactly as the parser before it did (same rows,
    /// same refusals and problems), stops at <c>MaxKeyRows + 1</c>, and deletes the XLSX temp file it spools to.
    /// </summary>
    public sealed class UilmImportStreamParserTests
    {
        private static readonly string[] _english = { "en-US" };
        private static readonly string[] _two = { "en-US", "c1" };
        private static readonly string[] _englishGerman = { "en-US", "de-DE" };

        public UilmImportStreamParserTests() => TestBlocksContext.Set("tenant-stream-parser");

        private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

        private static List<FixtureRow> Rows(int count, string[] cultures) => Enumerable.Range(0, count)
            .Select(i => new FixtureRow(i % 2 == 0 ? "m1" : null, "web", "key." + i, cultures.ToDictionary(c => c, c => (string?)$"{c} {i} \"quoted\", line\nbreak"))).ToList();

        private static byte[] Workbook(Action<IXLWorksheet> fill, Action<XLWorkbook>? more = null, bool evaluateFormulas = true)
        {
            using var workbook = new XLWorkbook();
            var sheet = workbook.AddWorksheet("Keys");
            fill(sheet);
            more?.Invoke(workbook);
            using var stream = new MemoryStream();
            // As a spreadsheet application saves it: every formula with its cached value.
            workbook.SaveAs(stream, new SaveOptions { EvaluateFormulasBeforeSaving = evaluateFormulas });
            return stream.ToArray();
        }

        private static void Header(IXLWorksheet sheet, params string[] cultures)
        {
            var headers = new[] { "ItemId", "ModuleId", "Module", "KeyName" }.Concat(cultures).ToArray();
            for (var c = 0; c < headers.Length; c++) sheet.Cell(1, c + 1).Value = headers[c];
        }

        public static TheoryData<string, string> Inputs()
        {
            var data = new TheoryData<string, string>();
            void Add(string name, byte[] bytes) => data.Add(name, Convert.ToBase64String(bytes));

            // JSON: shapes, values, flags and every refusal.
            Add("a.json", UilmImportFixtures.Json(Rows(30, _two)));
            Add("b.json", Utf8("[{\"_id\":\"x\",\"moduleid\":\"m1\",\"MODULE\":\"web\",\"keyName\":\"k\",\"Routes\":[\"/a\",\"/b\"],\"IsPartiallyTranslated\":\"true\"," +
                               "\"Resources\":[{\"Culture\":\"en-US\",\"Value\":\"A\",\"CharacterLength\":\"12\"},{\"Culture\":\"c1\",\"Value\":null},{\"culture\":\"c2\",\"value\":5}]}]"));
            Add("c.json", Utf8("[{\"Module\":\"web\",\"KeyName\":\"k\",\"Value\":1.5,\"Resources\":[{\"Culture\":\"en-US\",\"Value\":true}]},{\"Module\":\"web\",\"KeyName\":2}]"));
            Add("d.json", Utf8("﻿  [ ]  "));
            Add("e.json", Utf8("{ not json"));
            Add("f.json", Utf8("{\"KeyName\":\"a\"}"));
            Add("g.json", Utf8("[{\"Module\":\"m\",\"KeyName\":\"a\",\"Resources\":\"x\"}]"));
            Add("h.json", Utf8("[{\"Module\":\"m\",\"KeyName\":\"a\",\"Resources\":[1]}]"));
            Add("i.json", Utf8("[1, \"x\", null, {\"KeyName\":\"ok\"}]"));
            Add("j.json", Utf8("[" + string.Join(',', Enumerable.Repeat("1", 30)) + "]"));
            Add("k.json", Utf8("[{\"KeyName\":\"a\"}] trailing"));
            Add("l.json", Utf8("[{\"KeyName\":\"a\"}"));
            Add("m.json", Utf8(""));
            Add("n.json", Utf8("[{\"KeyName\":\"a\",\"IsPartiallyTranslated\":\"maybe\",\"Resources\":[{\"Culture\":\"\",\"Value\":\"x\"},{\"Value\":\"y\"}]}]"));
            Add("o.json", Utf8("[{\"KeyName\":\"a\",\"Resources\":[{\"Culture\":\"en-US\",\"Value\":{\"nested\":1}}]}]"));
            Add("p.json", Utf8("[" + new string('[', 70) + new string(']', 70) + "]"));

            // CSV: quoting, blanks, lengths, flags and refusals.
            Add("a.csv", UilmImportFixtures.CsvFile(Rows(30, _two), _two));
            Add("b.csv", Utf8("﻿ItemId,ModuleId,Module,KeyName,IsPartiallyTranslated,en-US,en-US_CharacterLengthc1\r\n" +
                              "1,m1,web,k1,TRUE,Save,10,Store\r\n,,,,,,,\r\n,m1,web,k2,nope,\"a,b\",x,\r\n,,web,k3,false,,,\"\"\"q\"\"\"\r\n"));
            Add("c.csv", Utf8("ItemId,ModuleId,Module,en-US\n1,m1,web,Save\n"));
            Add("d.csv", Utf8("ItemId,ModuleId,Module,KeyName,en-US\n"));
            Add("e.csv", Utf8(""));
            Add("f.csv", Utf8("ItemId,ModuleId,Module,KeyName,en-US\n,m1,web,\"unterminated,x\n"));
            Add("g.csv", Utf8("ItemId,ModuleId,Module,KeyName,en-US,en-US\n,m1,web,k,a,b\n"));
            Add("h.csv", Utf8("ItemId,ModuleId,Module,KeyName,en-US\n,m1,web,k,a,extra,fields\n,m1,web,short\n"));
            Add("i.csv", Utf8("KeyName,ItemId,Module,ModuleId,Routes,c1_CharacterLength\nk,,web,,/x,5\n"));

            // XLSX: cell types, styles, blanks, shared and inline strings, sheets, refusals.
            Add("a.xlsx", UilmImportFixtures.Xlsx(Rows(30, _two), _two));
            Add("b.xlsx", Workbook(s =>
            {
                Header(s, "en-US", "en-US_CharacterLength", "IsPartiallyTranslated");
                s.Cell(2, 2).Value = "m1"; s.Cell(2, 3).Value = "web"; s.Cell(2, 4).Value = "num"; s.Cell(2, 5).Value = 1234.5678; s.Cell(2, 6).Value = 7; s.Cell(2, 7).Value = true;
                s.Cell(3, 3).Value = "web"; s.Cell(3, 4).Value = "date"; s.Cell(3, 5).Value = new DateTime(2026, 12, 8, 10, 30, 0); s.Cell(3, 7).Value = false;
                s.Cell(4, 3).Value = "web"; s.Cell(4, 4).Value = "time"; s.Cell(4, 5).Value = TimeSpan.FromHours(30.5);
                s.Cell(11, 3).Value = "web"; s.Cell(11, 4).Value = "elapsed"; s.Cell(11, 5).Value = 1.25; s.Cell(11, 5).Style.NumberFormat.Format = "[h]:mm";
                s.Cell(5, 3).Value = "web"; s.Cell(5, 4).Value = "formula"; s.Cell(5, 5).FormulaA1 = "=\"a\"&\"b\"";
                s.Cell(6, 3).Value = "web"; s.Cell(6, 4).Value = "pct"; s.Cell(6, 5).Value = 0.25; s.Cell(6, 5).Style.NumberFormat.Format = "0%";
                s.Cell(7, 3).Value = "web"; s.Cell(7, 4).Value = "custom date"; s.Cell(7, 5).Value = 45000; s.Cell(7, 5).Style.NumberFormat.Format = "yyyy-mm-dd";
                s.Cell(8, 3).Value = "web"; s.Cell(8, 4).Value = "builtin date"; s.Cell(8, 5).Value = 45000; s.Cell(8, 5).Style.NumberFormat.NumberFormatId = 14;
                s.Cell(9, 3).Value = "web"; s.Cell(9, 4).Value = "error"; s.Cell(9, 5).FormulaA1 = "=1/0";
                s.Cell(10, 3).Value = "web"; s.Cell(10, 4).Value = "  spaced  "; s.Cell(10, 5).Value = "";
                s.Cell(12, 3).Value = "web"; s.Cell(12, 4).Value = "after blank row"; s.Cell(12, 5).Value = "x";
                s.Cell(13, 3).Value = "web"; s.Cell(13, 4).Value = "rich"; s.Cell(13, 5).CreateRichText().AddText("bold").SetBold().AddText(" plain");
                s.Cell(14, 4).Value = 42; s.Cell(14, 3).Value = "web";
                s.Cell(15, 3).Value = "web"; s.Cell(15, 4).Value = "big"; s.Cell(15, 5).Value = 1e21; s.Cell(15, 6).Value = -3.5;
                s.Cell(16, 3).Value = "web"; s.Cell(16, 4).Value = "same"; s.Cell(16, 5).Value = "web";
            }));
            Add("c.xlsx", Workbook(s => { s.Cell(1, 1).Value = "Id"; s.Cell(1, 4).Value = "Key"; s.Cell(2, 5).Value = "x"; }));
            Add("d.xlsx", Workbook(s => Header(s, "en-US")));
            Add("e.xlsx", Workbook(s => { Header(s, "en-US"); s.Cell(2, 4).Value = "k"; }, w => w.AddWorksheet("Second").Cell(1, 1).Value = "ignored"));
            Add("f.xlsx", Workbook(s => { s.Cell(3, 1).Value = "ItemId"; s.Cell(3, 2).Value = "ModuleId"; s.Cell(3, 3).Value = "Module"; s.Cell(3, 4).Value = "KeyName"; s.Cell(4, 4).Value = "k"; }));
            Add("g.xlsx", Workbook(s => { Header(s, "en-US"); s.Cell(1, 7).Value = "c1"; s.Cell(2, 4).Value = "gap"; s.Cell(2, 7).Value = "gap value"; s.Cell(2, 6).Value = "between"; }));
            Add("h.xlsx", Workbook(s => { Header(s); s.Cell(1, 5).Value = ""; s.Cell(1, 6).Value = "en-US"; s.Cell(1, 7).Value = "en-US"; s.Cell(2, 4).Value = "dup"; s.Cell(2, 6).Value = "a"; s.Cell(2, 7).Value = "b"; }));
            Add("i.xlsx", Utf8("not a workbook"));
            Add("j.xlsx", EmptyZip());
            Add("k.xlsx", Workbook(s => { Header(s, "en-US"); s.Cell(2, 4).Value = "k"; s.Cell(2, 5).Value = "v"; s.Cell(2, 5).Style.NumberFormat.Format = "@"; s.Cell(2, 6).Value = "outside"; }));
            return data;
        }

        private static byte[] EmptyZip()
        {
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                using var entry = zip.CreateEntry("readme.txt").Open();
                entry.Write(Utf8("x"));
            }
            return buffer.ToArray();
        }

        private static object Outcome(Func<ParsedImportFile> parse)
        {
            try
            {
                var parsed = parse();
                return new { parsed.Format, parsed.Rows };
            }
            catch (UilmImportException ex)
            {
                return new { ex.Code, ex.StatusCode, Problems = ex.Problems?.Select(p => new { p.Row, p.Message }).ToList() };
            }
        }

        [Theory]
        [MemberData(nameof(Inputs))]
        public void H11_the_streaming_parser_reads_every_fixture_as_the_parser_before_it(string fileName, string base64)
        {
            var bytes = Convert.FromBase64String(base64);

            var expected = Outcome(() => LegacyUilmImportParser.Parse(bytes, fileName));
            var actual = Outcome(() => UilmImportFixtures.Parse(bytes, fileName));

            actual.Should().BeEquivalentTo(expected, o => o.WithStrictOrdering().PreferringRuntimeMemberTypes(), fileName);
        }

        [Fact]
        public void A_formula_saved_without_its_value_is_read_as_empty_where_the_parser_before_calculated_it()
        {
            // The one known difference: ClosedXML calculated a formula that has no cached value; the streaming parser
            // reads values as saved. Spreadsheet applications always save the value; an empty cell keeps the stored value.
            var bytes = Workbook(s => { Header(s, "en-US"); s.Cell(2, 3).Value = "web"; s.Cell(2, 4).Value = "k"; s.Cell(2, 5).FormulaA1 = "=\"a\"&\"b\""; }, evaluateFormulas: false);

            LegacyUilmImportParser.Parse(bytes, "k.xlsx").Rows.Single().Resources.Single().Value.Should().Be("ab");
            UilmImportFixtures.Parse(bytes, "k.xlsx").Rows.Single().Resources.Single().Value.Should().BeNull();
        }

        [Fact]
        public void H11_the_F10k_fixture_parses_alike_in_every_format()
        {
            var (rows, _, _) = UilmImportFixtures.F10k();
            var languages = UilmImportFixtures.TenLanguages;
            foreach (var (bytes, name) in new[]
            {
                (UilmImportFixtures.Json(rows), "f.json"), (UilmImportFixtures.CsvFile(rows, languages), "f.csv"), (UilmImportFixtures.Xlsx(rows, languages), "f.xlsx"),
            })
            {
                UilmImportFixtures.Parse(bytes, name).Rows.Should().BeEquivalentTo(LegacyUilmImportParser.Parse(bytes, name).Rows, o => o.WithStrictOrdering(), name);
            }
        }

        /// <summary>A JSON body that would be endless: the parser must stop right after the item past the limit.</summary>
        private sealed class EndlessJson : Stream
        {
            private static readonly byte[] _item = Encoding.UTF8.GetBytes("{\"Module\":\"m\",\"KeyName\":\"k\"},");
            private long _position = -1;
            public long BytesRead { get; private set; }
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => BytesRead; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override int Read(byte[] buffer, int offset, int count)
            {
                for (var i = 0; i < count; i++)
                {
                    buffer[offset + i] = _position < 0 ? (byte)'[' : _item[_position % _item.Length];
                    _position++;
                }
                BytesRead += count;
                return count;
            }
        }

        [Fact]
        public async Task C12_json_stops_at_the_item_past_the_key_limit_without_reading_the_rest()
        {
            var endless = new EndlessJson();

            var parse = () => UilmImportStreamParser.ParseAsync(endless, "keys.json");

            (await parse.Should().ThrowAsync<UilmImportException>()).Which.Code.Should().Be("TOO_MANY_KEYS");
            endless.BytesRead.Should().BeLessThan((UilmImportLimits.MaxKeyRows + 2L) * 30 + 64 * 1024, "only the items up to the limit and one buffer are read");
        }

        private static string[] TempFiles() =>
            Directory.GetFiles(Path.GetTempPath(), UilmImportStreamParser.XlsxTempFilePrefix + "*");

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task C12_the_xlsx_temp_file_is_deleted_after_a_parse_or_a_refusal(bool refused)
        {
            var bytes = refused
                ? Workbook(s => { s.Cell(1, 1).Value = "Id"; s.Cell(2, 1).Value = "x"; })
                : UilmImportFixtures.Xlsx(Rows(5, _english), _english);
            var before = TempFiles();
            string[] during = Array.Empty<string>();
            var watching = new ObservingStream(bytes, () => during = TempFiles());

            var parse = () => UilmImportStreamParser.ParseAsync(watching, "keys.xlsx");

            if (refused)
            {
                await parse.Should().ThrowAsync<UilmImportException>();
            }
            else
            {
                (await parse()).Rows.Should().HaveCount(5);
            }
            during.Except(before).Should().ContainSingle("the workbook is spooled to one temp file");
            TempFiles().Except(before).Should().BeEmpty();
        }

        // ---------------------------------------------------------------- spec F1, F10, A6

        private static Task<ParsedImportFile> ParseWith(byte[] bytes, string fileName, params string[] projectCultures) =>
            UilmImportStreamParser.ParseAsync(new MemoryStream(bytes), fileName, projectCultures: projectCultures);

        private static string CsvHeader(IEnumerable<string> cultures, bool lengths = false) =>
            "ItemId,ModuleId,Module,KeyName" + string.Concat(cultures.Select(c => "," + c + (lengths ? "," + c + "_CharacterLength" : string.Empty)));

        private static IEnumerable<string> Cultures(int count, string prefix = "xx-") =>
            Enumerable.Range(0, count).Select(i => prefix + i.ToString(System.Globalization.CultureInfo.InvariantCulture));

        [Fact]
        public async Task F1_C1_a_csv_with_201_culture_columns_is_refused_at_the_header()
        {
            var bytes = Utf8(CsvHeader(Cultures(201)) + "\n,m1,web,k" + new string(',', 201) + "\n");

            var error = (await FluentActions.Awaiting(() => ParseWith(bytes, "a.csv", "en-US")).Should().ThrowAsync<UilmImportException>()).Which;

            error.Code.Should().Be("INVALID_FILE");
            error.Problems.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Row = (int?)0, Message = "The file has more than 200 language columns." });
        }

        [Fact]
        public async Task F1_C1_a_csv_with_200_cultures_and_their_length_columns_is_read()
        {
            var bytes = Utf8(CsvHeader(Cultures(200), lengths: true) + ",IsPartiallyTranslated\n,m1,web,k" + string.Concat(Enumerable.Repeat(",v,5", 200)) + ",true\n");

            var parsed = await UilmImportStreamParser.ParseAsync(new MemoryStream(bytes), "a.csv");

            parsed.Rows.Single().Resources.Should().HaveCount(200);
        }

        [Fact]
        public async Task F1_C1_a_csv_with_more_than_405_columns_is_refused_without_reading_a_row()
        {
            // 10,000 culture columns (S-COLS): refused from the header alone; the rows are never read.
            var header = Utf8(CsvHeader(Cultures(10_000)) + "\n");
            using var rows = new EndlessCsvRows();
            using var body = new ConcatStream(header, rows);
            var watch = System.Diagnostics.Stopwatch.StartNew();

            var error = (await FluentActions.Awaiting(() => UilmImportStreamParser.ParseAsync(body, "a.csv", projectCultures: _english))
                .Should().ThrowAsync<UilmImportException>()).Which;

            error.Code.Should().Be("INVALID_FILE");
            error.Problems.Single().Should().BeEquivalentTo(new { Row = (int?)0, Message = "The file has more than 405 columns." });
            rows.BytesRead.Should().BeLessThan(256 * 1024, "at most a read-ahead buffer of the rows");
            watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30));
        }

        [Fact]
        public async Task F1_C1_an_xlsx_with_201_culture_columns_is_refused_and_one_with_more_than_405_columns_too()
        {
            var cultures = Workbook(s =>
            {
                Header(s, Cultures(201).ToArray());
                s.Cell(2, 4).Value = "k";
            });
            var columns = Workbook(s =>
            {
                Header(s, Cultures(150).SelectMany(c => new[] { c, c + "_CharacterLength", c + "_other" }).ToArray());
                s.Cell(2, 4).Value = "k";
            });

            (await FluentActions.Awaiting(() => ParseWith(cultures, "a.xlsx")).Should().ThrowAsync<UilmImportException>())
                .Which.Problems.Single().Message.Should().Be("The file has more than 200 language columns.");
            (await FluentActions.Awaiting(() => ParseWith(columns, "a.xlsx")).Should().ThrowAsync<UilmImportException>())
                .Which.Problems.Single().Message.Should().Be("The file has more than 405 columns.");
        }

        [Fact]
        public async Task F1_C2_a_json_file_naming_a_201st_culture_is_refused_on_that_item()
        {
            var items = Enumerable.Range(0, 202).Select(i =>
                "{\"Module\":\"web\",\"KeyName\":\"k" + i + "\",\"Resources\":[{\"Culture\":\"xx-" + (i % 201) + "\",\"Value\":\"v\"},{\"Culture\":\"XX-0\",\"Value\":\"v\"}]}");
            var bytes = Utf8("[" + string.Join(',', items) + "]");

            var error = (await FluentActions.Awaiting(() => ParseWith(bytes, "a.json", "en-US")).Should().ThrowAsync<UilmImportException>()).Which;

            error.Code.Should().Be("INVALID_FILE");
            error.Problems.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Row = (int?)201, Message = "The file names more than 200 languages." },
                "XX-0 and xx-0 are one culture, so the 201st distinct one is on item 201");
        }

        [Fact]
        public async Task F1_H2_cultures_the_project_does_not_have_get_no_resource_and_are_listed_once()
        {
            var csv = Utf8(CsvHeader(_englishGerman.Concat(Cultures(150)), lengths: false) + "\n"
                + string.Join("\n", Enumerable.Range(0, 3).Select(i => ",m1,web,k" + i + ",E" + i + ",D" + i + new string(',', 150))) + "\n");
            var json = Utf8("[{\"Module\":\"web\",\"KeyName\":\"a\",\"Resources\":[{\"Culture\":\"EN-us\",\"Value\":\"A\"},{\"Culture\":\"xx-1\",\"Value\":\"X\"},{\"Culture\":\"\",\"Value\":\"blank\"}]},"
                + "{\"Module\":\"web\",\"KeyName\":\"b\",\"Resources\":[{\"Culture\":\"xx-1\",\"Value\":\"Y\"},{\"Culture\":\"xx-2\",\"Value\":\"Z\"}]}]");
            var xlsx = Workbook(s =>
            {
                Header(s, "en-US", "xx-1", "de-DE");
                s.Cell(2, 3).Value = "web"; s.Cell(2, 4).Value = "k"; s.Cell(2, 5).Value = "E"; s.Cell(2, 6).Value = "X"; s.Cell(2, 7).Value = "D";
            });

            var fromCsv = await ParseWith(csv, "a.csv", "en-US", "de-DE");
            var fromJson = await ParseWith(json, "a.json", "en-US", "de-DE");
            var fromXlsx = await ParseWith(xlsx, "a.xlsx", "en-US", "de-DE");

            fromCsv.Rows.Should().HaveCount(3).And.OnlyContain(r => r.Resources.Select(x => x.Culture).SequenceEqual(_englishGerman));
            fromCsv.SkippedCultures.Should().Equal(Cultures(150));
            fromJson.Rows.SelectMany(r => r.Resources).Select(r => r.Culture).Should().Equal("EN-us");
            fromJson.SkippedCultures.Should().Equal("xx-1", "xx-2");
            fromXlsx.Rows.Single().Resources.Select(r => (r.Culture, r.Value)).Should().Equal(("en-US", "E"), ("de-DE", "D"));
            fromXlsx.SkippedCultures.Should().Equal("xx-1");
        }

        [Fact]
        public async Task F1_H1_project_cultures_read_the_same_rows_as_without_them()
        {
            var rows = Rows(30, _two);
            foreach (var (bytes, name) in new[] { (UilmImportFixtures.Json(rows), "f.json"), (UilmImportFixtures.CsvFile(rows, _two), "f.csv"), (UilmImportFixtures.Xlsx(rows, _two), "f.xlsx") })
            {
                var all = await UilmImportStreamParser.ParseAsync(new MemoryStream(bytes), name);
                var project = await ParseWith(bytes, name, "EN-US", "c1", "de-DE");

                project.Rows.Should().BeEquivalentTo(all.Rows, o => o.WithStrictOrdering(), name);
                project.SkippedCultures.Should().BeEmpty();
                all.SkippedCultures.Should().BeEmpty("null project cultures keep every culture");
            }
        }

        [Fact]
        public async Task F1_H3_each_length_column_is_paired_case_insensitively_the_first_one_winning()
        {
            var bytes = Utf8("ItemId,ModuleId,Module,KeyName,en-US,EN-US_characterlength,en-US_CharacterLength,c1\n,m1,web,k,Save,7,9,x\n");

            var parsed = await ParseWith(bytes, "a.csv", "en-US", "c1");

            parsed.Rows.Single().Resources.Select(r => (r.Culture, r.CharacterLength)).Should().Equal(("en-US", (int?)7), ("c1", (int?)null));
        }

        [Fact]
        public async Task F10_H5_an_xlsx_counts_its_non_blank_rows_not_its_row_numbers()
        {
            // Keys far below the row limit's row number, with blank rows between them (S-XLSX-GAP, scaled down).
            var bytes = Workbook(s =>
            {
                Header(s, "en-US");
                for (var i = 0; i < 10; i++)
                {
                    s.Cell(60_000 + i, 3).Value = "web";
                    s.Cell(60_000 + i, 4).Value = "k" + i;
                }
            });

            var parsed = await ParseWith(bytes, "gap.xlsx", "en-US");

            parsed.Rows.Select(r => r.RowIndex).Should().Equal(Enumerable.Range(59_999, 10));
        }

        [Fact]
        public async Task F10_C3_an_xlsx_with_50001_non_blank_rows_is_refused_with_too_many_keys()
        {
            var bytes = Workbook(s =>
            {
                Header(s, "en-US");
                for (var i = 0; i <= UilmImportLimits.MaxKeyRows; i++)
                {
                    // A blank row after every key: the row numbers pass 100,000.
                    s.Cell(2 + (2 * i), 4).Value = "k" + i;
                }
            });

            (await FluentActions.Awaiting(() => ParseWith(bytes, "a.xlsx", "en-US")).Should().ThrowAsync<UilmImportException>())
                .Which.Code.Should().Be("TOO_MANY_KEYS");
        }

        [Fact]
        public async Task F1_an_xlsx_row_with_only_an_unknown_culture_value_is_still_a_row()
        {
            // Blankness is judged over every culture column, read or not, as before.
            var bytes = Workbook(s =>
            {
                Header(s, "en-US", "xx-1");
                s.Cell(2, 6).Value = "only unknown";
            });

            var parsed = await ParseWith(bytes, "a.xlsx", "en-US");

            parsed.Rows.Should().ContainSingle().Which.RowIndex.Should().Be(1);
        }

        [Theory]
        [InlineData("'=HYPERLINK(\"http://x\",\"y\")", "=HYPERLINK(\"http://x\",\"y\")")]
        [InlineData("'+1", "+1")]
        [InlineData("'-5", "-5")]
        [InlineData("'@SUM(A1)", "@SUM(A1)")]
        [InlineData("'\tx", "\tx")]
        [InlineData("''=x", "''=x")]
        [InlineData("'plain", "'plain")]
        [InlineData("'", "'")]
        [InlineData("=1+1", "=1+1")]
        public void A6_H13_the_csv_import_removes_one_apostrophe_before_an_injection_character(string field, string expected) =>
            UilmImportStreamParser.UnescapeInjection(field).Should().Be(expected);

        [Fact]
        public async Task A6_H13_every_csv_column_is_read_without_the_export_s_apostrophe()
        {
            var bytes = Utf8("ItemId,ModuleId,Module,KeyName,en-US,de-DE,de-DE_CharacterLength\n'-id,'-m1,'=web,'+key,\"'=HYPERLINK(\"\"http://x\"\",\"\"y\"\")\",'-text,'-5\n");

            var row = (await ParseWith(bytes, "a.csv", "en-US", "de-DE")).Rows.Single();

            row.Should().BeEquivalentTo(new { ItemId = "-id", ModuleId = "-m1", ModuleName = "=web", KeyName = "+key" });
            row.Resources.Select(r => (r.Culture, r.Value, r.CharacterLength)).Should().Equal(
                ("en-US", "=HYPERLINK(\"http://x\",\"y\")", (int?)null), ("de-DE", "-text", (int?)-5));
        }

        [Fact]
        public async Task C15_a_cancelled_parse_still_stops_at_the_next_row()
        {
            var bytes = Utf8(CsvHeader(_english) + "\n" + string.Join("\n", Enumerable.Range(0, 100).Select(i => ",m1,web,k" + i + ",v")) + "\n");
            using var cancelled = new CancellationTokenSource();
            await cancelled.CancelAsync();

            await FluentActions.Awaiting(() => UilmImportStreamParser.ParseAsync(new MemoryStream(bytes), "a.csv", cancelled.Token, projectCultures: _english))
                .Should().ThrowAsync<OperationCanceledException>();
        }

        /// <summary>Endless CSV data rows, counting what was read.</summary>
        private sealed class EndlessCsvRows : Stream
        {
            private static readonly byte[] _row = Encoding.UTF8.GetBytes(",m1,web,k,v\n");
            private long _position;
            public long BytesRead { get; private set; }
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => BytesRead; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override int Read(byte[] buffer, int offset, int count)
            {
                for (var i = 0; i < count; i++)
                {
                    buffer[offset + i] = _row[_position++ % _row.Length];
                }
                BytesRead += count;
                return count;
            }
        }

        /// <summary>The bytes of <c>head</c>, then the stream <c>tail</c>.</summary>
        private sealed class ConcatStream(byte[] head, Stream tail) : Stream
        {
            private int _offset;
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (_offset < head.Length)
                {
                    var n = Math.Min(count, head.Length - _offset);
                    Array.Copy(head, _offset, buffer, offset, n);
                    _offset += n;
                    return n;
                }
                return tail.Read(buffer, offset, count);
            }
        }

        /// <summary>Calls back once the body has been read to its end (the temp file then exists).</summary>
        private sealed class ObservingStream : MemoryStream
        {
            private readonly Action _atEnd;
            private bool _seen;
            public ObservingStream(byte[] bytes, Action atEnd) : base(bytes, writable: false) => _atEnd = atEnd;
            public override bool CanSeek => false;

            public override int Read(byte[] buffer, int offset, int count) => Observe(base.Read(buffer, offset, count));

            public override int Read(Span<byte> buffer) => Observe(base.Read(buffer));

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
                Observe(await base.ReadAsync(buffer, cancellationToken).ConfigureAwait(false));

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
                ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

            private int Observe(int read)
            {
                if (read == 0 && !_seen)
                {
                    _seen = true;
                    _atEnd();
                }
                return read;
            }
        }
    }
}
