using System.Globalization;
using System.Text.Json;
using Billing.Core.Catalog;
using Blocks.Billing;
using BillingDriver;
using Identifier.DomainService.Projects;

namespace Api.Composition.BillingGuard;

/// <summary>
/// The guard's call to billing over the in-process billing driver (<c>IBillingDriverService.Guard</c>), in the workspace
/// <c>Billing:Workspace</c> (<c>live</c> unless set). The project is billing's subject <c>ext:&lt;tenant group id&gt;</c> and an
/// environment its scope (<see cref="ProjectBillingIds"/>). The driver is scoped and the guard a singleton, so each call has a
/// scope of its own. Registered by the Api and the Worker (one source, linked into the Worker) when <c>Billing:Enabled</c> is
/// set; a driver refusal or a missing driver is a failure, which the guard lets through (fail open).
/// </summary>
internal sealed class DriverBillingGuardBackend(IServiceScopeFactory scopeFactory, IConfiguration configuration) : IBillingGuardBackend
{
    public const string WorkspaceKey = "Billing:Workspace";

    public async Task<BillingGuardAnswer> CheckAsync(BillingGuardRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var scope = scopeFactory.CreateAsyncScope();
        await using var _ = scope.ConfigureAwait(false);
        var billing = scope.ServiceProvider.GetService<IBillingDriverService>();
        if (billing is null) return BillingGuardAnswer.Failed("the billing driver is not registered");

        var context = Context();
        var check = new GuardCheck(
            ProjectBillingIds.SubjectRef(request.TenantGroupId),
            request.Operation,
            request.Quantity,
            request.Current,
            request.ScopeId is null ? null : ProjectBillingIds.Scope(request.ScopeId));

        var response = await billing.Guard.CheckAsync(context, check, cancellationToken).ConfigureAwait(false);
        if (response is not { IsSuccess: true, Data: { } decision })
        {
            return BillingGuardAnswer.Failed($"billing answered {(int)response.StatusCode} {response.Error}".TrimEnd());
        }

        return BillingGuardAnswer.Decided(Map(decision));
    }

    /// <summary>
    /// The new project has no subject yet, so the rule is read by asking for a subject that cannot exist (the answer names the
    /// rule's feature), and the limit is the default plan's value of that feature.
    /// </summary>
    public async Task<BillingGuardAnswer> CheckNewProjectAsync(string operation, decimal quantity, CancellationToken cancellationToken)
    {
        var scope = scopeFactory.CreateAsyncScope();
        await using var _ = scope.ConfigureAwait(false);
        var billing = scope.ServiceProvider.GetService<IBillingDriverService>();
        if (billing is null) return BillingGuardAnswer.Failed("the billing driver is not registered");

        var context = Context();
        var rule = await billing.Guard.CheckAsync(context, new GuardCheck(NewProjectSubject, operation, quantity), cancellationToken).ConfigureAwait(false);
        if (rule is not { IsSuccess: true, Data: { } ruled }) return Failure(rule);
        if (ruled.Reason is GuardDecisionReasons.NoRule or GuardDecisionReasons.RuleDisabled || ruled.Feature is not { Length: > 0 } feature)
            return Allowed(operation, ruled.Reason);

        var plans = await billing.Catalog.Plans.ListAsync(context, new CatalogListQuery { Status = "ACTIVE", Limit = MaxPlans }, cancellationToken).ConfigureAwait(false);
        if (plans is not { IsSuccess: true, Data: { } listed }) return Failure(plans);

        // One default plan per product line; the project gets them all, so the most generous one counts.
        (Plan Plan, decimal Limit)? best = null;
        foreach (var plan in listed.Items.Where(p => p.IsDefault && p.Plan.ActiveVersion is not null).Select(p => p.Plan))
        {
            var version = await billing.Catalog.Plans.GetVersionAsync(context, plan.Code, plan.ActiveVersion!.Value, cancellationToken).ConfigureAwait(false);
            if (version is not { IsSuccess: true, Data: { } active }) return Failure(version);
            var value = active.Entitlements.FirstOrDefault(e => e.Feature == feature)?.Value;
            if (value is null) continue;
            if (value.Unlimited == true || value.Number is not { } number) return Allowed(operation, GuardDecisionReasons.Allowed);
            if (best is null || number > best.Value.Limit) best = (plan, number);
        }

        if (best is not { } found || quantity <= found.Limit) return Allowed(operation, GuardDecisionReasons.Allowed);
        var name = string.IsNullOrWhiteSpace(found.Plan.Name) ? found.Plan.Code : found.Plan.Name;
        var limit = found.Limit.ToString("0.######", CultureInfo.InvariantCulture);
        var unit = found.Limit == 1 && feature.EndsWith('s') ? feature[..^1] : feature;
        return BillingGuardAnswer.Decided(new BillingGuardDecision(
            false, GuardDecisionReasons.PlanLimit, operation, feature, found.Limit, 0, quantity, found.Plan.Code, name, null,
            $"New projects start on the {name} plan, which allows {limit} {unit}. Create the project with {limit}, then contact us for a bigger plan to add more."));
    }

