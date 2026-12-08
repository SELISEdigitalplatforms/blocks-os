using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Blocks.Genesis;
using ClosedXML.Excel;
using CsvHelper;
using CsvHelper.Configuration;
using Localization.DomainService.Repositories;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Localization.DomainService.Services.Import
{
    /// <summary>One culture value of a parsed row. <see cref="CharacterLength"/> is null when the file gives none.</summary>
    internal sealed class ParsedImportResource
    {
        public string Culture { get; init; } = string.Empty;
        public string? Value { get; init; }
        public int? CharacterLength { get; init; }
    }

    /// <summary>One key row of an import file, as written in the file (cultures not yet matched to the project).</summary>
    internal sealed class ParsedImportRow
    {
        public int RowIndex { get; init; }
        public string? ItemId { get; init; }
        public string? ModuleId { get; init; }
        public string? ModuleName { get; init; }
        public string? KeyName { get; init; }
        public List<string>? Routes { get; init; }
        /// <summary>Null when the file does not carry the flag for this row.</summary>
        public bool? IsPartiallyTranslated { get; init; }
        public List<ParsedImportResource> Resources { get; init; } = new();
    }

    internal sealed class ParsedImportFile
    {
        public string Format { get; init; } = string.Empty;
        public List<ParsedImportRow> Rows { get; init; } = new();
    }

    /// <summary>A key of the file after folding repeated rows: what the import writes for it.</summary>
    internal sealed class UilmImportIdentity
    {
        public int RowIndex { get; init; }
        public string KeyName { get; init; } = string.Empty;
        public string ModuleName { get; init; } = string.Empty;
        /// <summary>The module the key is written to: an existing one, or one the import creates.</summary>
        public BlocksLanguageModule Module { get; init; } = null!;
        public bool ModuleIsNew { get; init; }
        public List<string>? Routes { get; set; }
        public bool? IsPartiallyTranslated { get; set; }
        /// <summary>Per project culture, the folded non-empty incoming value (and its length when the file gave one).</summary>
        public Dictionary<string, ParsedImportResource> Values { get; } = new(StringComparer.Ordinal);
        public BlocksLanguageKey? Existing { get; set; }
        public string Status { get; set; } = UilmImportKeyStatus.New;
        public List<UilmImportKeyChange> Changes { get; set; } = new();
    }

    /// <summary>A key row of the review, with what the store keeps beside the public row.</summary>
    internal sealed class UilmImportAnalyzedRow
    {
        public UilmImportReviewKey Row { get; init; } = new();
        public string? ModuleId { get; init; }
        public string? ExistingItemId { get; init; }
        public DateTime? ExistingLastUpdateDate { get; init; }
    }

    /// <summary>The comparison of one file with the project. Building it writes nothing.</summary>
    internal sealed class UilmImportAnalysis
    {
        public string Format { get; init; } = string.Empty;
        public UilmImportReviewSummary Summary { get; init; } = new();
        public List<UilmImportReviewModule> Modules { get; init; } = new();
        public UilmImportReviewLanguages Languages { get; init; } = new();
        public List<UilmImportWarning> Warnings { get; init; } = new();
        /// <summary>Every key row (identities and blocked rows), sorted by row index.</summary>
        public List<UilmImportAnalyzedRow> Rows { get; init; } = new();
        public string Fingerprint { get; init; } = string.Empty;

        /// <summary>The non-blocked keys, in file order.</summary>
        public List<UilmImportIdentity> Identities { get; init; } = new();
        /// <summary>The modules the import creates (only those with a key to write).</summary>
        public List<BlocksLanguageModule> NewModules { get; init; } = new();
        /// <summary>The existing modules the import writes keys to.</summary>
        public List<BlocksLanguageModule> ExistingModules { get; init; } = new();

        public UilmImportResult ToResult() => new()
        {
            Created = Summary.NewKeys,
            Updated = Summary.ChangedKeys,
            Unchanged = Summary.UnchangedKeys,
            Skipped = Summary.BlockedKeys,
            NewModules = Summary.NewModules,
            SkippedLanguages = Languages.Unknown,
        };
    }

    /// <summary>
    /// Reads an import file and compares it with the project, writing nothing. The review, the apply re-check and the
    /// worker all go through it, so they apply the same rules (SPEC20 §6.1).
    /// </summary>
    internal static class UilmImportAnalyzer
    {
        public const string FormatJson = "json";
        public const string FormatCsv = "csv";
        public const string FormatXlsx = "xlsx";

        internal const string ItemIdColumn = "ItemId";
        internal const string ModuleIdColumn = "ModuleId";
        internal const string ModuleColumn = "Module";
        internal const string KeyNameColumn = "KeyName";
        internal const string IsPartiallyTranslatedColumn = "IsPartiallyTranslated";
        internal const string CharacterLengthSuffix = "_CharacterLength";

        private static readonly string[] _requiredColumns = { ItemIdColumn, ModuleIdColumn, ModuleColumn, KeyNameColumn };
        private static readonly HashSet<string> _systemColumns = new(StringComparer.Ordinal)
        {
            ItemIdColumn, ModuleIdColumn, ModuleColumn, KeyNameColumn, IsPartiallyTranslatedColumn
        };

        /// <summary>The format of a file name (case-insensitive extension), or null when the analyzer does not read it.</summary>
        public static string? FormatOf(string? fileName)
        {
            var extension = Path.GetExtension(fileName ?? string.Empty);
            if (extension.Equals(".json", StringComparison.OrdinalIgnoreCase)) return FormatJson;
            if (extension.Equals(".csv", StringComparison.OrdinalIgnoreCase)) return FormatCsv;
            if (extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase)) return FormatXlsx;
            return null;
        }

        /// <summary>The sha256 of the bytes, lower-case hex.</summary>
        public static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

        // ---------------------------------------------------------------- parsing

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
                        throw Invalid(null, "The workbook expands to more than 100 MB.");
                    }
                }
            }
            catch (InvalidDataException)
            {
                throw Invalid(null, "The file is not a valid XLSX workbook.");
            }
        }

        // ---------------------------------------------------------------- comparison

        /// <summary>Loads the stored keys of exactly the given (module id, key name) pairs.</summary>
        public delegate Task<IReadOnlyList<BlocksLanguageKey>> KeyLoader(IReadOnlyCollection<(string ModuleId, string KeyName)> pairs);

        private sealed class ModuleRef
        {
            public BlocksLanguageModule Module { get; init; } = null!;
            public bool IsNew { get; init; }
            public string DisplayName { get; init; } = string.Empty;
            /// <summary>The module's stored name, for the fingerprint (null for a new module).</summary>
            public string? StoredName { get; init; }
            public string GroupKey => IsNew ? "new:" + DisplayName : Module.ItemId;
        }

        /// <summary>
        /// Compares the parsed file with the project's languages, modules and keys. Writes nothing; the modules it
        /// would create are only described (<see cref="UilmImportAnalysis.NewModules"/>).
        /// </summary>
        public static async Task<UilmImportAnalysis> AnalyzeAsync(
            ParsedImportFile file,
            IEnumerable<string?> projectLanguageCodes,
            IEnumerable<BlocksLanguageModule> projectModules,
            KeyLoader loadKeys)
        {
            var state = new AnalysisState(projectLanguageCodes, projectModules);
            foreach (var row in file.Rows)
            {
                state.Add(row);
            }

            await state.LoadStoredKeysAsync(loadKeys).ConfigureAwait(false);

            foreach (var (identity, _) in state.IdentityOrder)
            {
                Classify(identity);
            }

            return Build(file.Format, state);
        }

        /// <summary>What the comparison of one file collects while it reads the rows.</summary>
        private sealed class AnalysisState
        {
            private readonly Dictionary<string, BlocksLanguageModule> _modulesById = new(StringComparer.Ordinal);
            private readonly Dictionary<string, BlocksLanguageModule> _modulesByName = new(StringComparer.Ordinal);
            private readonly Dictionary<string, ModuleRef> _newModulesByName = new(StringComparer.Ordinal);
            private readonly Dictionary<string, ModuleRef> _existingRefs = new(StringComparer.Ordinal);
            private readonly Dictionary<(string, string), (UilmImportIdentity Identity, ModuleRef Module)> _identities = new();

            /// <summary>Cultures match the project's languages case-insensitively and take the project's spelling.</summary>
            public Dictionary<string, string> LanguageMap { get; } = new(StringComparer.OrdinalIgnoreCase);
            public List<string> ModuleIdNotFound { get; } = new();
            public SortedSet<string> ImportedCultures { get; } = new(StringComparer.Ordinal);
            public SortedSet<string> UnknownCultures { get; } = new(StringComparer.Ordinal);
            public List<(UilmImportIdentity Identity, ModuleRef Module)> IdentityOrder { get; } = new();
            public List<(ParsedImportRow Row, string Reason, string ModuleName)> Blocked { get; } = new();
            public int DuplicateRows { get; private set; }
            public List<string> DuplicateSamples { get; } = new();

            public List<ModuleRef> NewModules => _newModulesByName.Values.ToList();
            public List<ModuleRef> ExistingModules => _existingRefs.Values.ToList();

            public AnalysisState(IEnumerable<string?> projectLanguageCodes, IEnumerable<BlocksLanguageModule> projectModules)
            {
                foreach (var code in projectLanguageCodes.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c!))
                {
                    LanguageMap.TryAdd(code, code);
                }

                foreach (var module in projectModules.Where(m => m is not null && !string.IsNullOrEmpty(m.ItemId)))
                {
                    _modulesById.TryAdd(module.ItemId, module);
                    if (module.ModuleName is not null)
                    {
                        _modulesByName.TryAdd(module.ModuleName, module);
                    }
                }
            }

            public void Add(ParsedImportRow row)
            {
                // Unknown cultures are listed even for rows that are blocked.
                RecordCultures(row);

                if (string.IsNullOrWhiteSpace(row.KeyName))
                {
                    var module = Resolve(row, create: false);
                    Blocked.Add((row, UilmImportReasonCodes.EmptyKeyName, module?.DisplayName ?? row.ModuleName?.Trim() ?? string.Empty));
                    return;
                }

                // Without a module name or id, or with a ModuleId that is not found and no name to create: nothing to write the key to.
                var resolved = string.IsNullOrWhiteSpace(row.ModuleName) && string.IsNullOrWhiteSpace(row.ModuleId)
                    ? null
                    : Resolve(row, create: true);
                if (resolved is null)
                {
                    Blocked.Add((row, UilmImportReasonCodes.MissingModule, string.Empty));
                    return;
                }

                AddIdentity(row, row.KeyName, resolved);
            }

            private void RecordCultures(ParsedImportRow row)
            {
                foreach (var culture in row.Resources.Select(resource => resource.Culture).Where(c => !string.IsNullOrWhiteSpace(c)))
                {
                    if (LanguageMap.TryGetValue(culture, out var projectCulture)) ImportedCultures.Add(projectCulture);
                    else UnknownCultures.Add(culture);
                }
            }

            private void AddIdentity(ParsedImportRow row, string keyName, ModuleRef resolved)
            {
                var identityKey = (resolved.GroupKey, keyName);
                if (_identities.TryGetValue(identityKey, out var existing))
                {
                    DuplicateRows++;
                    if (DuplicateSamples.Count < UilmImportLimits.MaxWarningSamples && !DuplicateSamples.Contains(keyName, StringComparer.Ordinal))
                    {
                        DuplicateSamples.Add(keyName);
                    }
                    Fold(existing.Identity, row, LanguageMap);
                    return;
                }

                var identity = new UilmImportIdentity
                {
                    RowIndex = row.RowIndex,
                    KeyName = keyName,
                    ModuleName = resolved.DisplayName,
                    Module = resolved.Module,
                    ModuleIsNew = resolved.IsNew,
                };
                Fold(identity, row, LanguageMap);
                _identities[identityKey] = (identity, resolved);
                IdentityOrder.Add((identity, resolved));
            }

            private ModuleRef Existing(BlocksLanguageModule module, string? fileName)
            {
                if (!_existingRefs.TryGetValue(module.ItemId, out var found))
                {
                    found = new ModuleRef
                    {
                        Module = module,
                        DisplayName = string.IsNullOrWhiteSpace(fileName) ? module.ModuleName ?? string.Empty : fileName,
                        StoredName = module.ModuleName ?? string.Empty,
                    };
                    _existingRefs[module.ItemId] = found;
                }
                return found;
            }

            // Resolved as HandleUilmApplication does: an existing ModuleId, else the exact name, else a new module.
            // When `create` is false (a blocked row) nothing new is registered.
            private ModuleRef? Resolve(ParsedImportRow row, bool create)
            {
                var moduleId = row.ModuleId?.Trim();
                var moduleName = row.ModuleName;
                if (!string.IsNullOrWhiteSpace(moduleId))
                {
                    if (_modulesById.TryGetValue(moduleId, out var byId))
                    {
                        return Existing(byId, moduleName);
                    }
                    if (create)
                    {
                        ModuleIdNotFound.Add(string.IsNullOrWhiteSpace(moduleName) ? moduleId : moduleName);
                    }
                }

                if (string.IsNullOrWhiteSpace(moduleName))
                {
                    return null;
                }

                if (_modulesByName.TryGetValue(moduleName, out var byName))
                {
                    return Existing(byName, moduleName);
                }

                if (_newModulesByName.TryGetValue(moduleName, out var pending) || !create)
                {
                    return pending;
                }

                // A ModuleId that is not found keeps being the new module's id, as today.
                var created = new ModuleRef
                {
                    Module = CreateImportedModule(string.IsNullOrWhiteSpace(moduleId) ? Guid.NewGuid().ToString() : moduleId, moduleName),
                    IsNew = true,
                    DisplayName = moduleName,
                };
                _newModulesByName[moduleName] = created;
                return created;
            }

            /// <summary>Sets <see cref="UilmImportIdentity.Existing"/> on the identities whose module exists.</summary>
            public async Task LoadStoredKeysAsync(KeyLoader loadKeys)
            {
                var lookups = IdentityOrder.Where(i => !i.Module.IsNew).ToList();
                if (lookups.Count == 0)
                {
                    return;
                }

                var stored = await loadKeys(
                    lookups.Select(i => (i.Module.Module.ItemId, i.Identity.KeyName)).Distinct().ToList()).ConfigureAwait(false)
                    ?? Array.Empty<BlocksLanguageKey>();
                var byIdentity = new Dictionary<(string, string), BlocksLanguageKey>();
                foreach (var key in stored.Where(k => k?.ModuleId is not null && k.KeyName is not null))
                {
                    byIdentity.TryAdd((key.ModuleId, key.KeyName), key);
                }

                foreach (var (identity, module) in lookups)
                {
                    if (byIdentity.TryGetValue((module.Module.ItemId, identity.KeyName), out var key))
                    {
                        identity.Existing = key;
                    }
                }
            }
        }

        /// <summary>Folds a row into its identity: the later non-empty value wins per culture; unknown cultures are dropped.</summary>
        private static void Fold(UilmImportIdentity identity, ParsedImportRow row, Dictionary<string, string> languageMap)
        {
            foreach (var resource in row.Resources)
            {
                if (string.IsNullOrWhiteSpace(resource.Culture) || string.IsNullOrEmpty(resource.Value)
                    || !languageMap.TryGetValue(resource.Culture, out var culture))
                {
                    continue;
                }

                identity.Values[culture] = new ParsedImportResource { Culture = culture, Value = resource.Value, CharacterLength = resource.CharacterLength };
            }

            if (row.IsPartiallyTranslated.HasValue) identity.IsPartiallyTranslated = row.IsPartiallyTranslated;
            if (row.Routes is not null) identity.Routes = row.Routes;
        }

        private static Resource? Current(BlocksLanguageKey key, string culture) =>
            key.Resources?.FirstOrDefault(r => r is not null && string.Equals(r.Culture, culture, StringComparison.OrdinalIgnoreCase));

        private static void Classify(UilmImportIdentity identity)
        {
            var incoming = identity.Values.Values.OrderBy(v => v.Culture, StringComparer.Ordinal).ToList();
            if (identity.Existing is null)
            {
                identity.Status = UilmImportKeyStatus.New;
                identity.Changes = incoming.Select(v => new UilmImportKeyChange { Culture = v.Culture, Current = null, Incoming = v.Value }).ToList();
                return;
            }

            var changes = new List<UilmImportKeyChange>();
            foreach (var value in incoming)
            {
                var stored = Current(identity.Existing, value.Culture);
                var current = stored?.Value;
                // A length the file gives for a stored culture is a change too (D14); with equal values the entry
                // shows the same value on both sides.
                var lengthChanged = stored is not null && value.CharacterLength.HasValue && value.CharacterLength.Value != stored.CharacterLength;
                if (lengthChanged || !string.Equals(current, value.Value, StringComparison.Ordinal))
                {
                    changes.Add(new UilmImportKeyChange { Culture = value.Culture, Current = current, Incoming = value.Value });
                }
            }

            var flagChanged = identity.IsPartiallyTranslated.HasValue && identity.IsPartiallyTranslated.Value != identity.Existing.IsPartiallyTranslated;
            identity.Changes = changes;
            identity.Status = changes.Count > 0 || flagChanged ? UilmImportKeyStatus.Changed : UilmImportKeyStatus.Unchanged;
        }

        private static UilmImportAnalysis Build(string format, AnalysisState state)
        {
            var identities = state.IdentityOrder;
            var blocked = state.Blocked;
            var newModules = state.NewModules;
            var existingModules = state.ExistingModules;
            var projectLanguages = state.LanguageMap.Values.Distinct(StringComparer.Ordinal);
            var importedCultures = state.ImportedCultures;
            var unknownCultures = state.UnknownCultures;
            var duplicateRows = state.DuplicateRows;
            var duplicateSamples = state.DuplicateSamples;
            var moduleIdNotFound = state.ModuleIdNotFound;
            var rows = new List<UilmImportAnalyzedRow>(identities.Count + blocked.Count);
            var moduleTable = new Dictionary<string, UilmImportReviewModule>(StringComparer.Ordinal);

            UilmImportReviewModule ModuleRow(string name, string? moduleId, bool isNew)
            {
                if (!moduleTable.TryGetValue(name, out var module))
                {
                    module = new UilmImportReviewModule { ModuleName = name, ModuleId = moduleId, IsNew = isNew };
                    moduleTable[name] = module;
                }
                else
                {
                    module.ModuleId ??= moduleId;
                    module.IsNew |= isNew;
                }
                return module;
            }

            foreach (var (identity, module) in identities)
            {
                var moduleRow = ModuleRow(identity.ModuleName, module.IsNew ? null : module.Module.ItemId, module.IsNew);
                switch (identity.Status)
                {
                    case UilmImportKeyStatus.New: moduleRow.NewKeys++; break;
                    case UilmImportKeyStatus.Changed: moduleRow.ChangedKeys++; break;
                    default: moduleRow.UnchangedKeys++; break;
                }

                rows.Add(new UilmImportAnalyzedRow
                {
                    Row = new UilmImportReviewKey
                    {
                        RowIndex = identity.RowIndex,
                        ModuleName = identity.ModuleName,
                        KeyName = identity.KeyName,
                        Status = identity.Status,
                        Changes = identity.Status == UilmImportKeyStatus.Unchanged ? Array.Empty<UilmImportKeyChange>() : identity.Changes,
                    },
                    ModuleId = module.IsNew ? null : module.Module.ItemId,
                    ExistingItemId = identity.Existing?.ItemId,
                    ExistingLastUpdateDate = identity.Existing?.LastUpdateDate,
                });
            }

            foreach (var (row, reason, moduleName) in blocked)
            {
                var existingModule = existingModules.FirstOrDefault(m => string.Equals(m.DisplayName, moduleName, StringComparison.Ordinal));
                ModuleRow(moduleName, existingModule?.Module.ItemId, false).BlockedKeys++;
                rows.Add(new UilmImportAnalyzedRow
                {
                    Row = new UilmImportReviewKey
                    {
                        RowIndex = row.RowIndex,
                        ModuleName = moduleName,
                        KeyName = row.KeyName ?? string.Empty,
                        Status = UilmImportKeyStatus.Blocked,
                        ReasonCode = reason,
                    },
                    ModuleId = existingModule?.Module.ItemId,
                });
            }

            rows.Sort((a, b) => a.Row.RowIndex.CompareTo(b.Row.RowIndex));

            var newModuleList = newModules;
            var summary = new UilmImportReviewSummary
            {
                NewKeys = identities.Count(i => i.Identity.Status == UilmImportKeyStatus.New),
                ChangedKeys = identities.Count(i => i.Identity.Status == UilmImportKeyStatus.Changed),
                UnchangedKeys = identities.Count(i => i.Identity.Status == UilmImportKeyStatus.Unchanged),
                BlockedKeys = blocked.Count,
                NewModules = newModuleList.Count,
            };
            summary.TotalKeys = identities.Count + blocked.Count;

            var warnings = new List<UilmImportWarning>();
            if (unknownCultures.Count > 0)
            {
                warnings.Add(new UilmImportWarning
                {
                    Code = UilmImportWarningCodes.UnknownLanguages,
                    Count = unknownCultures.Count,
                    Samples = unknownCultures.Take(UilmImportLimits.MaxWarningSamples).ToList(),
                });
            }
            if (duplicateRows > 0)
            {
                warnings.Add(new UilmImportWarning { Code = UilmImportWarningCodes.DuplicateKeysInFile, Count = duplicateRows, Samples = duplicateSamples });
            }
            if (moduleIdNotFound.Count > 0)
            {
                warnings.Add(new UilmImportWarning
                {
                    Code = UilmImportWarningCodes.ModuleIdNotFound,
                    Count = moduleIdNotFound.Distinct(StringComparer.Ordinal).Count(),
                    Samples = moduleIdNotFound.Distinct(StringComparer.Ordinal).Take(UilmImportLimits.MaxWarningSamples).ToList(),
                });
            }

            var existingModuleList = existingModules;
            var usedExisting = identities.Where(i => !i.Module.IsNew).Select(i => i.Module.Module.ItemId).ToHashSet(StringComparer.Ordinal);

            return new UilmImportAnalysis
            {
                Format = format,
                Summary = summary,
                Modules = moduleTable.Values.OrderBy(m => m.ModuleName, StringComparer.Ordinal).ToList(),
                Languages = new UilmImportReviewLanguages { Imported = importedCultures.ToList(), Unknown = unknownCultures.ToList() },
                Warnings = warnings,
                Rows = rows,
                Fingerprint = Fingerprint(projectLanguages, newModuleList, existingModuleList, identities),
                Identities = identities.Select(i => i.Identity).ToList(),
                NewModules = newModuleList.Select(m => m.Module).ToList(),
                ExistingModules = existingModuleList.Where(m => usedExisting.Contains(m.Module.ItemId)).Select(m => m.Module).ToList(),
            };
        }

        /// <summary>
        /// The sha256 of the review's dependencies (SPEC20 §6.5): the project's languages, the modules the file names and
        /// each reviewed key's stored ItemId and LastUpdateDate. Edits to keys outside the file never change it.
        /// </summary>
        private static string Fingerprint(
            IEnumerable<string> projectLanguages,
            IEnumerable<ModuleRef> newModules,
            IEnumerable<ModuleRef> existingModules,
            IEnumerable<(UilmImportIdentity Identity, ModuleRef Module)> identities)
        {
            var lines = new List<string>
            {
                "L|" + string.Join(',', projectLanguages.OrderBy(l => l, StringComparer.Ordinal)),
            };
            lines.AddRange(existingModules.Select(m => $"M|{m.StoredName}|{m.Module.ItemId}"));
            lines.AddRange(newModules.Select(m => $"M|{m.DisplayName}|-"));
            lines.AddRange(identities.Select(i =>
                $"K|{i.Module.GroupKey}|{i.Identity.KeyName}|{i.Identity.Existing?.ItemId ?? "-"}|{Ticks(i.Identity.Existing?.LastUpdateDate)}"));
            lines.Sort(StringComparer.Ordinal);

            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines))));
        }

        private static string Ticks(DateTime? value)
        {
            if (value is null) return "-";
            var utc = value.Value.Kind == DateTimeKind.Local ? value.Value.ToUniversalTime() : value.Value;
            return utc.Ticks.ToString(CultureInfo.InvariantCulture);
        }

        internal static BlocksLanguageModule CreateImportedModule(string itemId, string moduleName)
        {
            var context = BlocksContext.GetContext();
            var now = DateTime.UtcNow;

            return new BlocksLanguageModule
            {
                ItemId = itemId,
                ModuleName = moduleName,
                CreateDate = now,
                LastUpdateDate = now,
                CreatedBy = context?.UserId!,
                LastUpdatedBy = context?.UserId!,
                TenantId = context?.TenantId!,
            };
        }

        // ---------------------------------------------------------------- writing

        /// <summary>
        /// The stored resources after the import: a non-empty incoming value replaces that culture's value (and its
        /// length when the file gives one); every other stored culture is kept.
        /// </summary>
        public static Resource[] Merge(Resource[]? stored, IEnumerable<ParsedImportResource> incoming)
        {
            var merged = (stored ?? Array.Empty<Resource>()).Where(r => r is not null)
                .Select(r => new Resource { Culture = r.Culture, Value = r.Value, CharacterLength = r.CharacterLength })
                .ToList();

            foreach (var value in incoming)
            {
                if (string.IsNullOrEmpty(value.Value)) continue;
                var current = merged.FirstOrDefault(r => string.Equals(r.Culture, value.Culture, StringComparison.OrdinalIgnoreCase));
                if (current is null)
                {
                    merged.Add(new Resource { Culture = value.Culture, Value = value.Value, CharacterLength = value.CharacterLength ?? 0 });
                    continue;
                }

                current.Value = value.Value;
                if (value.CharacterLength.HasValue)
                {
                    current.CharacterLength = value.CharacterLength.Value;
                }
            }

            return merged.ToArray();
        }
    }
}
