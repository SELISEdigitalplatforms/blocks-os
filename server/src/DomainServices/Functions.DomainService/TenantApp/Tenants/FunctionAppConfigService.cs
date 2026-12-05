using Functions.DomainService.Nodes;
using Functions.DomainService.Services;
using Functions.DomainService.TenantApp.Logins;
using Functions.DomainService.TenantApp.Monitor;

namespace Functions.DomainService.TenantApp.Tenants
{
    /// <summary>Why a secret is or is not readable (<see cref="ConfigNameStatus.Reason"/>).</summary>
    public static class SecretReason
    {
        public const string Ok = "ok";
        public const string Missing = "missing";
        public const string NotAllowed = "notAllowed";
        public const string Duplicate = "duplicate";
    }

    /// <summary>Whether a name is set; never the value. Reason is only given for secrets (see <see cref="SecretReason"/>).</summary>
    public sealed record ConfigNameStatus(bool Set, string? Reason = null);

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

        /// <summary>
        /// Gives the project its old-function workflow step key (<see cref="ClassicWorkflowSignature.KeyConfig"/>, reserved)
        /// once: a new random key when none or no valid one is stored, else nothing changes. The value never leaves the
        /// server (functions read it as ctx.config); the answer leaves it out like every settings view.
        /// </summary>
        Task<FunctionAppSettingsView> EnsureWorkflowKeyAsync(string tenantId, string? actor, CancellationToken cancellationToken = default);

        /// <summary>Comma lists of names. A secret counts as set only when it is readable (in secretNames) and exactly one vault secret has that name; its reason tells which rule failed.</summary>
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

        public Task<FunctionAppSettingsView> EnsureWorkflowKeyAsync(string tenantId, string? actor, CancellationToken cancellationToken = default)
        {
            FunctionAppTenantIds.Require(tenantId);
            return ChangeAsync(tenantId, ClassicWorkflowSignature.KeyConfig, null, actor, config =>
            {
                if (ClassicWorkflowSignature.KeyOf(config) is not null) return false;
                if (!config.ContainsKey(ClassicWorkflowSignature.KeyConfig) && config.Count >= FunctionAppSettingsService.MaxConfigEntries)
                    throw FunctionAppException.BadRequest($"At most {FunctionAppSettingsService.MaxConfigEntries} config entries.");
                config[ClassicWorkflowSignature.KeyConfig] = ClassicWorkflowSignature.NewKeyText();
                return true;
            }, cancellationToken);
        }

        public async Task<FunctionAppConfigStatus> GetStatusAsync(string tenantId, string? configNames, string? secretNames, CancellationToken cancellationToken = default)
        {
            FunctionAppTenantIds.Require(tenantId);
            var keys = NamesOf(configNames, "names");
            var secrets = NamesOf(secretNames, "secrets");
            var tenant = await _tenants.GetAsync(tenantId, cancellationToken);
            var config = keys.ToDictionary(k => k, k => new ConfigNameStatus(tenant?.Config.ContainsKey(k) == true), StringComparer.Ordinal);

            // Names only, never values: look up every asked name so "missing" and "not allowed" can be told apart.
            var ids = secrets.Count == 0
                ? new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
                : await _secrets.FindIdsByNameAsync(secrets, tenantId, cancellationToken);
            var secretStatus = secrets.ToDictionary(n => n, n => SecretStatus(n, tenant, ids), StringComparer.Ordinal);
            return new FunctionAppConfigStatus(config, secretStatus);
        }

        /// <summary>Same rule as ctx.secrets.get (FunctionRuntimeService.GetSecretAsync): two vault secrets with one name = not readable.</summary>
        private static ConfigNameStatus SecretStatus(string name, FunctionAppTenantEntity? tenant, IReadOnlyDictionary<string, IReadOnlyList<string>> ids)
        {
            var matches = ids.TryGetValue(name, out var found) ? found.Count : 0;
            var allowed = tenant?.SecretNames.Contains(name, StringComparer.Ordinal) == true;
            if (matches == 0) return new ConfigNameStatus(false, SecretReason.Missing);
            if (matches > 1) return new ConfigNameStatus(false, SecretReason.Duplicate);
            return allowed ? new ConfigNameStatus(true, SecretReason.Ok) : new ConfigNameStatus(false, SecretReason.NotAllowed);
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

        /// <summary>A key a user may set or remove: valid and not reserved for Blocks.</summary>
        private static void RequireKey(string key)
        {
            if (!FunctionAppSettingsService.IsName(key)) throw FunctionAppException.BadRequest($"Config key '{key}' is not valid (letters, digits, . _ -; max 128).");
            if (ReservedConfigKeys.IsReserved(key)) throw ReservedConfigKeys.NotChangeable(key);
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
