using System.Text.RegularExpressions;
using Functions.DomainService.TenantApp.Logins;
using Functions.DomainService.TenantApp.Monitor;

namespace Functions.DomainService.TenantApp.Tenants
{
    /// <summary>The Function App settings of a project as the UI shows them (names only, never values).</summary>
    public sealed record FunctionAppSettingsView(
        string TenantId, string Namespace, long Version,
        IReadOnlyDictionary<string, string> Config, IReadOnlyList<string> SecretNames, IReadOnlyList<string> PausedFunctions,
        string? DeployedCommitId, string? PreviousCommitId, DateTime? LoginsIssuedAt,
        bool WebSocketsEnabled = true, bool WorkflowStepEnabled = true);

    /// <summary>
    /// ctx.config, the secrets functions may read, paused functions and login rotation. Every change raises the version and sends a change signal, so running pods fetch bootstrap again.
    /// </summary>
    public interface IFunctionAppSettingsService
    {
        Task<FunctionAppSettingsView> GetAsync(string tenantId, CancellationToken cancellationToken = default);
        Task<FunctionAppSettingsView> UpdateAsync(string tenantId, FunctionAppSettingsChange change, string? actor, CancellationToken cancellationToken = default);
        Task RotateLoginsAsync(string tenantId, string? actor, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionAppSettingsService"/>
    public sealed partial class FunctionAppSettingsService : IFunctionAppSettingsService
    {
        internal const int MaxConfigEntries = 100;
        internal const int MaxConfigValueChars = 4096;
        private const int MaxNames = 200;

        private readonly IFunctionAppTenantRepository _tenants;
        private readonly ITenantLoginService _logins;
        private readonly IFunctionAppChangeSignals _signals;
        private readonly IFunctionAppAuditWriter _audit;

        public FunctionAppSettingsService(IFunctionAppTenantRepository tenants, ITenantLoginService logins,
            IFunctionAppChangeSignals signals, IFunctionAppAuditWriter audit)
        {
            _tenants = tenants;
            _logins = logins;
            _signals = signals;
            _audit = audit;
        }

        [GeneratedRegex("^[A-Za-z0-9._-]{1,128}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex NamePattern();

        public async Task<FunctionAppSettingsView> GetAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            FunctionAppTenantIds.Require(tenantId);
            var tenant = await _tenants.GetAsync(tenantId, cancellationToken)
                ?? new FunctionAppTenantEntity { TenantId = tenantId, Namespace = FunctionAppConstants.NamespaceOf(tenantId) };
            return View(tenant);
        }

        public async Task<FunctionAppSettingsView> UpdateAsync(string tenantId, FunctionAppSettingsChange change, string? actor, CancellationToken cancellationToken = default)
        {
            FunctionAppTenantIds.Require(tenantId);
            CheckConfig(change.Config);
            CheckNames(change.SecretNames, "secretNames");
            CheckNames(change.PausedFunctions, "pausedFunctions");

            var tenant = await _tenants.UpdateSettingsAsync(tenantId, change, actor, cancellationToken);
            await _signals.ConfigChangedAsync(tenantId, cancellationToken);
            await _audit.WriteAsync(tenantId, "settings.changed", actor, new Dictionary<string, string>
            {
                ["config"] = (change.Config is not null).ToString(),
                ["secretNames"] = (change.SecretNames is not null).ToString(),
                ["pausedFunctions"] = (change.PausedFunctions is not null).ToString(),
                ["webSocketsEnabled"] = change.WebSocketsEnabled?.ToString() ?? string.Empty,
                ["workflowStepEnabled"] = change.WorkflowStepEnabled?.ToString() ?? string.Empty,
            }, cancellationToken);
            return View(tenant);
        }

        public async Task RotateLoginsAsync(string tenantId, string? actor, CancellationToken cancellationToken = default)
        {
            await _logins.RotateAsync(tenantId, actor, cancellationToken);
            await _audit.WriteAsync(tenantId, "logins.rotated", actor, null, cancellationToken);
        }

        private static void CheckConfig(IReadOnlyDictionary<string, string>? config)
        {
            if (config is null) return;
            if (config.Count > MaxConfigEntries) throw FunctionAppException.BadRequest($"At most {MaxConfigEntries} config entries.");
            foreach (var (key, value) in config)
            {
                if (!IsName(key)) throw FunctionAppException.BadRequest($"Config key '{key}' is not valid (letters, digits, . _ -; max 128).");
                if ((value ?? string.Empty).Length > MaxConfigValueChars) throw FunctionAppException.BadRequest($"Config value of '{key}' is over {MaxConfigValueChars} characters.");
            }
        }

        private static void CheckNames(IReadOnlyList<string>? names, string field)
        {
            if (names is null) return;
            if (names.Count > MaxNames || names.Any(n => !IsName(n))) throw FunctionAppException.BadRequest($"{field} holds at most {MaxNames} valid names.");
        }

        internal static bool IsName(string? name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            try
            {
                return NamePattern().IsMatch(name);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        internal static FunctionAppSettingsView View(FunctionAppTenantEntity t) => new(
            t.TenantId, t.Namespace, t.Version, t.Config, t.SecretNames, t.PausedFunctions, t.DeployedCommitId, t.PreviousCommitId, t.LoginsIssuedAt,
            t.WebSocketsEnabled, t.WorkflowStepEnabled);
    }
}
