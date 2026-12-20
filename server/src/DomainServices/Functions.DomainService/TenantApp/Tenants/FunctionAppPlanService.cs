using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Functions.DomainService.TenantApp.Audit;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace Functions.DomainService.TenantApp.Tenants
{
    /// <summary>Pod size of a plan (Kubernetes quantities, e.g. <c>150m</c>, <c>300Mi</c>).</summary>
    [BsonIgnoreExtraElements]
    public sealed class FunctionAppPlanSize
    {
        [JsonPropertyName("cpuRequest")] public string CpuRequest { get; set; } = string.Empty;
        [JsonPropertyName("cpuLimit")] public string CpuLimit { get; set; } = string.Empty;
        [JsonPropertyName("memoryRequest")] public string MemoryRequest { get; set; } = string.Empty;
        [JsonPropertyName("memoryLimit")] public string MemoryLimit { get; set; } = string.Empty;

        /// <summary>
        /// The pod size the Function BE uses when a plan has none. Mirrors blocks-functions
        /// <c>packages/contracts/src/service-api.ts:126</c> <c>DEFAULT_POD_SIZE</c>; OS has no other source for it.
        /// </summary>
        public static FunctionAppPlanSize Default() => new() { CpuRequest = "120m", CpuLimit = "250m", MemoryRequest = "256Mi", MemoryLimit = "384Mi" };
    }

    /// <summary>
    /// The plan of a tenant's function app (blocks-functions service-api.yaml <c>Plan</c>). OS owns it and stores it on
    /// <c>FunctionAppTenants.Plan</c>; the Function BE reads it from there (read-only).
    /// </summary>
    [BsonIgnoreExtraElements]
    public sealed class FunctionAppPlan
    {
        /// <summary><c>free</c> or <c>subscribed</c>.</summary>
        [JsonPropertyName("plan")] public string Plan { get; set; } = string.Empty;

        /// <summary>1 to 50; free is always 1. Null = the service default.</summary>
        [JsonPropertyName("maxPods"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? MaxPods { get; set; }

        /// <summary>Null = the service default size.</summary>
        [JsonPropertyName("size"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public FunctionAppPlanSize? Size { get; set; }

        /// <summary>
        /// Pod grace period in seconds (<c>Plan.GraceSeconds</c>), set by hand in the database only (no API or UI). Kept
        /// exactly as stored (any BSON value: a wrong hand-set type never breaks reading the record); the Function BE
        /// checks it. Null = not set.
        /// </summary>
        [JsonIgnore, BsonIgnoreIfNull] public BsonValue? GraceSeconds { get; set; }

        /// <summary>
        /// Scaling of a subscribed plan (<c>Plan.Scale</c>: MinPods, MaxPods, CpuPercent, ScaleUpPods, ScaleUpSeconds,
        /// ScaleDownPods, ScaleDownSeconds, CalmSeconds), set by hand in the database only. Kept exactly as stored.
        /// </summary>
        [JsonIgnore, BsonIgnoreIfNull] public BsonValue? Scale { get; set; }

        /// <summary>Max pods of a subscribed plan that has none. Mirrors blocks-functions <c>service-api.ts:152</c> <c>DEFAULT_SUBSCRIBED_MAX_PODS</c>.</summary>
        public const int DefaultSubscribedMaxPods = 3;

        /// <summary>
        /// The plan of a project that has none: free, one pod, the default size. Mirrors blocks-functions
        /// <c>service-api.ts:253</c> <c>DEFAULT_PLAN</c>.
        /// </summary>
        public static FunctionAppPlan Default() => new() { Plan = FunctionAppPlanService.Free, MaxPods = 1, Size = FunctionAppPlanSize.Default() };
    }

    /// <summary>Reads and changes the tenant's plan (who may: <c>blocks-logic::function::manage</c>, as before).</summary>
    public interface IFunctionAppPlanService
    {
        Task<FunctionAppPlan?> GetAsync(string tenantId, CancellationToken cancellationToken = default);

        /// <summary>Checks and stores the plan. 400 for a plan that is not valid.</summary>
        Task<FunctionAppPlan> SetAsync(string tenantId, string? actor, FunctionAppPlan? plan, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionAppPlanService"/>
    public sealed partial class FunctionAppPlanService(
        IFunctionAppTenantRepository tenants, IFunctionAppAuditWriter audit) : IFunctionAppPlanService
    {
        public const string Free = "free";
        public const string Subscribed = "subscribed";
        public const int MaxPods = 50;

        [GeneratedRegex("^[0-9]{1,6}m$|^[0-9]{1,3}(\\.[0-9]{1,3})?$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex CpuPattern();

        [GeneratedRegex("^[0-9]{1,6}(Mi|Gi)$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex MemoryPattern();

        public async Task<FunctionAppPlan?> GetAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            FunctionAppTenantIds.Require(tenantId);
            return (await tenants.GetAsync(tenantId, cancellationToken))?.Plan;
        }

        public async Task<FunctionAppPlan> SetAsync(string tenantId, string? actor, FunctionAppPlan? plan, CancellationToken cancellationToken = default)
        {
            FunctionAppTenantIds.Require(tenantId);
            var clean = Clean(plan);
            await tenants.SetPlanAsync(tenantId, clean, actor, cancellationToken);
            await audit.WriteAsync(tenantId, "plan.changed", actor, new Dictionary<string, string>
            {
                ["plan"] = clean.Plan,
                ["maxPods"] = clean.MaxPods?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
            }, cancellationToken);
            return clean;
        }

        /// <summary>The plan as stored: free gets one pod; anything else out of range is refused.</summary>
        internal static FunctionAppPlan Clean(FunctionAppPlan? plan)
        {
            if (plan is null || plan.Plan is not (Free or Subscribed)) throw FunctionAppException.BadRequest("plan is free or subscribed.");
            if (plan.MaxPods is { } pods && (pods < 1 || pods > MaxPods)) throw FunctionAppException.BadRequest($"maxPods is 1 to {MaxPods}.");
            if (plan.Size is { } size && !(IsCpu(size.CpuRequest) && IsCpu(size.CpuLimit) && IsMemory(size.MemoryRequest) && IsMemory(size.MemoryLimit)))
                throw FunctionAppException.BadRequest("size needs cpuRequest, cpuLimit (e.g. 150m) and memoryRequest, memoryLimit (e.g. 300Mi).");
            return new FunctionAppPlan
            {
                Plan = plan.Plan,
                MaxPods = plan.Plan == Free ? 1 : plan.MaxPods,
                Size = plan.Size is null ? null : new FunctionAppPlanSize
                {
                    CpuRequest = plan.Size.CpuRequest, CpuLimit = plan.Size.CpuLimit,
                    MemoryRequest = plan.Size.MemoryRequest, MemoryLimit = plan.Size.MemoryLimit,
                },
            };
        }

        private static bool IsCpu(string? value) => Matches(CpuPattern(), value);

        private static bool IsMemory(string? value) => Matches(MemoryPattern(), value);

        private static bool Matches(Regex pattern, string? value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            try
            {
                return pattern.IsMatch(value);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }
    }
}
