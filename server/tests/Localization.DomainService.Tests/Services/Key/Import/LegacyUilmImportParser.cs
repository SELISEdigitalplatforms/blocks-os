using System.Globalization;
using System.IO.Compression;
using System.Text;
using ClosedXML.Excel;
using CsvHelper;
using CsvHelper.Configuration;
using Localization.DomainService.Services.Import;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using static Localization.DomainService.Services.Import.UilmImportAnalyzer;

namespace Localization.DomainService.Tests.Services.Key.Import
{
    /// <summary>
    /// The parser before #305 (dev 2b8f2e98, <c>UilmImportAnalyzer.Parse</c>), kept verbatim as the oracle the streaming
    /// parser must equal (spec #305 §6.8, H11): same rows, same refusals, same problems. Test code only.
    /// </summary>
    internal static class LegacyUilmImportParser
    {
        private static readonly string[] _requiredColumns = { ItemIdColumn, ModuleIdColumn, ModuleColumn, KeyNameColumn };
        private static readonly HashSet<string> _systemColumns = new(StringComparer.Ordinal)
        {
            ItemIdColumn, ModuleIdColumn, ModuleColumn, KeyNameColumn, IsPartiallyTranslatedColumn
        };

        /// <summary>
        /// Parses the file. Throws <see cref="UilmImportException"/> with <c>UNSUPPORTED_FILE_TYPE</c>, <c>FILE_TOO_LARGE</c>,
        /// <c>INVALID_FILE</c>, <c>MISSING_COLUMNS</c>, <c>EMPTY_FILE</c> or <c>TOO_MANY_KEYS</c>.
        /// </summary>
        public static ParsedImportFile Parse(byte[] bytes, string? fileName)
        {
            var format = FormatOf(fileName)
                ?? throw new UilmImportException(UilmImportErrorCodes.UnsupportedFileType, 400);
            if (bytes.LongLength > UilmImportLimits.MaxFileBytes)
            {
                throw new UilmImportException(UilmImportErrorCodes.FileTooLarge, 413);
            }

            var rows = format switch
            {
                FormatJson => ParseJson(bytes),
                FormatCsv => ParseCsv(bytes),
                _ => ParseXlsx(bytes),
            };

            if (rows.Count == 0)
            {
                throw new UilmImportException(UilmImportErrorCodes.EmptyFile, 400);
            }

            return new ParsedImportFile { Format = format, Rows = rows };
        }

        private static UilmImportException Invalid(string code, List<UilmImportProblem> problems) =>
            new(code, 400, problems.Take(UilmImportLimits.MaxProblems).ToList());

        private static UilmImportException Invalid(int? row, string message) =>
            Invalid(UilmImportErrorCodes.InvalidFile, new List<UilmImportProblem> { new() { Row = row, Message = message } });

        private static UilmImportException TooManyKeys() => new(UilmImportErrorCodes.TooManyKeys, 400);

        private static List<ParsedImportRow> ParseJson(byte[] bytes)
        {
            var array = ReadJsonArray(bytes);
            var problems = new List<UilmImportProblem>();
            var rows = new List<ParsedImportRow>(array.Count);
            for (var i = 0; i < array.Count; i++)
            {
                var rowIndex = i + 1;
                if (array[i] is not JObject item)
                {
                    problems.Add(new UilmImportProblem { Row = rowIndex, Message = "The key is not a JSON object." });
                    continue;
                }

                rows.Add(new ParsedImportRow
                {
                    RowIndex = rowIndex,
                    ItemId = Text(Property(item, "_id")),
                    ModuleId = Text(Property(item, ModuleIdColumn)),
                    ModuleName = Text(Property(item, ModuleColumn)),
                    KeyName = Text(Property(item, KeyNameColumn)),
                    Routes = Property(item, "Routes") is JArray routes
                        ? routes.Select(Text).Where(r => r is not null).Select(r => r!).ToList()
                        : null,
                    IsPartiallyTranslated = Boolean(Property(item, IsPartiallyTranslatedColumn)),
                    Resources = ParseJsonResources(item, rowIndex, problems),
                });
            }

            if (problems.Count > 0)
            {
                throw Invalid(UilmImportErrorCodes.InvalidFile, problems);
            }

            return rows;
        }