    public async Task<string?> ReportAiUseAsync(BillingAiUsage usage, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(usage);
        var scope = scopeFactory.CreateAsyncScope();
        await using var _ = scope.ConfigureAwait(false);
        var billing = scope.ServiceProvider.GetService<IBillingDriverService>();
        if (billing is null) return "the billing driver is not registered";

        var used = new UsageEventInput(
            usage.EventId, AiEventCode, ProjectBillingIds.SubjectRef(usage.TenantGroupId), ProjectBillingIds.Scope(usage.TenantId), DateTimeOffset.UtcNow,
            new Dictionary<string, JsonElement>
            {
                ["credits"] = JsonSerializer.SerializeToElement(usage.Credits),
                // The meter splits by model; OS's own AI is one kind.
                ["model"] = JsonSerializer.SerializeToElement(AiModel),
            },
            usage.Source);
        var response = await billing.Usage.IngestAsync(Context(), new UsageIngestRequest([used]), cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccess) return $"billing answered {(int)response.StatusCode} {response.Error}".TrimEnd();
        return response.Data?.Results is [{ Status: Billing.Core.Usage.IngestStatus.Rejected or Billing.Core.Usage.IngestStatus.Unattributed } refused, ..]
            ? $"{refused.Status} {refused.Reason}".TrimEnd()
            : null;
    }

    /// <summary>The event code and properties of billing's <c>ai-credits</c> meter (SUM of <c>credits</c>, by <c>model</c>).</summary>
    public const string AiEventCode = "ai.completion";
    public const string AiModel = "standard";
    private const string NewProjectSubject = "ext:new-project";
    private const int MaxPlans = 100;

    private BillingCallContext Context()
    {
        var workspace = configuration[WorkspaceKey];
        return new BillingCallContext(string.IsNullOrWhiteSpace(workspace) ? "live" : workspace.Trim());
    }

    private static BillingGuardAnswer Failure(BillingDriverResponse response) =>
        BillingGuardAnswer.Failed($"billing answered {(int)response.StatusCode} {response.Error}".TrimEnd());

    private static BillingGuardAnswer Allowed(string operation, string reason) =>
        BillingGuardAnswer.Decided(new BillingGuardDecision(true, reason, operation));

    internal static BillingGuardDecision Map(GuardDecision decision) => new(
        decision.Allowed,
        decision.Reason,
        decision.Operation,
        decision.Feature,
        decision.Limit,
        decision.Used,
        decision.Requested,
        decision.Plan,
        decision.PlanName,
        decision.SubscriptionStatus,
        decision.Message ?? string.Empty,
        decision.UpgradeHint);
}
