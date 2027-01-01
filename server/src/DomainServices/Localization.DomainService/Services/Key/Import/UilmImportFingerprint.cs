using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Localization.DomainService.Repositories;
using Localization.DomainService.Repositories.Import;

namespace Localization.DomainService.Services.Import
{
    /// <summary>One reviewed key as the fingerprint sees it: its module group, name and stored version (null when new).</summary>
    internal readonly record struct UilmImportFingerprintKey(string GroupKey, string KeyName, string? ItemId, DateTime? LastUpdateDate);

    /// <summary>
    /// The review fingerprint (SPEC20 §6.5, #305 §6.6): the sha256 of what a review depends on, one line each, sorted:
    /// <c>L|languages</c>; for an XLF review <c>XLF|language|moduleId-or-"-"|newModuleName-or-"-"</c>;
    /// <c>M|storedName|id</c> per existing module the file references; <c>M|name|-</c> per module the
    /// import creates; <c>K|group|keyName|storedItemId-or-"-"|ticks-or-"-"</c> per reviewed (not blocked) key. The analysis
    /// computes it from the file; the apply check and the worker recompute it from the stored review rows and the project,
    /// without the file. Edits to keys outside the file never change it.
    /// </summary>
    internal static class UilmImportFingerprint
    {
        /// <summary>The group of a key in a module the import creates.</summary>
        public static string NewModuleGroup(string moduleName) => "new:" + moduleName;