        /// <summary>Reads the file as one JSON array of at most <see cref="UilmImportLimits.MaxKeyRows"/> items.</summary>
        private static JArray ReadJsonArray(byte[] bytes)
        {
            JToken root;
            try
            {
                using var reader = new JsonTextReader(new StreamReader(new MemoryStream(bytes), Encoding.UTF8))
                {
                    DateParseHandling = DateParseHandling.None,
                    MaxDepth = 64,
                };
                root = JToken.ReadFrom(reader);
                // Anything but whitespace after the root makes the file invalid.
                if (reader.Read())
                {
                    throw Invalid(null, "The file has content after the JSON array.");
                }
            }
            catch (JsonReaderException ex)
            {
                throw Invalid(null, string.Create(CultureInfo.InvariantCulture, $"The file is not valid JSON (line {ex.LineNumber}, position {ex.LinePosition})."));
            }

            if (root is not JArray array)
            {
                throw Invalid(null, "The file must contain a JSON array of keys.");
            }

            if (array.Count > UilmImportLimits.MaxKeyRows)
            {
                throw TooManyKeys();
            }

            return array;
        }

        /// <summary>The Resources of one JSON key; a malformed value adds a problem for the row.</summary>
        private static List<ParsedImportResource> ParseJsonResources(JObject item, int rowIndex, List<UilmImportProblem> problems)
        {
            var resources = new List<ParsedImportResource>();
            var resourcesToken = Property(item, "Resources");
            if (resourcesToken is null || resourcesToken.Type == JTokenType.Null)
            {
                return resources;
            }

            if (resourcesToken is not JArray resourceArray)
            {
                problems.Add(new UilmImportProblem { Row = rowIndex, Message = "Resources must be an array of objects." });
                return resources;
            }

            foreach (var resourceToken in resourceArray)
            {
                if (resourceToken is not JObject resource)
                {
                    problems.Add(new UilmImportProblem { Row = rowIndex, Message = "Resources must be an array of objects." });
                    break;
                }

                resources.Add(new ParsedImportResource
                {
                    Culture = Text(Property(resource, "Culture"))?.Trim() ?? string.Empty,
                    Value = Text(Property(resource, "Value")),
                    CharacterLength = Integer(Property(resource, "CharacterLength")),
                });
            }

            return resources;
        }

        private static JToken? Property(JObject item, string name) => item.GetValue(name, StringComparison.OrdinalIgnoreCase);

        private static string? Text(JToken? token) => token switch
        {
            null => null,
            JValue { Value: null } => null,
            JValue value => Convert.ToString(value.Value, CultureInfo.InvariantCulture),
            _ => token.ToString(Formatting.None),
        };

