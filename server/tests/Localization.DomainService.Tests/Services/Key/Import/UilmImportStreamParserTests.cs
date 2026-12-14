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
