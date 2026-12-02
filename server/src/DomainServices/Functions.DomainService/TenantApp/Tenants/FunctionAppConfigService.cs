using Functions.DomainService.Services;
using Functions.DomainService.TenantApp.Logins;
using Functions.DomainService.TenantApp.Monitor;

namespace Functions.DomainService.TenantApp.Tenants
{
    /// <summary>Whether a name is set; never the value.</summary>
    public sealed record ConfigNameStatus(bool Set);

    /// <summary>Per config key and per secret name: set or not.</summary>
    public sealed record FunctionAppConfigStatus(IReadOnlyDictionary<string, ConfigNameStatus> Config, IReadOnlyDictionary<string, ConfigNameStatus> Secrets);

    /// <summary>
    /// One ctx.config entry at a time (set or remove) without overwriting other changes, and which config keys and
    /// secrets a function can really read. Every change raises the settings version and sends a change signal.
    /// </summary>
    public interface IFunctionAppConfigService
    {
        Task<FunctionAppSettingsView> SetAsync(string tenantId, string key, string? value, long? expectedVersion, string? actor, CancellationToken cancellationToken = default);
        Task<FunctionAppSettingsView> RemoveAsync(string tenantId, string key, long? expectedVersion, string? actor, CancellationToken cancellationToken = default);

        /// <summary>Comma lists of names. A secret counts as set only when it is readable (in secretNames) and exactly one vault secret has that name.</summary>
        Task<FunctionAppConfigStatus> GetStatusAsync(string tenantId, string? configNames, string? secretNames, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionAppConfigService"/>
    public sealed class FunctionAppConfigService : IFunctionAppConfigService
    {
        public const int MaxStatusNames = 100;
        private const int MaxTries = 3;

        private readonly IFunctionAppTenantRepository _tenants;
        private readonly ISecretResolver _secrets;
        private readonly IFunctionAppChangeSignals _signals;
        private readonly IFunctionAppAuditWriter _audit;

        public FunctionAppConfigService(IFunctionAppTenantRepository tenants, ISecretResolver secrets, IFunctionAppChangeSignals signals, IFunctionAppAuditWriter audit)
        {
            _tenants = tenants;
            _secrets = secrets;
            _signals = signals;
            _audit = audit;
        }

        public Task<FunctionAppSettingsView> SetAsync(string tenantId, string key, string? value, long? expectedVersion, string? actor, CancellationToken cancellationToken = default)
        {
            FunctionAppTenantIds.Require(tenantId);
            RequireKey(key);
            var text = value ?? string.Empty;
            if (text.Length > FunctionAppSettingsService.MaxConfigValueChars)
                throw FunctionAppException.BadRequest($"A config value is at most {FunctionAppSettingsService.MaxConfigValueChars} characters.");
            return ChangeAsync(tenantId, key, expectedVersion, actor, config =>
            {
                if (!config.ContainsKey(key) && config.Count >= FunctionAppSettingsService.MaxConfigEntries)
                    throw FunctionAppException.BadRequest($"At most {FunctionAppSettingsService.MaxConfigEntries} config entries.");
                config[key] = text;
                return true;
            }, cancellationToken);
        }

        public Task<FunctionAppSettingsView> RemoveAsync(string tenantId, string key, long? expectedVersion, string? actor, CancellationToken cancellationToken = default)
        {
            FunctionAppTenantIds.Require(tenantId);
            RequireKey(key);
            return ChangeAsync(tenantId, key, expectedVersion, actor, config => config.Remove(key), cancellationToken);
        }

        public async Task<FunctionAppConfigStatus> GetStatusAsync(string tenantId, string? configNames, string? secretNames, CancellationToken cancellationToken = default)
        {
            FunctionAppTenantIds.Require(tenantId);
            var keys = NamesOf(configNames, "names");
            var secrets = NamesOf(secretNames, "secrets");
            var tenant = await _tenants.GetAsync(tenantId, cancellationToken);
            var config = keys.ToDictionary(k => k, k => new ConfigNameStatus(tenant?.Config.ContainsKey(k) == true), StringComparer.Ordinal);

            var readable = secrets.Where(n => tenant?.SecretNames.Contains(n, StringComparer.Ordinal) == true).ToList();
            var ids = readable.Count == 0
                ? new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
                : await _secrets.FindIdsByNameAsync(readable, tenantId, cancellationToken);
            // Same rule as ctx.secrets.get (FunctionRuntimeService.GetSecretAsync): two vault secrets with one name = not readable.
            var secretStatus = secrets.ToDictionary(n => n,
                n => new ConfigNameStatus(readable.Contains(n) && ids.TryGetValue(n, out var matches) && matches.Count == 1), StringComparer.Ordinal);
            return new FunctionAppConfigStatus(config, secretStatus);
        }

        /// <summary>Read, change, compare-and-swap on the version. No expected version: retried when another change won.</summary>
        private async Task<FunctionAppSettingsView> ChangeAsync(
            string tenantId, string key, long? expectedVersion, string? actor, Func<Dictionary<string, string>, bool> change, CancellationToken cancellationToken)
        {
            for (var attempt = 1; attempt <= MaxTries; attempt++)
            {
                var tenant = await _tenants.GetAsync(tenantId, cancellationToken)
                    ?? new FunctionAppTenantEntity { TenantId = tenantId, Namespace = FunctionAppConstants.NamespaceOf(tenantId) };
                if (expectedVersion is { } expected && tenant.Version != expected) throw Stale();
                var config = new Dictionary<string, string>(tenant.Config, StringComparer.Ordinal);
                if (!change(config)) return FunctionAppSettingsService.View(tenant);

                var saved = await _tenants.ReplaceConfigAsync(tenantId, config, tenant.Version, actor, cancellationToken);
                if (saved is not null)
                {
                    await _signals.ConfigChangedAsync(tenantId, cancellationToken);
                    await _audit.WriteAsync(tenantId, "config.changed", actor, new Dictionary<string, string> { ["key"] = key }, cancellationToken);
                    return FunctionAppSettingsService.View(saved);
                }
                if (expectedVersion is not null) throw Stale();
            }
            throw Stale();
        }

        private static void RequireKey(string key)
        {
            if (!FunctionAppSettingsService.IsName(key)) throw FunctionAppException.BadRequest($"Config key '{key}' is not valid (letters, digits, . _ -; max 128).");
        }

        private static List<string> NamesOf(string? list, string field)
        {
            var names = (list ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).ToList();
            if (names.Count > MaxStatusNames || names.Any(n => !FunctionAppSettingsService.IsName(n)))
                throw FunctionAppException.BadRequest($"{field} holds at most {MaxStatusNames} valid names.");
            return names;
        }

        private static FunctionAppException Stale() => FunctionAppException.Conflict("The settings changed since you loaded them; reload and try again.");
    }
}
