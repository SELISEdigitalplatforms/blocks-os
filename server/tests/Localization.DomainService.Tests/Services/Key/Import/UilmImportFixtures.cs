using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Services.Import;
using Newtonsoft.Json;

namespace Localization.DomainService.Tests.Services.Key.Import
{
    /// <summary>One key row of a generated import file.</summary>
    internal sealed record FixtureRow(string? ModuleId, string? Module, string? KeyName, IReadOnlyDictionary<string, string?> Values, bool? IsPartiallyTranslated = null);

    /// <summary>
    /// Builds the same rows as a JSON, CSV or XLSX import file (SPEC20 §5 fixtures), and the stored project the
    /// F10k files are compared with: 10,000 keys x 10 languages in 50 modules, 3,000 new, 3,000 changed, 4,000 unchanged.
    /// </summary>
    internal static class UilmImportFixtures
    {
        private static readonly System.Buffers.SearchValues<char> _csvSpecial = System.Buffers.SearchValues.Create(",\"\n\r");
        private static readonly string[] _systemColumns = { "ItemId", "ModuleId", "Module", "KeyName" };
        public static readonly string[] TenLanguages = { "en-US", "de-DE", "fr-FR", "it-IT", "es-ES", "nl-NL", "pt-PT", "pl-PL", "sv-SE", "da-DK" };

        public static byte[] Json(IEnumerable<FixtureRow> rows) => Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(rows.Select(r =>
        {
            var item = new Dictionary<string, object?>
            {
                ["_id"] = Guid.NewGuid().ToString(),
                ["ModuleId"] = r.ModuleId,
                ["Module"] = r.Module,
                ["KeyName"] = r.KeyName,
                ["Resources"] = r.Values.Select(v => new Dictionary<string, object?> { ["Culture"] = v.Key, ["Value"] = v.Value }).ToList(),
            };
            if (r.IsPartiallyTranslated.HasValue) item["IsPartiallyTranslated"] = r.IsPartiallyTranslated.Value;
            return item;
        })));

        private static string Csv(string? value)
        {
            value ??= string.Empty;
            return value.AsSpan().IndexOfAny(_csvSpecial) >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
        }

        public static byte[] CsvFile(IReadOnlyList<FixtureRow> rows, IReadOnlyList<string> cultures)
        {
            var text = new StringBuilder();
            text.Append("ItemId,ModuleId,Module,KeyName");
            foreach (var culture in cultures) text.Append(',').Append(culture);
            text.Append('\n');
            foreach (var row in rows)
            {
                text.Append(',').Append(Csv(row.ModuleId)).Append(',').Append(Csv(row.Module)).Append(',').Append(Csv(row.KeyName));
                foreach (var culture in cultures) text.Append(',').Append(Csv(row.Values.TryGetValue(culture, out var v) ? v : null));
                text.Append('\n');
            }
            return Encoding.UTF8.GetBytes(text.ToString());
        }

        public static byte[] Xlsx(IReadOnlyList<FixtureRow> rows, IReadOnlyList<string> cultures, Action<IXLWorksheet>? edit = null)
        {
            using var workbook = new XLWorkbook();
            var sheet = workbook.AddWorksheet("Keys");
            var headers = _systemColumns.Concat(cultures).ToList();
            for (var c = 0; c < headers.Count; c++) sheet.Cell(1, c + 1).Value = headers[c];
            for (var r = 0; r < rows.Count; r++)
            {
                var row = rows[r];
                sheet.Cell(r + 2, 2).Value = row.ModuleId ?? string.Empty;
                sheet.Cell(r + 2, 3).Value = row.Module ?? string.Empty;
                sheet.Cell(r + 2, 4).Value = row.KeyName ?? string.Empty;
                for (var c = 0; c < cultures.Count; c++)
                {
                    sheet.Cell(r + 2, 5 + c).Value = row.Values.TryGetValue(cultures[c], out var v) ? v ?? string.Empty : string.Empty;
                }
            }
            edit?.Invoke(sheet);
            using var stream = new MemoryStream();
            workbook.SaveAs(stream);
            return stream.ToArray();
        }

        /// <summary>Parses the bytes as the worker does: streamed, through the hashing stream and its size limit.</summary>
        public static ParsedImportFile Parse(byte[] bytes, string fileName, long maxBytes = UilmImportLimits.MaxFileBytes) =>
            // On the thread pool: no test synchronization context to post the parser's continuations to.
            Task.Run(() => ParseAsync(bytes, fileName, maxBytes)).GetAwaiter().GetResult();

        public static async Task<ParsedImportFile> ParseAsync(byte[] bytes, string fileName, long maxBytes = UilmImportLimits.MaxFileBytes)
        {
            using var hashing = new UilmImportHashingStream(new MemoryStream(bytes, writable: false), maxBytes);
            return await UilmImportStreamParser.ParseAsync(hashing, fileName).ConfigureAwait(false);
        }

        public static string ModuleId(int module) => "mod-" + module.ToString("D2", CultureInfo.InvariantCulture);

        public static string KeyName(int key) => "key." + key.ToString("D5", CultureInfo.InvariantCulture);

        private static Dictionary<string, string?> Values(int key, string suffix) =>
            TenLanguages.ToDictionary(l => l, l => (string?)$"{l} {key} {suffix}");

        /// <summary>
        /// The F10k fixture: keys 0..9,999 over 50 modules. Keys 0..2,999 are new, 3,000..5,999 change their de-DE
        /// value, 6,000..9,999 are unchanged. The project stores keys 3,000..9,999 plus 5,000 others.
        /// </summary>
        public static (List<FixtureRow> Rows, List<BlocksLanguageModule> Modules, List<BlocksLanguageKey> Keys) F10k()
        {
            var modules = Enumerable.Range(0, 50).Select(m => new BlocksLanguageModule { ItemId = ModuleId(m), ModuleName = "module-" + m }).ToList();
            var rows = new List<FixtureRow>(10_000);
            var keys = new List<BlocksLanguageKey>(12_000);
            for (var k = 0; k < 10_000; k++)
            {
                var module = k % 50;
                var values = Values(k, "v1");
                if (k >= 3_000 && k < 6_000) values["de-DE"] = $"de-DE {k} v2";
                rows.Add(new FixtureRow(ModuleId(module), "module-" + module, KeyName(k), values));
                if (k >= 3_000)
                {
                    keys.Add(StoredKey(ModuleId(module), KeyName(k), Values(k, "v1")));
                }
            }
            for (var k = 10_000; k < 15_000; k++)
            {
                keys.Add(StoredKey(ModuleId(k % 50), KeyName(k), Values(k, "v1")));
            }
            return (rows, modules, keys);
        }

        public static BlocksLanguageKey StoredKey(string moduleId, string keyName, IReadOnlyDictionary<string, string?> values, DateTime? lastUpdate = null) => new()
        {
            ItemId = Guid.NewGuid().ToString(),
            ModuleId = moduleId,
            KeyName = keyName,
            Resources = values.Select(v => new Resource { Culture = v.Key, Value = v.Value! }).ToArray(),
            LastUpdateDate = lastUpdate ?? new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc),
        };
    }

    /// <summary>A clock the review tests move by hand.</summary>
    internal sealed class ImportTestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => Now;

        public void Advance(TimeSpan by) => Now = Now.Add(by);
    }
}