        /// <summary>The project's languages as the analysis matches cultures: case-insensitively distinct, first spelling kept.</summary>
        public static List<string> ProjectLanguages(IEnumerable<string?> codes)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var code in codes.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c!))
            {
                map.TryAdd(code, code);
            }
            return map.Values.Distinct(StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// The fingerprint. <paramref name="existingModules"/>: each referenced module's id and current name (null when
        /// it no longer exists). <paramref name="newModules"/>: each created module's name and the id of a module that
        /// now has that name (null while the name is free).
        /// </summary>
        public static string Compute(
            IEnumerable<string> projectLanguages,
            IEnumerable<(string Id, string? CurrentName)> existingModules,
            IEnumerable<(string Name, string? TakenById)> newModules,
            IEnumerable<UilmImportFingerprintKey> keys,
            UilmImportXlfSettings? xlf = null)
        {
            var lines = new List<string>
            {
                "L|" + string.Join(',', projectLanguages.OrderBy(l => l, StringComparer.Ordinal)),
            };
            if (xlf is not null)
            {
                // An XLF review applies only with the language and module it was analysed with (spec #416 §6.2, C10).
                // Other reviews have no such line, so their fingerprints are what they were (C20).
                lines.Add($"XLF|{xlf.Language}|{xlf.ModuleId ?? "-"}|{xlf.NewModuleName ?? "-"}");
            }
            // A deleted module gets a line no stored name can produce; a taken new name names its holder.
            lines.AddRange(existingModules.Select(m => m.CurrentName is null ? $"X|{m.Id}" : $"M|{m.CurrentName}|{m.Id}"));
            lines.AddRange(newModules.Select(m => $"M|{m.Name}|{m.TakenById ?? "-"}"));
            lines.AddRange(keys.Select(k => $"K|{k.GroupKey}|{k.KeyName}|{k.ItemId ?? "-"}|{Ticks(k.LastUpdateDate)}"));
            lines.Sort(StringComparer.Ordinal);

            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines))));
        }

        private static string Ticks(DateTime? value)
        {
            if (value is null) return "-";
            var utc = value.Value.Kind == DateTimeKind.Local ? value.Value.ToUniversalTime() : value.Value;
            return utc.Ticks.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>The statuses of the reviewed keys (every row but the blocked ones).</summary>
        internal static readonly string[] ReviewedStatuses = { UilmImportKeyStatus.New, UilmImportKeyStatus.Changed, UilmImportKeyStatus.Unchanged };

        /// <summary>
        /// Recomputes a stored review's fingerprint against the project as it is now, without the file: the project's
        /// languages, the referenced and created modules (one query), then the reviewed rows page by page
        /// (<see cref="UilmImportLimits.LookupChunkSize"/>) with the stored versions of their keys.
        /// </summary>
        public static async Task<string> RecomputeAsync(
            UilmImportReviewDocument review,
            IUilmImportReviewRepository reviewRepository,
            IKeyRepository keyRepository,
            ILanguageManagementService languageService,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(review);
            var languages = await languageService.GetLanguagesAsync().ConfigureAwait(false) ?? new List<Language>();

            var existingIds = review.ExistingModuleIds ?? new List<string>();
            var newNames = (review.NewModules ?? new List<UilmImportReviewNewModuleDocument>()).Select(m => m.ModuleName).ToList();
            var (byId, byName) = await ModulesAsync(existingIds, newNames, keyRepository).ConfigureAwait(false);

            var keys = new List<UilmImportFingerprintKey>(review.Summary.TotalKeys);
            var after = int.MinValue;
            while (true)
            {
                var page = await reviewRepository.GetRowsAfterAsync(review.ItemId, review.AnalysisRunId, ReviewedStatuses, after, UilmImportLimits.LookupChunkSize, identityOnly: true, cancellationToken).ConfigureAwait(false);
                if (page.Count == 0)
                {
                    break;
                }
                after = page[^1].RowIndex;

                await AddPageKeysAsync(page, keys, keyRepository).ConfigureAwait(false);

                if (page.Count < UilmImportLimits.LookupChunkSize)
                {
                    break;
                }
            }

            return Compute(
                ProjectLanguages(languages.Select(l => l?.LanguageCode)),
                existingIds.Select(id => (id, byId.TryGetValue(id, out var m) ? m.ModuleName ?? string.Empty : (string?)null)),
                newNames.Select(name => (name, byName.TryGetValue(name, out var m) ? m.ItemId : (string?)null)),
                keys,
                review.XlfSettings);
        }

        /// <summary>The referenced and created modules of a review (one query), by id and by name; the first of each wins.</summary>
        private static async Task<(Dictionary<string, BlocksLanguageModule> ById, Dictionary<string, BlocksLanguageModule> ByName)> ModulesAsync(
            List<string> existingIds, List<string> newNames, IKeyRepository keyRepository)
        {
            var modules = existingIds.Count + newNames.Count == 0
                ? new List<BlocksLanguageModule>()
                : await keyRepository.GetUilmApplications<BlocksLanguageModule>(m => existingIds.Contains(m.ItemId) || newNames.Contains(m.ModuleName)).ConfigureAwait(false)
                  ?? new List<BlocksLanguageModule>();
            var byId = new Dictionary<string, BlocksLanguageModule>(StringComparer.Ordinal);
            var byName = new Dictionary<string, BlocksLanguageModule>(StringComparer.Ordinal);
            foreach (var module in modules.Where(m => m is not null && !string.IsNullOrEmpty(m.ItemId)))
            {
                byId.TryAdd(module.ItemId, module);
                if (module.ModuleName is not null) byName.TryAdd(module.ModuleName, module);
            }
            return (byId, byName);
        }

        /// <summary>Adds the fingerprint keys of one page of reviewed rows, with the stored versions of their keys.</summary>
        private static async Task AddPageKeysAsync(List<UilmImportReviewKeyDocument> page, List<UilmImportFingerprintKey> keys, IKeyRepository keyRepository)
        {
            var pairs = page.Where(r => r.ModuleId is not null).Select(r => (r.ModuleId!, r.KeyName)).Distinct().ToList();
            var stored = pairs.Count == 0
                ? new List<BlocksLanguageKey>()
                : await keyRepository.GetKeyVersionsForImportAsync(pairs).ConfigureAwait(false) ?? new List<BlocksLanguageKey>();
            var versions = new Dictionary<(string, string), BlocksLanguageKey>();
            foreach (var key in stored.Where(k => k?.ModuleId is not null && k.KeyName is not null))
            {
                versions.TryAdd((key.ModuleId, key.KeyName), key);
            }

            foreach (var row in page)
            {
                if (row.ModuleId is null)
                {
                    keys.Add(new UilmImportFingerprintKey(NewModuleGroup(row.NewModuleName ?? string.Empty), row.KeyName, null, null));
                    continue;
                }
                versions.TryGetValue((row.ModuleId, row.KeyName), out var version);
                keys.Add(new UilmImportFingerprintKey(row.ModuleId, row.KeyName, version?.ItemId, version?.LastUpdateDate));
            }
        }
    }
}
