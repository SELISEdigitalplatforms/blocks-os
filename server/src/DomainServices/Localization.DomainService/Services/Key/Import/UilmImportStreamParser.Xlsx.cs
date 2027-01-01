using System.Globalization;
using System.IO.Compression;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace Localization.DomainService.Services.Import
{
    internal static partial class UilmImportStreamParser
    {
        /// <summary>The prefix of the temporary file an XLSX is spooled to (the zip needs seeking).</summary>
        internal const string XlsxTempFilePrefix = "blocks-uilm-import-";

        private const string _invalidWorkbook = "The file is not a valid XLSX workbook.";

        /// <summary>The refusal text of an XLSX that expands beyond <see cref="UilmImportLimits.MaxXlsxUncompressedBytes"/>.</summary>
        internal static string WorkbookTooLargeMessage { get; } = string.Create(
            CultureInfo.InvariantCulture, $"The workbook expands to more than {UilmImportLimits.MaxXlsxUncompressedBytes / (1024 * 1024)} MB.");

        /// <summary>
        /// Spools the stream to one temporary file (deleted when closed), refuses a workbook that expands beyond the limit
        /// before reading any cell, then reads the first worksheet forward only with the shared strings loaded once.
        /// </summary>
        private static async Task<List<ParsedImportRow>> ParseXlsxAsync(Stream stream, CultureFilter cultures, CancellationToken cancellationToken)
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.ReadWrite,
                Share = FileShare.None,
                BufferSize = 81920,
                Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose,
            };
            // Import files can be private: readable by this process's user only.
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            var path = Path.Combine(Path.GetTempPath(), $"{XlsxTempFilePrefix}{Guid.NewGuid():N}.xlsx");
            var file = new FileStream(path, options);
            await using (file.ConfigureAwait(false))
            {
                await stream.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
                file.Position = 0;
                GuardDecompressedSize(file);
                file.Position = 0;
                return ReadWorkbook(file, cultures, cancellationToken);
            }
        }

        /// <summary>Refuses an XLSX whose parts expand beyond the limit, before any part is read.</summary>
        private static void GuardDecompressedSize(Stream file)
        {
            try
            {
                using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
                long total = 0;
                foreach (var entry in zip.Entries)
                {
                    total += entry.Length;
                    if (total > UilmImportLimits.MaxXlsxUncompressedBytes)
                    {
                        throw Invalid(null, WorkbookTooLargeMessage);
                    }
                }
            }
            catch (InvalidDataException)
            {
                throw Invalid(null, _invalidWorkbook);
            }
        }

        private static List<ParsedImportRow> ReadWorkbook(Stream file, CultureFilter cultures, CancellationToken cancellationToken)
        {
            SpreadsheetDocument document;
            try
            {
                document = SpreadsheetDocument.Open(file, false);
            }
#pragma warning disable CA1031 // the package throws many types for a damaged workbook; each one means the file is invalid.
            catch (Exception)
#pragma warning restore CA1031
            {
                throw Invalid(null, _invalidWorkbook);
            }

            using (document)
            {
                try
                {
                    var workbookPart = document.WorkbookPart ?? throw Invalid(null, _invalidWorkbook);
                    var worksheetPart = FirstWorksheet(workbookPart)
                        ?? throw new UilmImportException(UilmImportErrorCodes.EmptyFile, 400);
                    var sheet = new XlsxSheet(SharedStrings(workbookPart), DateStyles(workbookPart), cultures);
                    return sheet.Read(worksheetPart, cancellationToken);
                }
                catch (Exception ex) when (ex is not (UilmImportException or OperationCanceledException))
                {
                    // As before: whatever a malformed package throws while it is read is an invalid workbook.
                    throw Invalid(null, _invalidWorkbook);
                }
            }
        }

        /// <summary>The first worksheet in the workbook's order (chart sheets are skipped, as before).</summary>
        private static WorksheetPart? FirstWorksheet(WorkbookPart workbookPart)
        {
            var sheets = workbookPart.Workbook?.Sheets?.Elements<Sheet>() ?? Enumerable.Empty<Sheet>();
            foreach (var sheet in sheets)
            {
                if (sheet.Id?.Value is { } id && workbookPart.TryGetPartById(id, out var part) && part is WorksheetPart worksheet)
                {
                    return worksheet;
                }
            }
            return null;
        }

        /// <summary>The shared strings, read forward only once: rich text runs joined, phonetic runs left out.</summary>
        private static List<string> SharedStrings(WorkbookPart workbookPart)
        {
            var strings = new List<string>();
            var part = workbookPart.SharedStringTablePart;
            if (part is null)
            {
                return strings;
            }

            using var reader = OpenXmlReader.Create(part);
            while (reader.Read())
            {
                if (reader.ElementType == typeof(SharedStringItem) && reader.IsStartElement)
                {
                    strings.Add(ItemText((SharedStringItem)reader.LoadCurrentElement()!));
                }
            }
            return strings;
        }

        /// <summary>The text of a shared string or inline string: its text, or its runs' texts joined.</summary>
        private static string ItemText(OpenXmlCompositeElement item)
        {
            var text = new System.Text.StringBuilder();
            foreach (var child in item.ChildElements)
            {
                switch (child)
                {
                    case Text t:
                        text.Append(t.Text);
                        break;
                    case Run run when run.Text is not null:
                        text.Append(run.Text.Text);
                        break;
                }
            }
            return text.ToString();
        }

        /// <summary>
        /// Per cell style index, how its number format shows a number: a date (built-in formats 14–22, 45 and 47, and
        /// custom formats with date or time parts, elapsed ones included), a duration (built-in 46 only, as ClosedXML read it), or a number.
        /// </summary>
        private static List<byte> DateStyles(WorkbookPart workbookPart)
        {
            var dates = new List<byte>();
            var stylesheet = workbookPart.WorkbookStylesPart?.Stylesheet;
            if (stylesheet?.CellFormats is null)
            {
                return dates;
            }

            var custom = CustomFormats(stylesheet);
            foreach (var cellFormat in stylesheet.CellFormats.Elements<CellFormat>())
            {
                dates.Add(StyleOf(cellFormat.NumberFormatId?.Value ?? 0, custom));
            }
            return dates;
        }

        /// <summary>The custom number format codes of the stylesheet by their format id.</summary>
        private static Dictionary<uint, string> CustomFormats(Stylesheet stylesheet)
        {
            var custom = new Dictionary<uint, string>();
            foreach (var format in stylesheet.NumberingFormats?.Elements<NumberingFormat>() ?? Enumerable.Empty<NumberingFormat>())
            {
                if (format.NumberFormatId?.Value is { } id)
                {
                    custom[id] = format.FormatCode?.Value ?? string.Empty;
                }
            }
            return custom;
        }

        /// <summary>How a number format shows a number: a custom format by its code, a built-in one by its id.</summary>
        private static byte StyleOf(uint id, Dictionary<uint, string> custom)
        {
            if (custom.TryGetValue(id, out var code))
            {
                return IsDateFormatCode(code) ? StyleDate : StyleNumber;
            }
            if (id == 46)
            {
                return StyleElapsed;
            }
            return id is (>= 14 and <= 22) or 45 or 47 ? StyleDate : StyleNumber;
        }

        private const byte StyleNumber = 0;
        private const byte StyleDate = 1;
        private const byte StyleElapsed = 2;

        /// <summary>A format code with a date or time part (y, m, d, h, s) outside quotes, brackets and escapes.</summary>
        internal static bool IsDateFormatCode(string code)
        {
            var inQuotes = false;
            var inBrackets = false;
            var i = 0;
            while (i < code.Length)
            {
                var c = code[i];
                i++;
                if (c == '"')
                    inQuotes = !inQuotes;
                else if (!inQuotes && IsDatePartOutsideQuotes(c, ref i, ref inBrackets))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// One character outside quotes: an escape character takes the next character with it, brackets hide what
        /// they enclose, and y, m, d, h or s outside brackets is a date or time part.
        /// </summary>
        private static bool IsDatePartOutsideQuotes(char c, ref int i, ref bool inBrackets)
        {
            switch (c)
            {
                case '\\' or '_' or '*':
                    i++;
                    return false;
                case '[':
                    inBrackets = true;
                    return false;
                case ']':
                    inBrackets = false;
                    return false;
                default:
                    return !inBrackets && "ymdhsYMDHS".Contains(c, StringComparison.Ordinal);
            }
        }

        /// <summary>Reads the rows of one worksheet forward only.</summary>
        private sealed class XlsxSheet
        {
            private readonly List<string> _sharedStrings;
            private readonly List<byte> _dateStyles;
            private readonly CultureFilter _cultures;

            public XlsxSheet(List<string> sharedStrings, List<byte> dateStyles, CultureFilter cultures)
            {
                _sharedStrings = sharedStrings;
                _dateStyles = dateStyles;
                _cultures = cultures;
            }

            public List<ParsedImportRow> Read(WorksheetPart worksheetPart, CancellationToken cancellationToken)
            {
                SheetHeader? header = null;
                var rows = new List<ParsedImportRow>();
                var expectedRow = 0;
                // The key limit counts the data rows that are not blank, whatever their row numbers (F10).
                var dataRows = 0;

                using var reader = OpenXmlReader.Create(worksheetPart);
                while (reader.Read())
                {
                    if (reader.ElementType != typeof(Row) || !reader.IsStartElement)
                    {
                        continue;
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    var row = (Row)reader.LoadCurrentElement()!;
                    var rowNumber = (int)(row.RowIndex?.Value ?? (uint)(expectedRow + 1));
                    expectedRow = rowNumber;
                    // Only the header's columns of a data row are kept; the header row keeps every cell.
                    var cells = Cells(row, header?.ColumnNumbers);

                    if (header is null)
                    {
                        // Only row 1 can be the header: any other first row throws EMPTY_FILE here.
                        header = ReadHeader(rowNumber, cells, _cultures);
                        continue;
                    }

                    AddDataRow(rows, rowNumber, cells, header, ref dataRows);
                }

                if (header is null)
                {
                    throw new UilmImportException(UilmImportErrorCodes.EmptyFile, 400);
                }

                return rows;
            }

            /// <summary>
            /// The columns of the sheet, its culture columns (those read, and all of them), its partially-translated column
            /// (0 without one) and the column numbers a data row keeps.
            /// </summary>
            private sealed record SheetHeader(
                Dictionary<string, int> Columns, List<(string Culture, string? LengthColumn)> Cultures, List<string> AllCultures, int PartialColumn,
                HashSet<int> ColumnNumbers);

            /// <summary>The header of the sheet from its first stored row.</summary>
            private static SheetHeader ReadHeader(int rowNumber, Dictionary<int, string?> cells, CultureFilter filter)
            {
                // The header is row 1; a sheet whose first stored row is later has no header.
                var columns = rowNumber == 1 ? HeaderColumns(cells) : new Dictionary<string, int>(StringComparer.Ordinal);
                if (columns.Count == 0)
                {
                    throw new UilmImportException(UilmImportErrorCodes.EmptyFile, 400);
                }

                GuardHeaderSize(columns.Count);
                RequireColumns(columns.Keys);
                var cultures = CultureColumns(columns.Keys.ToList(), filter);
                columns.TryGetValue(UilmImportAnalyzer.IsPartiallyTranslatedColumn, out var partialColumn);
                return new SheetHeader(columns, cultures.Kept, cultures.All, partialColumn, columns.Values.ToHashSet());
            }

            /// <summary>
            /// Adds one data row unless it is blank; refuses the sheet at the non-blank data row past the key limit. A row
            /// is blank when its system and culture cells are all empty, whether or not its cultures are read.
            /// </summary>
            private static void AddDataRow(List<ParsedImportRow> rows, int rowNumber, Dictionary<int, string?> cells, SheetHeader header, ref int dataRows)
            {
                // An empty line between rows is not a key.
                if (IsBlankRow(cells, header))
                {
                    return;
                }

                dataRows++;
                if (dataRows > UilmImportLimits.MaxKeyRows)
                {
                    throw TooManyKeys();
                }

                rows.Add(DataRow(rowNumber, cells, header.Columns, header.Cultures, header.PartialColumn));
            }

            private static bool IsBlankRow(Dictionary<int, string?> cells, SheetHeader header)
            {
                bool Empty(string column) => string.IsNullOrEmpty(cells.GetValueOrDefault(header.Columns[column]));

                return Empty(UilmImportAnalyzer.ItemIdColumn) && Empty(UilmImportAnalyzer.ModuleIdColumn) && Empty(UilmImportAnalyzer.ModuleColumn)
                    && Empty(UilmImportAnalyzer.KeyNameColumn) && header.AllCultures.TrueForAll(Empty);
            }

            private static ParsedImportRow DataRow(int rowNumber, Dictionary<int, string?> cells, Dictionary<string, int> columns, List<(string Culture, string? LengthColumn)> cultures, int partialColumn)
            {
                string? Read(string column) => cells.GetValueOrDefault(columns[column]);

                return new ParsedImportRow
                {
                    // The header is row 0.
                    RowIndex = rowNumber - 1,
                    ItemId = Read(UilmImportAnalyzer.ItemIdColumn),
                    ModuleId = Read(UilmImportAnalyzer.ModuleIdColumn),
                    ModuleName = Read(UilmImportAnalyzer.ModuleColumn),
                    KeyName = Read(UilmImportAnalyzer.KeyNameColumn),
                    IsPartiallyTranslated = partialColumn > 0 ? ParseBoolean(cells.GetValueOrDefault(partialColumn)) : null,
                    Resources = cultures.Select(c => new ParsedImportResource
                    {
                        Culture = c.Culture,
                        Value = Read(c.Culture),
                        CharacterLength = c.LengthColumn is not null && int.TryParse(Read(c.LengthColumn), NumberStyles.Integer, CultureInfo.InvariantCulture, out var length) ? length : null,
                    }).ToList(),
                };
            }

            /// <summary>Header text to column number; the first column of a name wins.</summary>
            private static Dictionary<string, int> HeaderColumns(Dictionary<int, string?> cells)
            {
                var columns = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var (column, value) in cells.OrderBy(c => c.Key))
                {
                    var header = value?.Trim();
                    if (!string.IsNullOrEmpty(header))
                    {
                        columns.TryAdd(header, column);
                    }
                }
                return columns;
            }

            /// <summary>
            /// The text of each cell of the row by its 1-based column (null for a blank cell); with
            /// <paramref name="keep"/>, only the cells of those columns.
            /// </summary>
            private Dictionary<int, string?> Cells(Row row, HashSet<int>? keep)
            {
                var cells = new Dictionary<int, string?>();
                var column = 0;
                foreach (var cell in row.Elements<Cell>())
                {
                    column = ColumnNumber(cell.CellReference?.Value) ?? column + 1;
                    if (keep is null || keep.Contains(column))
                    {
                        cells[column] = CellText(cell);
                    }
                }
                return cells;
            }

            /// <summary>The column number of a reference such as <c>AB12</c>, or null without one.</summary>
            private static int? ColumnNumber(string? reference)
            {
                if (string.IsNullOrEmpty(reference))
                {
                    return null;
                }

                var number = 0;
                foreach (var c in reference)
                {
                    if (c is >= 'A' and <= 'Z') number = number * 26 + (c - 'A' + 1);
                    else if (c is >= 'a' and <= 'z') number = number * 26 + (c - 'a' + 1);
                    else break;
                }
                return number == 0 ? null : number;
            }

            /// <summary>
            /// The cell as text, as before: blank is null, booleans <c>true</c>/<c>false</c>, numbers in the invariant
            /// culture, a number in a date format as its date, shared and inline strings as written.
            /// </summary>
            private string? CellText(Cell cell)
            {
                var type = cell.DataType?.Value;
                if (type == CellValues.InlineString)
                {
                    return cell.InlineString is null ? null : ItemText(cell.InlineString);
                }

                var raw = cell.CellValue?.Text;
                if (raw is null)
                {
                    return null;
                }

                if (type == CellValues.SharedString)
                {
                    return SharedString(raw);
                }
                if (type == CellValues.Boolean)
                {
                    return raw.Trim() is "1" or "true" ? "true" : "false";
                }
                if (type == CellValues.String || type == CellValues.Error)
                {
                    return raw;
                }
                if (type == CellValues.Date)
                {
                    return DateTime.Parse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToString(CultureInfo.InvariantCulture);
                }

                return NumberText(raw, (int)(cell.StyleIndex?.Value ?? 0));
            }

            private string SharedString(string raw)
            {
                return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) && index >= 0 && index < _sharedStrings.Count
                    ? _sharedStrings[index]
                    : throw new FormatException("A shared string index is out of range.");
            }

            /// <summary>A number as its cell style shows it: a duration, a date, or the number in the invariant culture.</summary>
            private string NumberText(string raw, int style)
            {
                var number = double.Parse(raw, NumberStyles.Float, CultureInfo.InvariantCulture);
                var kind = style < _dateStyles.Count ? _dateStyles[style] : StyleNumber;
                if (kind == StyleElapsed)
                {
                    // As ClosedXML shows a duration: whole hours, then minutes and seconds.
                    var span = TimeSpan.FromMilliseconds(Math.Round(number * 86_400_000d));
                    return string.Create(CultureInfo.InvariantCulture, $"{(long)span.TotalHours}:{Math.Abs(span.Minutes):00}:{Math.Abs(span.Seconds):00}");
                }
                if (kind == StyleDate && number is >= -657435.0 and < 2958466.0)
                {
                    // Excel serials before its 1900-02-29 (serial 60) are one day after OLE Automation dates, as ClosedXML read them.
                    return DateTime.FromOADate(number is >= 0 and < 60 ? number + 1 : number).ToString(CultureInfo.InvariantCulture);
                }
                return number.ToString(CultureInfo.InvariantCulture);
            }
        }
    }
}
