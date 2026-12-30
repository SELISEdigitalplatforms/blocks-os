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
        /// </summary>
        public static async Task<ParsedImportFile> ParseAsync(Stream stream, string? fileName, CancellationToken cancellationToken = default, UilmImportXlfOptions? xlf = null)
        {
            ArgumentNullException.ThrowIfNull(stream);
            var format = UilmImportAnalyzer.FormatOf(fileName)
                ?? throw new UilmImportException(UilmImportErrorCodes.UnsupportedFileType, 400);

            var rows = format switch
            {
                UilmImportAnalyzer.FormatJson => await ParseJsonAsync(stream, cancellationToken).ConfigureAwait(false),
                UilmImportAnalyzer.FormatCsv => await ParseCsvAsync(stream, cancellationToken).ConfigureAwait(false),
                UilmImportAnalyzer.FormatXlf => await ParseXlfAsync(stream, xlf, cancellationToken).ConfigureAwait(false),
                _ => await ParseXlsxAsync(stream, cancellationToken).ConfigureAwait(false),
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
            };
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
        private static async Task<List<ParsedImportRow>> ParseJsonAsync(Stream stream, CancellationToken cancellationToken)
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

                    rows.Add(JsonRow(item, rowIndex, problems));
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

        private static ParsedImportRow JsonRow(JObject item, int rowIndex, List<UilmImportProblem> problems) => new()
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
            Resources = ParseJsonResources(item, rowIndex, problems),
        };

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

        // ---------------------------------------------------------------- CSV

        private static async Task<List<ParsedImportRow>> ParseCsvAsync(Stream stream, CancellationToken cancellationToken)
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

                RequireColumns(headers);

                var hasPartialFlag = headers.Contains(UilmImportAnalyzer.IsPartiallyTranslatedColumn, StringComparer.Ordinal);
                var cultures = CultureColumns(headers);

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
                            Value = csv.GetField(culture),
                            CharacterLength = lengthColumn is not null && int.TryParse(csv.GetField(lengthColumn), NumberStyles.Integer, CultureInfo.InvariantCulture, out var length) ? length : null,
                        });
                    }

                    rows.Add(new ParsedImportRow
                    {
                        RowIndex = rowIndex,
                        ItemId = csv.GetField(UilmImportAnalyzer.ItemIdColumn),
                        ModuleId = csv.GetField(UilmImportAnalyzer.ModuleIdColumn),
                        ModuleName = csv.GetField(UilmImportAnalyzer.ModuleColumn),
                        KeyName = csv.GetField(UilmImportAnalyzer.KeyNameColumn),
                        IsPartiallyTranslated = hasPartialFlag ? ParseBoolean(csv.GetField(UilmImportAnalyzer.IsPartiallyTranslatedColumn)) : null,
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

        /// <summary>Each culture column, with its <c>&lt;culture&gt;_CharacterLength</c> column when there is one.</summary>
        private static List<(string Culture, string? LengthColumn)> CultureColumns(IReadOnlyCollection<string> headers)
        {
            var cultures = new List<(string, string?)>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var header in headers)
            {
                if (_systemColumns.Contains(header) || header.EndsWith(UilmImportAnalyzer.CharacterLengthSuffix, StringComparison.OrdinalIgnoreCase) || !seen.Add(header))
                {
                    continue;
                }

                cultures.Add((header, headers.FirstOrDefault(h => h.Equals(header + UilmImportAnalyzer.CharacterLengthSuffix, StringComparison.OrdinalIgnoreCase))));
            }

            return cultures;
        }

        private static bool IsBlankRow(ParsedImportRow row) =>
            string.IsNullOrEmpty(row.ItemId) && string.IsNullOrEmpty(row.ModuleId) && string.IsNullOrEmpty(row.ModuleName)
            && string.IsNullOrEmpty(row.KeyName) && row.Resources.TrueForAll(x => string.IsNullOrEmpty(x.Value));
    }
}
