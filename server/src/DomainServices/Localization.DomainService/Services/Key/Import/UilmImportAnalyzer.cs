using System.Security.Cryptography;
using Blocks.Genesis;
using Localization.DomainService.Repositories;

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
        /// <summary>The review settings an XLF file was read with (a fingerprint input); null for other formats.</summary>
        public UilmImportXlfSettings? Xlf { get; init; }

        /// <summary>
        /// The cultures the file names that the project does not have, when it was parsed with the project's cultures
        /// (distinct, at most <see cref="UilmImportLimits.MaxCultureColumns"/>). No row holds a resource for them; the
        /// analysis still reports them as unknown languages.
        /// </summary>
        public IReadOnlyList<string> SkippedCultures { get; init; } = Array.Empty<string>();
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
        /// <summary>New and changed keys: the folded project-culture values the import writes (null otherwise).</summary>
        public IReadOnlyList<ParsedImportResource>? Incoming { get; init; }
        /// <summary>New and changed keys: the file's flag, null when the file does not carry it.</summary>
        public bool? IsPartiallyTranslated { get; init; }
        /// <summary>New keys: the file's routes.</summary>
        public List<string>? Routes { get; init; }
        /// <summary>The name of the module the import creates for this key (<see cref="ModuleId"/> is then null).</summary>
        public string? NewModuleName { get; init; }
    }

    /// <summary>
    /// One stored key an import updates (spec F6): <see cref="Key"/> is what is written, merged from <see cref="Stored"/>
    /// (the snapshot it was read as, also the timeline's previous data); <see cref="Incoming"/> and
    /// <see cref="IsPartiallyTranslated"/> are what the file gives, re-merged into a fresh read when the key changed meanwhile.
    /// </summary>
    internal sealed class UilmImportKeyWrite
    {
        public BlocksLanguageKey Key { get; set; } = null!;
        public BlocksLanguageKey Stored { get; set; } = null!;
        public IReadOnlyList<ParsedImportResource> Incoming { get; init; } = Array.Empty<ParsedImportResource>();
        /// <summary>The file's flag; null when the file does not carry it (the stored flag is kept).</summary>
        public bool? IsPartiallyTranslated { get; init; }

        /// <summary>The update of <paramref name="stored"/> with the incoming values merged in (its routes and glossaries kept).</summary>
        public static UilmImportKeyWrite For(BlocksLanguageKey stored, IReadOnlyList<ParsedImportResource> incoming, bool? isPartiallyTranslated, DateTime now) => new()
        {
            Stored = stored,
            Incoming = incoming,
            IsPartiallyTranslated = isPartiallyTranslated,
            Key = Merged(stored, incoming, isPartiallyTranslated, now),
        };

        /// <summary>Builds the update again from a fresh read of the key (the same incoming values, the same merge rule).</summary>
        public void Rebase(BlocksLanguageKey fresh)
        {
            Stored = fresh;
            Key = Merged(fresh, Incoming, IsPartiallyTranslated, Key.LastUpdateDate);
        }

        private static BlocksLanguageKey Merged(BlocksLanguageKey stored, IReadOnlyList<ParsedImportResource> incoming, bool? isPartiallyTranslated, DateTime now) => new()
        {
            ItemId = stored.ItemId,
            KeyName = stored.KeyName,
            ModuleId = stored.ModuleId,
            Resources = UilmImportAnalyzer.Merge(stored.Resources, incoming),
            IsPartiallyTranslated = isPartiallyTranslated ?? stored.IsPartiallyTranslated,
            CreateDate = stored.CreateDate,
            LastUpdateDate = now,
            Value = string.Empty,
            Routes = stored.Routes,
            // Read for the glossary matcher only: the import never writes GlossaryIds.
            GlossaryIds = stored.GlossaryIds,
        };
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
        /// <summary>Every existing module the file references, blocked rows included (fingerprint input).</summary>
        public List<string> ReferencedModuleIds { get; init; } = new();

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
        public const string FormatXlf = "xlf";

        internal const string ItemIdColumn = "ItemId";
        internal const string ModuleIdColumn = "ModuleId";
        internal const string ModuleColumn = "Module";
        internal const string KeyNameColumn = "KeyName";
        internal const string IsPartiallyTranslatedColumn = "IsPartiallyTranslated";
        internal const string CharacterLengthSuffix = "_CharacterLength";

        /// <summary>The format of a file name (case-insensitive extension), or null when the analyzer does not read it.</summary>
        public static string? FormatOf(string? fileName)
        {
            var extension = Path.GetExtension(fileName ?? string.Empty);
            if (extension.Equals(".json", StringComparison.OrdinalIgnoreCase)) return FormatJson;
            if (extension.Equals(".csv", StringComparison.OrdinalIgnoreCase)) return FormatCsv;
            if (extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase)) return FormatXlsx;
            if (extension.Equals(".xlf", StringComparison.OrdinalIgnoreCase)) return FormatXlf;
            return null;
        }

        /// <summary>The sha256 of the bytes, lower-case hex.</summary>
        public static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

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
            public string GroupKey => IsNew ? UilmImportFingerprint.NewModuleGroup(DisplayName) : Module.ItemId;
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
            // Cultures the parser already dropped are still reported, as if their (unread) resources were recorded.
            state.RecordSkippedCultures(file.SkippedCultures);

            await state.LoadStoredKeysAsync(loadKeys).ConfigureAwait(false);

            foreach (var (identity, _) in state.IdentityOrder)
            {
                Classify(identity);
            }

            return Build(file.Format, state, file.Xlf);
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

            public void RecordSkippedCultures(IEnumerable<string>? cultures)
            {
                foreach (var culture in (cultures ?? Array.Empty<string>()).Where(c => !string.IsNullOrWhiteSpace(c)))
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

        private static UilmImportAnalysis Build(string format, AnalysisState state, UilmImportXlfSettings? xlf)
        {
            var identities = state.IdentityOrder;
            var blocked = state.Blocked;
            var newModules = state.NewModules;
            var existingModules = state.ExistingModules;
            var projectLanguages = state.LanguageMap.Values.Distinct(StringComparer.Ordinal).ToList();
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

                var writes = identity.Status != UilmImportKeyStatus.Unchanged;
                rows.Add(new UilmImportAnalyzedRow
                {
                    Row = new UilmImportReviewKey
                    {
                        RowIndex = identity.RowIndex,
                        ModuleName = identity.ModuleName,
                        KeyName = identity.KeyName,
                        Status = identity.Status,
                        Changes = writes ? identity.Changes : Array.Empty<UilmImportKeyChange>(),
                    },
                    ModuleId = module.IsNew ? null : module.Module.ItemId,
                    ExistingItemId = identity.Existing?.ItemId,
                    ExistingLastUpdateDate = identity.Existing?.LastUpdateDate,
                    Incoming = writes ? identity.Values.Values.OrderBy(v => v.Culture, StringComparer.Ordinal).ToList() : null,
                    IsPartiallyTranslated = writes ? identity.IsPartiallyTranslated : null,
                    Routes = identity.Status == UilmImportKeyStatus.New ? identity.Routes : null,
                    NewModuleName = module.IsNew ? module.DisplayName : null,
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
                Fingerprint = UilmImportFingerprint.Compute(
                    projectLanguages,
                    existingModuleList.Select(m => (m.Module.ItemId, m.StoredName)),
                    newModuleList.Select(m => (m.DisplayName, (string?)null)),
                    identities.Select(i => new UilmImportFingerprintKey(i.Module.GroupKey, i.Identity.KeyName, i.Identity.Existing?.ItemId, i.Identity.Existing?.LastUpdateDate)),
                    xlf),
                Identities = identities.Select(i => i.Identity).ToList(),
                NewModules = newModuleList.Select(m => m.Module).ToList(),
                ExistingModules = existingModuleList.Where(m => usedExisting.Contains(m.Module.ItemId)).Select(m => m.Module).ToList(),
                ReferencedModuleIds = existingModuleList.Select(m => m.Module.ItemId).ToList(),
            };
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
