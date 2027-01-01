using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
using CsvHelper;
using CsvHelper.Configuration;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Localization.DomainService.Services.Import
{
    /// <summary>
    /// Parses an import file from a stream, never holding the whole file (spec #305 §6.8): JSON item by item, CSV line by
    /// line, XLSX from one temporary file with a forward-only reader, XLF unit by unit (spec #416 §6.3). The rows and problems are those of the earlier
    /// in-memory parser (SPEC20 §6.1). Throws <see cref="UilmImportException"/> with <c>UNSUPPORTED_FILE_TYPE</c>,
    /// <c>INVALID_FILE</c>, <c>MISSING_COLUMNS</c>, <c>EMPTY_FILE</c> or <c>TOO_MANY_KEYS</c>; a stream that refuses to
    /// read further (size limit, broken download) throws its own exception through.
    /// </summary>
    internal static partial class UilmImportStreamParser
    {
        private static readonly string[] _requiredColumns =
        {
            UilmImportAnalyzer.ItemIdColumn, UilmImportAnalyzer.ModuleIdColumn, UilmImportAnalyzer.ModuleColumn, UilmImportAnalyzer.KeyNameColumn
        };

        private static readonly HashSet<string> _systemColumns = new(StringComparer.Ordinal)
        {
            UilmImportAnalyzer.ItemIdColumn, UilmImportAnalyzer.ModuleIdColumn, UilmImportAnalyzer.ModuleColumn,
            UilmImportAnalyzer.KeyNameColumn, UilmImportAnalyzer.IsPartiallyTranslatedColumn
        };

        /// <summary>
        /// Parses the file named <paramref name="fileName"/> from <paramref name="stream"/>, which is read to its end unless
        /// refused. An XLF file needs its review's <paramref name="xlf"/> options (<c>XLF_REVIEW_REQUIRED</c> without them).
        /// With <paramref name="projectCultures"/> (matched case-insensitively), a JSON, CSV or XLSX culture the project
        /// does not have gets no resource in any row and is listed once in <see cref="ParsedImportFile.SkippedCultures"/>;
        /// null keeps every culture.
        /// </summary>
        public static async Task<ParsedImportFile> ParseAsync(
            Stream stream, string? fileName, CancellationToken cancellationToken = default, UilmImportXlfOptions? xlf = null,
            IReadOnlyCollection<string>? projectCultures = null)
        {
            ArgumentNullException.ThrowIfNull(stream);
            var format = UilmImportAnalyzer.FormatOf(fileName)
                ?? throw new UilmImportException(UilmImportErrorCodes.UnsupportedFileType, 400);

            var cultures = new CultureFilter(projectCultures);
            var rows = format switch
            {
                UilmImportAnalyzer.FormatJson => await ParseJsonAsync(stream, cultures, cancellationToken).ConfigureAwait(false),
                UilmImportAnalyzer.FormatCsv => await ParseCsvAsync(stream, cultures, cancellationToken).ConfigureAwait(false),
                UilmImportAnalyzer.FormatXlf => await ParseXlfAsync(stream, xlf, cancellationToken).ConfigureAwait(false),
                _ => await ParseXlsxAsync(stream, cultures, cancellationToken).ConfigureAwait(false),
            };

            if (rows.Count == 0)
            {
                throw new UilmImportException(UilmImportErrorCodes.EmptyFile, 400);
            }

            return new ParsedImportFile
            {
                Format = format,
                Rows = rows,
                Xlf = format == UilmImportAnalyzer.FormatXlf ? xlf!.Settings : null,
                SkippedCultures = cultures.Skipped,
            };
        }

        /// <summary>The refusal text of a CSV or XLSX header with more than <see cref="UilmImportLimits.MaxHeaderColumns"/> columns.</summary>
        internal static string TooManyColumnsMessage { get; } = string.Create(
            CultureInfo.InvariantCulture, $"The file has more than {UilmImportLimits.MaxHeaderColumns} columns.");

        /// <summary>The refusal text of a CSV or XLSX header with more than <see cref="UilmImportLimits.MaxCultureColumns"/> culture columns.</summary>
        internal static string TooManyCultureColumnsMessage { get; } = string.Create(
            CultureInfo.InvariantCulture, $"The file has more than {UilmImportLimits.MaxCultureColumns} language columns.");

        /// <summary>The refusal text of a JSON file that names more than <see cref="UilmImportLimits.MaxCultureColumns"/> cultures.</summary>
        internal static string TooManyCulturesMessage { get; } = string.Create(
            CultureInfo.InvariantCulture, $"The file names more than {UilmImportLimits.MaxCultureColumns} languages.");

        /// <summary>
        /// Which cultures a parse keeps: all of them without project cultures, otherwise only the project's (case-insensitive).
        /// Collects the skipped names (ordinal-distinct, as the analysis lists unknown cultures) and counts the distinct
        /// cultures a JSON file names.
        /// </summary>
        private sealed class CultureFilter
        {
            private readonly HashSet<string>? _project;
            private readonly HashSet<string> _skipped = new(StringComparer.Ordinal);
            private readonly List<string> _skippedInOrder = new();
            private readonly HashSet<string> _named = new(StringComparer.OrdinalIgnoreCase);

            public CultureFilter(IReadOnlyCollection<string>? projectCultures)
            {
                if (projectCultures is not null)
                {
                    _project = new HashSet<string>(projectCultures.Where(c => !string.IsNullOrWhiteSpace(c)), StringComparer.OrdinalIgnoreCase);
                }
            }

            public IReadOnlyList<string> Skipped => _skippedInOrder;

            /// <summary>True when the culture's values are read; otherwise a non-blank name is recorded as skipped.</summary>
            public bool Keep(string culture)
            {
                if (_project is null || _project.Contains(culture))
                {
                    return true;
                }

                if (!string.IsNullOrWhiteSpace(culture) && _skippedInOrder.Count < UilmImportLimits.MaxCultureColumns && _skipped.Add(culture))
                {
                    _skippedInOrder.Add(culture);
                }
                return false;
            }

            /// <summary>Counts a culture a JSON item names; <c>INVALID_FILE</c> at the first one past the limit.</summary>
            public void Name(string culture, int rowIndex)
            {
                if (!string.IsNullOrWhiteSpace(culture) && _named.Add(culture) && _named.Count > UilmImportLimits.MaxCultureColumns)
                {
                    throw Invalid(rowIndex, TooManyCulturesMessage);
                }
            }
        }

        /// <summary>The culture columns of a CSV or XLSX header: those that are read, and every one (for the blank-row rule).</summary>
        private sealed record HeaderCultures(List<(string Culture, string? LengthColumn)> Kept, List<string> All);

        /// <summary>
        /// Refuses a header with more than <see cref="UilmImportLimits.MaxHeaderColumns"/> distinct columns or more than
        /// <see cref="UilmImportLimits.MaxCultureColumns"/> culture columns (problem row 0), before any data row is read.
        /// </summary>
        private static void GuardHeaderSize(int distinctColumns)
        {
            if (distinctColumns > UilmImportLimits.MaxHeaderColumns)
            {
                throw Invalid(0, TooManyColumnsMessage);
            }
        }

        private static UilmImportException Invalid(string code, List<UilmImportProblem> problems) =>
            new(code, 400, problems.Take(UilmImportLimits.MaxProblems).ToList());

        private static UilmImportException Invalid(int? row, string message) =>
            Invalid(UilmImportErrorCodes.InvalidFile, new List<UilmImportProblem> { new() { Row = row, Message = message } });

        private static UilmImportException TooManyKeys() => new(UilmImportErrorCodes.TooManyKeys, 400);

        // ---------------------------------------------------------------- JSON

        /// <summary>
        /// Reads the root array one item at a time (<c>MaxDepth</c> 64): <c>TOO_MANY_KEYS</c> at item
        /// <see cref="UilmImportLimits.MaxKeyRows"/> + 1 without reading further; invalid JSON anywhere, a root that is
        /// not an array, or content after it is <c>INVALID_FILE</c> with the earlier messages.
        /// </summary>
        private static async Task<List<ParsedImportRow>> ParseJsonAsync(Stream stream, CultureFilter cultures, CancellationToken cancellationToken)
        {
            using var text = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 81920, leaveOpen: true);
            using var reader = new JsonTextReader(text)
            {
                DateParseHandling = DateParseHandling.None,
                MaxDepth = 64,
                CloseInput = false,
            };

            var problems = new List<UilmImportProblem>();
            var rows = new List<ParsedImportRow>();
            try
            {
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false) || reader.TokenType != JsonToken.StartArray)
                {
                    // Not an array: read the root as before, so an invalid file keeps its message, then refuse it.
                    await JToken.ReadFromAsync(reader, cancellationToken).ConfigureAwait(false);
                    await RefuseTrailingContentAsync(reader, cancellationToken).ConfigureAwait(false);
                    throw Invalid(null, "The file must contain a JSON array of keys.");
                }

                var rowIndex = 0;
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false) && reader.TokenType != JsonToken.EndArray)
                {
                    rowIndex++;
                    if (rowIndex > UilmImportLimits.MaxKeyRows)
                    {
                        throw TooManyKeys();
                    }

                    var token = await JToken.ReadFromAsync(reader, cancellationToken).ConfigureAwait(false);
                    if (token is not JObject item)
                    {
                        problems.Add(new UilmImportProblem { Row = rowIndex, Message = "The key is not a JSON object." });
                        continue;
                    }

                    rows.Add(JsonRow(item, rowIndex, problems, cultures));
                }

                if (reader.TokenType != JsonToken.EndArray)
                {
                    // The array never ended: the same error the whole-document read gives.
                    throw new JsonReaderException("Unexpected end of content while loading JArray.", reader.Path, reader.LineNumber, reader.LinePosition, null);
                }

                await RefuseTrailingContentAsync(reader, cancellationToken).ConfigureAwait(false);
            }
            catch (JsonReaderException ex)
            {
                throw Invalid(null, string.Create(CultureInfo.InvariantCulture, $"The file is not valid JSON (line {ex.LineNumber}, position {ex.LinePosition})."));
            }

            if (problems.Count > 0)
            {
                throw Invalid(UilmImportErrorCodes.InvalidFile, problems);
            }

            return rows;
        }

        /// <summary>Anything but whitespace after the root makes the file invalid.</summary>
        private static async Task RefuseTrailingContentAsync(JsonTextReader reader, CancellationToken cancellationToken)
        {
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                throw Invalid(null, "The file has content after the JSON array.");
            }
        }

        private static ParsedImportRow JsonRow(JObject item, int rowIndex, List<UilmImportProblem> problems, CultureFilter cultures) => new()
        {
            RowIndex = rowIndex,
            ItemId = Text(Property(item, "_id")),
            ModuleId = Text(Property(item, UilmImportAnalyzer.ModuleIdColumn)),
            ModuleName = Text(Property(item, UilmImportAnalyzer.ModuleColumn)),
            KeyName = Text(Property(item, UilmImportAnalyzer.KeyNameColumn)),
            Routes = Property(item, "Routes") is JArray routes
                ? routes.Select(Text).Where(r => r is not null).Select(r => r!).ToList()
                : null,
            IsPartiallyTranslated = Boolean(Property(item, UilmImportAnalyzer.IsPartiallyTranslatedColumn)),
            Resources = ParseJsonResources(item, rowIndex, problems, cultures),
        };

        /// <summary>
        /// The Resources of one JSON key; a malformed value adds a problem for the row. A culture the project does not have
        /// is left out (and listed as skipped); the 201st distinct culture of the file refuses it.
        /// </summary>
        private static List<ParsedImportResource> ParseJsonResources(JObject item, int rowIndex, List<UilmImportProblem> problems, CultureFilter cultures)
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

                var culture = Text(Property(resource, "Culture"))?.Trim() ?? string.Empty;
                cultures.Name(culture, rowIndex);
                if (!cultures.Keep(culture))
                {
                    continue;
                }

                resources.Add(new ParsedImportResource
                {
                    Culture = culture,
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

        // ---------------------------------------------------------------- CSV

        private static async Task<List<ParsedImportRow>> ParseCsvAsync(Stream stream, CultureFilter cultureFilter, CancellationToken cancellationToken)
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

            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 81920, leaveOpen: true);
            using var csv = new CsvReader(reader, config);
            var rows = new List<ParsedImportRow>();
            try
            {
                if (!await csv.ReadAsync().ConfigureAwait(false))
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

                GuardHeaderSize(headers.Distinct(StringComparer.Ordinal).Count());
                RequireColumns(headers);

                var hasPartialFlag = headers.Contains(UilmImportAnalyzer.IsPartiallyTranslatedColumn, StringComparer.Ordinal);
                var cultures = CultureColumns(headers, cultureFilter).Kept;

                // A field the CSV export escaped ('=…) is read back without its apostrophe (spec A6).
                string? Field(string name) => UnescapeInjection(csv.GetField(name));

                var rowIndex = 0;
                while (await csv.ReadAsync().ConfigureAwait(false))
                {
                    cancellationToken.ThrowIfCancellationRequested();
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
                            Value = Field(culture),
                            CharacterLength = lengthColumn is not null && int.TryParse(Field(lengthColumn), NumberStyles.Integer, CultureInfo.InvariantCulture, out var length) ? length : null,
                        });
                    }

                    rows.Add(new ParsedImportRow
                    {
                        RowIndex = rowIndex,
                        ItemId = Field(UilmImportAnalyzer.ItemIdColumn),
                        ModuleId = Field(UilmImportAnalyzer.ModuleIdColumn),
                        ModuleName = Field(UilmImportAnalyzer.ModuleColumn),
                        KeyName = Field(UilmImportAnalyzer.KeyNameColumn),
                        IsPartiallyTranslated = hasPartialFlag ? ParseBoolean(Field(UilmImportAnalyzer.IsPartiallyTranslatedColumn)) : null,
                        Resources = resources,
                    });
                }
            }
            catch (CsvHelperException ex) when (ex.InnerException is UilmImportException or IOException or OperationCanceledException or HttpRequestException)
            {
                // The stream refused to read further (size limit, broken download): its own error, not a CSV problem.
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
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

        /// <summary>
        /// Each culture column, with its <c>&lt;culture&gt;_CharacterLength</c> column when there is one: one
        /// case-insensitive lookup per culture, the first matching header winning. <c>INVALID_FILE</c> with more than
        /// <see cref="UilmImportLimits.MaxCultureColumns"/> culture columns. Only the cultures
        /// <paramref name="filter"/> keeps are read; every culture is in <see cref="HeaderCultures.All"/>.
        /// </summary>
        private static HeaderCultures CultureColumns(IReadOnlyCollection<string> headers, CultureFilter filter)
        {
            var all = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var lengthColumns = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in headers)
            {
                if (header.EndsWith(UilmImportAnalyzer.CharacterLengthSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    lengthColumns.TryAdd(header, header);
                }

                if (_systemColumns.Contains(header) || header.EndsWith(UilmImportAnalyzer.CharacterLengthSuffix, StringComparison.OrdinalIgnoreCase) || !seen.Add(header))
                {
                    continue;
                }

                all.Add(header);
                if (all.Count > UilmImportLimits.MaxCultureColumns)
                {
                    throw Invalid(0, TooManyCultureColumnsMessage);
                }
            }

            var kept = new List<(string, string?)>(all.Count);
            foreach (var culture in all)
            {
                if (filter.Keep(culture))
                {
                    kept.Add((culture, lengthColumns.GetValueOrDefault(culture + UilmImportAnalyzer.CharacterLengthSuffix)));
                }
            }

            return new HeaderCultures(kept, all);
        }

        /// <summary>The characters a spreadsheet may read as the start of a formula (CsvHelper's injection characters).</summary>
        private static readonly char[] _injectionCharacters = { '=', '@', '+', '-', '\t', '\r' };

        /// <summary>
        /// A CSV field without the one leading <c>'</c> the export adds before an injection character
        /// (<c>InjectionOptions.Escape</c>), so an exported file imports back to the stored values.
        /// </summary>
        internal static string? UnescapeInjection(string? field) =>
            field is { Length: > 1 } && field[0] == '\'' && Array.IndexOf(_injectionCharacters, field[1]) >= 0
                ? field[1..]
                : field;

    }
}
