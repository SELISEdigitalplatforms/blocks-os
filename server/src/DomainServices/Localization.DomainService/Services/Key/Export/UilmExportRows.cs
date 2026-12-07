using Localization.DomainService.Repositories;
using Localization.DomainService.Shared.Entities;

namespace Localization.DomainService.Services
{
    /// <summary>A key with the name of its module (null when the module is unknown).</summary>
    public sealed record UilmExportRow(BlocksLanguageKey Key, string? ModuleName);

    /// <summary>The rows and language columns every export format shares, in their deterministic order.</summary>
    public static class UilmExportRows
    {
        /// <summary>
        /// The keys ordered by module name, then key name, then item id (ordinal), so two exports of unchanged data
        /// write the same rows in the same order.
        /// </summary>
        public static List<UilmExportRow> Order(IEnumerable<BlocksLanguageKey> resourceKeys, IEnumerable<BlocksLanguageModule> applications)
        {
            var moduleNames = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var application in applications ?? [])
            {
                if (application?.ItemId != null)
                {
                    moduleNames.TryAdd(application.ItemId, application.ModuleName);
                }
            }

            return (resourceKeys ?? [])
                .Where(k => k != null)
                .Select(k => new UilmExportRow(k, k.ModuleId != null && moduleNames.TryGetValue(k.ModuleId, out var name) ? name : null))
                .OrderBy(r => r.ModuleName ?? string.Empty, StringComparer.Ordinal)
                .ThenBy(r => r.Key.KeyName ?? string.Empty, StringComparer.Ordinal)
                .ThenBy(r => r.Key.ItemId ?? string.Empty, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>The language codes to write, distinct and in ordinal order; never the <c>type</c> pseudo-culture.</summary>
        public static List<string> LanguageCodes(IEnumerable<BlocksLanguage> languages) =>
            (languages ?? [])
                .Select(x => x?.LanguageCode)
                .OfType<string>()
                .Where(x => x.Length > 0 && !IsTypeCulture(x))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(x => x, StringComparer.Ordinal)
                .ToList();

        /// <summary>The <c>type</c> pseudo-culture, which is never exported.</summary>
        public static bool IsTypeCulture(string? culture) =>
            string.Equals(culture, "type", StringComparison.OrdinalIgnoreCase);
    }
}
