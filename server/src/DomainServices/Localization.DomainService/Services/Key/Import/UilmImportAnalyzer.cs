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

                var resources = new List<ParsedImportResource>();
                var resourcesToken = Property(item, "Resources");
                if (resourcesToken is JArray resourceArray)
                {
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
                }
                else if (resourcesToken is not null && resourcesToken.Type != JTokenType.Null)
                {
                    problems.Add(new UilmImportProblem { Row = rowIndex, Message = "Resources must be an array of objects." });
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
                    Resources = resources,
                });
            }

            if (problems.Count > 0)
            {
                throw Invalid(UilmImportErrorCodes.InvalidFile, problems);
            }

            return rows;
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

                // header text -> column number; the first column of a name wins.
                var columns = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var cell in worksheet.Row(1).CellsUsed())
                {
                    var header = CellText(cell)?.Trim();
                    if (!string.IsNullOrEmpty(header))
                    {
                        columns.TryAdd(header, cell.Address.ColumnNumber);
                    }
                }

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
                    if (string.IsNullOrEmpty(row.ItemId) && string.IsNullOrEmpty(row.ModuleId) && string.IsNullOrEmpty(row.ModuleName)
                        && string.IsNullOrEmpty(row.KeyName) && resources.TrueForAll(x => string.IsNullOrEmpty(x.Value)))
                    {
                        continue;
                    }

                    rows.Add(row);
                }

                return rows;
            }
        }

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

        /// <summary>Loads the stored keys of the given (module id, key name) pairs.</summary>
        public delegate Task<IReadOnlyList<BlocksLanguageKey>> KeyLoader(IReadOnlyCollection<string> moduleIds, IReadOnlyCollection<string> keyNames);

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
            // Cultures match the project's languages case-insensitively and take the project's spelling.
            var languageMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var code in projectLanguageCodes.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c!))
            {
                languageMap.TryAdd(code, code);
            }

            var modules = projectModules.Where(m => m is not null && !string.IsNullOrEmpty(m.ItemId)).ToList();
            var modulesById = new Dictionary<string, BlocksLanguageModule>(StringComparer.Ordinal);
            var modulesByName = new Dictionary<string, BlocksLanguageModule>(StringComparer.Ordinal);
            foreach (var module in modules)
            {
                modulesById.TryAdd(module.ItemId, module);
                if (module.ModuleName is not null)
                {
                    modulesByName.TryAdd(module.ModuleName, module);
                }
            }

            var newModulesByName = new Dictionary<string, ModuleRef>(StringComparer.Ordinal);
            var existingRefs = new Dictionary<string, ModuleRef>(StringComparer.Ordinal);
            var moduleIdNotFound = new List<string>();
            var importedCultures = new SortedSet<string>(StringComparer.Ordinal);
            var unknownCultures = new SortedSet<string>(StringComparer.Ordinal);

            ModuleRef Existing(BlocksLanguageModule module, string? fileName)
            {
                if (!existingRefs.TryGetValue(module.ItemId, out var found))
                {
                    found = new ModuleRef
                    {
                        Module = module,
                        DisplayName = string.IsNullOrWhiteSpace(fileName) ? module.ModuleName ?? string.Empty : fileName,
                        StoredName = module.ModuleName ?? string.Empty,
                    };
                    existingRefs[module.ItemId] = found;
                }
                return found;
            }

            // Resolved as HandleUilmApplication does: an existing ModuleId, else the exact name, else a new module.
            // When `create` is false (a blocked row) nothing new is registered.
            ModuleRef? Resolve(ParsedImportRow row, bool create)
            {
                var moduleId = row.ModuleId?.Trim();
                var moduleName = row.ModuleName;
                if (!string.IsNullOrWhiteSpace(moduleId))
                {
                    if (modulesById.TryGetValue(moduleId, out var byId))
                    {
                        return Existing(byId, moduleName);
                    }
                    if (create)
                    {
                        moduleIdNotFound.Add(string.IsNullOrWhiteSpace(moduleName) ? moduleId : moduleName);
                    }
                }

                if (string.IsNullOrWhiteSpace(moduleName))
                {
                    return null;
                }

                if (modulesByName.TryGetValue(moduleName, out var byName))
                {
                    return Existing(byName, moduleName);
                }

                if (newModulesByName.TryGetValue(moduleName, out var pending))
                {
                    return pending;
                }

                if (!create)
                {
                    return null;
                }

                // A ModuleId that is not found keeps being the new module's id, as today.
                var created = new ModuleRef
                {
                    Module = CreateImportedModule(string.IsNullOrWhiteSpace(moduleId) ? Guid.NewGuid().ToString() : moduleId, moduleName),
                    IsNew = true,
                    DisplayName = moduleName,
                };
                newModulesByName[moduleName] = created;
                return created;
            }

            var identities = new Dictionary<(string, string), (UilmImportIdentity Identity, ModuleRef Module)>();
            var identityOrder = new List<(UilmImportIdentity Identity, ModuleRef Module)>();
            var blocked = new List<(ParsedImportRow Row, string Reason, string ModuleName)>();
            var duplicateRows = 0;
            var duplicateSamples = new List<string>();

            foreach (var row in file.Rows)
            {
                // Unknown cultures are listed even for rows that are blocked.
                foreach (var resource in row.Resources)
                {
                    if (string.IsNullOrWhiteSpace(resource.Culture)) continue;
                    if (languageMap.TryGetValue(resource.Culture, out var projectCulture)) importedCultures.Add(projectCulture);
                    else unknownCultures.Add(resource.Culture);
                }

                if (string.IsNullOrWhiteSpace(row.KeyName))
                {
                    var module = Resolve(row, create: false);
                    blocked.Add((row, UilmImportReasonCodes.EmptyKeyName, module?.DisplayName ?? row.ModuleName?.Trim() ?? string.Empty));
                    continue;
                }

                if (string.IsNullOrWhiteSpace(row.ModuleName) && string.IsNullOrWhiteSpace(row.ModuleId))
                {
                    blocked.Add((row, UilmImportReasonCodes.MissingModule, string.Empty));
                    continue;
                }

                var resolved = Resolve(row, create: true);
                if (resolved is null)
                {
                    // A ModuleId that is not found, without a module name to create: nothing to write the key to.
                    blocked.Add((row, UilmImportReasonCodes.MissingModule, string.Empty));
                    continue;
                }

                var identityKey = (resolved.GroupKey, row.KeyName);
                if (identities.TryGetValue(identityKey, out var existing))
                {
                    duplicateRows++;
                    if (duplicateSamples.Count < UilmImportLimits.MaxWarningSamples && !duplicateSamples.Contains(row.KeyName, StringComparer.Ordinal))
                    {
                        duplicateSamples.Add(row.KeyName);
                    }
                    Fold(existing.Identity, row, languageMap);
                    continue;
                }

                var identity = new UilmImportIdentity
                {
                    RowIndex = row.RowIndex,
                    KeyName = row.KeyName,
                    ModuleName = resolved.DisplayName,
                    Module = resolved.Module,
                    ModuleIsNew = resolved.IsNew,
                };
                Fold(identity, row, languageMap);
                identities[identityKey] = (identity, resolved);
                identityOrder.Add((identity, resolved));
            }

            // The stored keys of the identities whose module exists.
            var lookups = identityOrder.Where(i => !i.Module.IsNew).ToList();
            if (lookups.Count > 0)
            {
                var stored = await loadKeys(
                    lookups.Select(i => i.Module.Module.ItemId).Distinct(StringComparer.Ordinal).ToList(),
                    lookups.Select(i => i.Identity.KeyName).Distinct(StringComparer.Ordinal).ToList()).ConfigureAwait(false)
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

            foreach (var (identity, _) in identityOrder)
            {
                Classify(identity);
            }

            return Build(file.Format, identityOrder, blocked, newModulesByName.Values.ToList(), existingRefs.Values.ToList(),
                languageMap.Values.Distinct(StringComparer.Ordinal), importedCultures, unknownCultures,
                duplicateRows, duplicateSamples, moduleIdNotFound);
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
                var current = Current(identity.Existing, value.Culture)?.Value;
                if (!string.Equals(current, value.Value, StringComparison.Ordinal))
                {
                    changes.Add(new UilmImportKeyChange { Culture = value.Culture, Current = current, Incoming = value.Value });
                }
            }

            var flagChanged = identity.IsPartiallyTranslated.HasValue && identity.IsPartiallyTranslated.Value != identity.Existing.IsPartiallyTranslated;
            identity.Changes = changes;
            identity.Status = changes.Count > 0 || flagChanged ? UilmImportKeyStatus.Changed : UilmImportKeyStatus.Unchanged;
        }

        private static UilmImportAnalysis Build(
            string format,
            List<(UilmImportIdentity Identity, ModuleRef Module)> identities,
            List<(ParsedImportRow Row, string Reason, string ModuleName)> blocked,
            List<ModuleRef> newModules,
            List<ModuleRef> existingModules,
            IEnumerable<string> projectLanguages,
            SortedSet<string> importedCultures,
            SortedSet<string> unknownCultures,
            int duplicateRows,
            List<string> duplicateSamples,
            List<string> moduleIdNotFound)
        {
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
