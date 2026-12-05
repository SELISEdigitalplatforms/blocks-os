namespace Functions.DomainService.TenantApp.Tenants
{
    /// <summary>
    /// ctx.config keys that Blocks keeps for itself (prefix <see cref="Prefix"/>, e.g. the migrated old functions' workflow
    /// step key). Functions read them as usual, but users never see their values and cannot set, change or remove them:
    /// only Blocks writes them (<see cref="IFunctionAppConfigService.EnsureWorkflowKeyAsync"/>).
    /// </summary>
    public static class ReservedConfigKeys
    {
        public const string Prefix = "classic.";

        public static bool IsReserved(string? key) => key?.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) == true;

        /// <summary>The config as users may see it: without the reserved keys.</summary>
        public static IReadOnlyDictionary<string, string> Visible(IReadOnlyDictionary<string, string> config)
            => config.Where(entry => !IsReserved(entry.Key)).ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);

        /// <summary>A user's whole new config with the stored reserved keys kept (a user save never drops them).</summary>
        public static Dictionary<string, string> WithStoredReserved(IReadOnlyDictionary<string, string> userConfig, IReadOnlyDictionary<string, string> stored)
        {
            var merged = new Dictionary<string, string>(userConfig, StringComparer.Ordinal);
            foreach (var (key, value) in stored)
            {
                if (IsReserved(key)) merged[key] = value;
            }
            return merged;
        }

        public static FunctionAppException NotChangeable(string key)
            => FunctionAppException.BadRequest($"Config key '{key}' is kept by Blocks (keys starting with '{Prefix}'); it cannot be set, changed or removed.");
    }
}