        private static int? Integer(JToken? token) => token switch
        {
            JValue { Type: JTokenType.Integer } value => value.Value<long>() is var l && l >= int.MinValue && l <= int.MaxValue ? (int)l : null,
            JValue { Type: JTokenType.String } value when int.TryParse(value.Value<string>(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null,
        };

        private static bool? Boolean(JToken? token) => token switch
        {
            JValue { Type: JTokenType.Boolean } value => value.Value<bool>(),
            JValue { Type: JTokenType.String } value => ParseBoolean(value.Value<string>()),
            _ => null,
        };

        private static bool? ParseBoolean(string? text) => bool.TryParse(text?.Trim(), out var value) ? value : null;

        private static List<ParsedImportRow> ParseCsv(byte[] bytes)
        {
            var config = new CsvConfiguration(CultureInfo.InvariantCulture)
            {
                Delimiter = ",",
                HasHeaderRecord = true,
                // "fr-FR " and " fr-FR" match the culture fr-FR.
                PrepareHeaderForMatch = args => args.Header.Trim(),
                MissingFieldFound = null,
                BadDataFound = null,
            };

            using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            using var csv = new CsvReader(reader, config);
            var rows = new List<ParsedImportRow>();
            try
            {
                if (!csv.Read())
                {
                    throw new UilmImportException(UilmImportErrorCodes.EmptyFile, 400);
                }
                csv.ReadHeader();

                // The parsed header has its quotes removed; names are matched by name, not by position.
                var headers = (csv.HeaderRecord ?? Array.Empty<string>())
                    .Select(h => h?.Trim())
                    .Where(h => !string.IsNullOrEmpty(h))
                    .Select(h => h!)
                    .ToList();

                RequireColumns(headers);

                var hasPartialFlag = headers.Contains(IsPartiallyTranslatedColumn, StringComparer.Ordinal);
                var cultures = CultureColumns(headers);

                var rowIndex = 0;
                while (csv.Read())
                {
                    rowIndex++;
                    if (rowIndex > UilmImportLimits.MaxKeyRows)
                    {
                        throw TooManyKeys();
                    }

                    var resources = new List<ParsedImportResource>(cultures.Count);
                    foreach (var (culture, lengthColumn) in cultures)
                    {
                        resources.Add(new ParsedImportResource
                        {
                            Culture = culture,
                            Value = csv.GetField(culture),
                            CharacterLength = lengthColumn is not null && int.TryParse(csv.GetField(lengthColumn), NumberStyles.Integer, CultureInfo.InvariantCulture, out var length) ? length : null,
                        });
                    }

                    rows.Add(new ParsedImportRow
                    {
                        RowIndex = rowIndex,
                        ItemId = csv.GetField(ItemIdColumn),
                        ModuleId = csv.GetField(ModuleIdColumn),
                        ModuleName = csv.GetField(ModuleColumn),
                        KeyName = csv.GetField(KeyNameColumn),
                        IsPartiallyTranslated = hasPartialFlag ? ParseBoolean(csv.GetField(IsPartiallyTranslatedColumn)) : null,
                        Resources = resources,
                    });
                }
            }
            catch (CsvHelperException ex)
            {
                var row = ex.Context?.Parser?.Row;
                throw Invalid(row is > 0 ? row - 1 : null, "The file is not a valid CSV file.");
            }

            return rows;
        }

        private static void RequireColumns(ICollection<string> headers)
        {
            var missing = _requiredColumns.Where(c => !headers.Contains(c, StringComparer.Ordinal)).ToList();
            if (missing.Count > 0)
            {
                throw Invalid(UilmImportErrorCodes.MissingColumns, missing.Select(c => new UilmImportProblem { Row = 0, Message = c }).ToList());
            }
        }

        /// <summary>Each culture column, with its <c>&lt;culture&gt;_CharacterLength</c> column when there is one.</summary>
        private static List<(string Culture, string? LengthColumn)> CultureColumns(IReadOnlyCollection<string> headers)
        {
            var cultures = new List<(string, string?)>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var header in headers)
            {
                if (_systemColumns.Contains(header) || header.EndsWith(CharacterLengthSuffix, StringComparison.OrdinalIgnoreCase) || !seen.Add(header))
                {
                    continue;
                }

                cultures.Add((header, headers.FirstOrDefault(h => h.Equals(header + CharacterLengthSuffix, StringComparison.OrdinalIgnoreCase))));
            }

            return cultures;
        }

        private static List<ParsedImportRow> ParseXlsx(byte[] bytes)
        {
            GuardDecompressedSize(bytes);

            XLWorkbook workbook;
            try
            {
                workbook = new XLWorkbook(new MemoryStream(bytes));
            }
#pragma warning disable CA1031 // ClosedXML throws many types for a damaged workbook; each one means the file is invalid.
            catch (Exception)
#pragma warning restore CA1031
            {
                throw Invalid(null, "The file is not a valid XLSX workbook.");
            }

            using (workbook)
            {
                var worksheet = workbook.Worksheets.FirstOrDefault()
                    ?? throw new UilmImportException(UilmImportErrorCodes.EmptyFile, 400);

                var columns = HeaderColumns(worksheet);
                if (columns.Count == 0)
                {
                    throw new UilmImportException(UilmImportErrorCodes.EmptyFile, 400);
                }

                RequireColumns(columns.Keys);

                // Rows are counted from the used range before any cell is read.
                var lastRow = worksheet.LastRowUsed()?.RowNumber() ?? 1;
                if (lastRow - 1 > UilmImportLimits.MaxKeyRows)
                {
                    throw TooManyKeys();
                }

                var cultures = CultureColumns(columns.Keys.ToList());
                columns.TryGetValue(IsPartiallyTranslatedColumn, out var partialColumn);

                var rows = new List<ParsedImportRow>();
                for (var r = 2; r <= lastRow; r++)
                {
                    string? Read(string column) => CellText(worksheet.Cell(r, columns[column]));

                    var resources = cultures.Select(c => new ParsedImportResource
                    {
                        Culture = c.Culture,
                        Value = Read(c.Culture),
                        CharacterLength = c.LengthColumn is not null && int.TryParse(Read(c.LengthColumn), NumberStyles.Integer, CultureInfo.InvariantCulture, out var length) ? length : null,
                    }).ToList();

                    var row = new ParsedImportRow
                    {
                        // The header is row 0.
                        RowIndex = r - 1,
                        ItemId = Read(ItemIdColumn),
                        ModuleId = Read(ModuleIdColumn),
                        ModuleName = Read(ModuleColumn),
                        KeyName = Read(KeyNameColumn),
                        IsPartiallyTranslated = partialColumn > 0 ? ParseBoolean(CellText(worksheet.Cell(r, partialColumn))) : null,
                        Resources = resources,
                    };

                    // An empty line between rows is not a key.
                    if (!IsBlankRow(row))
                    {
                        rows.Add(row);
                    }
                }

                return rows;
            }
        }

        /// <summary>Header text to column number for the first row; the first column of a name wins.</summary>
        private static Dictionary<string, int> HeaderColumns(IXLWorksheet worksheet)
        {
            var columns = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var cell in worksheet.Row(1).CellsUsed())
            {
                var header = CellText(cell)?.Trim();
                if (!string.IsNullOrEmpty(header))
                {
                    columns.TryAdd(header, cell.Address.ColumnNumber);
                }
            }

            return columns;
        }

        private static bool IsBlankRow(ParsedImportRow row) =>
            string.IsNullOrEmpty(row.ItemId) && string.IsNullOrEmpty(row.ModuleId) && string.IsNullOrEmpty(row.ModuleName)
            && string.IsNullOrEmpty(row.KeyName) && row.Resources.TrueForAll(x => string.IsNullOrEmpty(x.Value));

        private static string? CellText(IXLCell cell)
        {
            var value = cell.Value;
            if (value.IsBlank) return null;
            if (value.IsBoolean) return value.GetBoolean() ? "true" : "false";
            return value.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>Refuses an XLSX whose parts expand beyond the limit, before ClosedXML loads it.</summary>
        private static void GuardDecompressedSize(byte[] bytes)
        {
            try
            {
                using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
                long total = 0;
                foreach (var entry in zip.Entries)
                {
                    total += entry.Length;
                    if (total > UilmImportLimits.MaxXlsxUncompressedBytes)
                    {
                        throw Invalid(null, UilmImportStreamParser.WorkbookTooLargeMessage); // the one intended change: the text follows the constant
                    }
                }
            }
            catch (InvalidDataException)
            {
                throw Invalid(null, "The file is not a valid XLSX workbook.");
            }
        }
    }
}
