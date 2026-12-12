using System.Text.RegularExpressions;
using Functions.DomainService.TenantApp.Audit;

namespace Functions.DomainService.TenantApp.Tenants
{
    /// <summary>The Function App settings of a project as the UI shows them (names only, never values, no platform names).</summary>
    public sealed record FunctionAppSettingsView(
        string TenantId, long Version,
        IReadOnlyDictionary<string, string> Config, IReadOnlyList<string> SecretNames, IReadOnlyList<string> PausedFunctions,
        string? DeployedCommitId, string? PreviousCommitId,
        bool WebSocketsEnabled = true, bool WorkflowStepEnabled = true, string? LiveDeployId = null);

    /// <summary>
    /// ctx.config, the secrets functions may read, paused functions and the project switches. Every change raises the version and sends a change signal, so running pods read their settings again.
    /// </summary>
    public interface IFunctionAppSettingsService
    {
        Task<FunctionAppSettingsView> GetAsync(string tenantId, CancellationToken cancellationToken = default);
        /// <summary>Applies a change; with <see cref="FunctionAppSettingsChange.ExpectedVersion"/> a newer stored version answers 409 FN_CONFLICT and nothing is written.</summary>
        Task<FunctionAppSettingsView> UpdateAsync(string tenantId, FunctionAppSettingsChange change, string? actor, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionAppSettingsService"/>
    public sealed partial class FunctionAppSettingsService : IFunctionAppSettingsService
    {
        internal const int MaxConfigEntries = 100;
        internal const int MaxConfigValueChars = 4096;
        private const int MaxNames = 200;

        private readonly IFunctionAppTenantRepository _tenants;
        private readonly IFunctionAppChangeSignals _signals;
        private readonly IFunctionAppAuditWriter _audit;

        public FunctionAppSettingsService(IFunctionAppTenantRepository tenants, IFunctionAppChangeSignals signals, IFunctionAppAuditWriter audit)
        {
            _tenants = tenants;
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

            var tenant = await _tenants.UpdateSettingsAsync(tenantId, change, actor, cancellationToken)
                ?? throw FunctionAppException.Conflict("The settings changed since you loaded them; reload and try again.");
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

        /// <summary>What users see (names and config, never secret values).</summary>
        internal static FunctionAppSettingsView View(FunctionAppTenantEntity t) => new(
            t.TenantId, t.Version, t.Config, t.SecretNames, t.PausedFunctions, t.DeployedCommitId, t.PreviousCommitId,
            t.WebSocketsEnabled, t.WorkflowStepEnabled, t.LiveDeployIds.LastOrDefault());
    }
}
