namespace Blocks.Billing;

/// <summary>
/// The operation codes OS asks billing about (<c>&lt;service&gt;.&lt;thing&gt;.&lt;action&gt;</c>, lower case). OS holds no plan
/// logic: billing's operation rules decide what each one needs (feature, limit, subscription state); an operation without a
/// rule is allowed.
/// </summary>
public static class BillingOperations
{
    /// <summary>An environment added to an existing project. Quantity: the environments added; billing counts the subject's scopes.</summary>
    public const string EnvironmentCreate = "os.environment.create";

    /// <summary>A request that spends AI credits (translation suggestion, regex assistant, workflow AI agent node).</summary>
    public const string AiUse = "os.ai.use";

    /// <summary>A custom domain saved or configured for an environment.</summary>
    public const string DomainConfigure = "os.domain.configure";

    /// <summary>A workflow created (or duplicated) in an environment.</summary>
    public const string WorkflowCreate = "os.workflow.create";

    /// <summary>
    /// People added to a project's team: invited in OS, or made its owner. The users of the project's own applications (the accounts in
    /// its environments' IAM) are not members and are not limited. The code keeps the <c>iam</c> prefix of billing's rule.
    /// </summary>
    public const string MemberAdd = "iam.member.add";

    /// <summary>A data gateway schema defined in an environment.</summary>
    public const string SchemaCreate = "os.schema.create";
}

/// <summary>
/// Billing's answer to "may this project do this operation now" (the driver's <c>GuardDecision</c>, copied so that code
/// without the driver package can read it).
/// </summary>
/// <param name="Allowed">Whether the operation may go on.</param>
/// <param name="Reason"><c>allowed</c>, <c>no_rule</c>, <c>rule_disabled</c>, <c>feature_not_in_plan</c>, <c>plan_limit</c>, <c>subscription_inactive</c> or <c>no_subscription</c>.</param>
/// <param name="Operation">The operation code asked about.</param>
/// <param name="Feature">The catalog feature the rule needs, if any.</param>
/// <param name="Limit">The plan's limit; null when unlimited or not a limit.</param>
/// <param name="Used">What is used already, when the rule has a limit.</param>
/// <param name="Requested">The quantity asked for.</param>
/// <param name="Plan">The subscription's plan code.</param>
/// <param name="PlanName">The plan's name.</param>
/// <param name="SubscriptionStatus">The subscription's status.</param>
/// <param name="Message">The English, user-facing explanation.</param>
/// <param name="UpgradeHint">The code of a higher active plan that allows the operation, if billing knows one.</param>
public sealed record BillingGuardDecision(
    bool Allowed,
    string Reason,
    string Operation,
    string? Feature = null,
    decimal? Limit = null,
    decimal? Used = null,
    decimal? Requested = null,
    string? Plan = null,
    string? PlanName = null,
    string? SubscriptionStatus = null,
    string Message = "",
    string? UpgradeHint = null);

/// <summary>The guard's verdict for the caller: proceed (allowed, or billing could not answer) or deny with billing's decision.</summary>
public sealed class GuardOutcome
{
    private GuardOutcome(bool allowed, BillingGuardDecision? decision)
    {
        IsAllowed = allowed;
        Decision = decision;
    }

    /// <summary>The operation may go on.</summary>
    public static GuardOutcome Proceed { get; } = new(true, null);

    /// <summary>True when the operation may go on: billing allowed it, or could not answer (fail open).</summary>
    public bool IsAllowed { get; }

    /// <summary>True when billing refused the operation; <see cref="Decision"/> says why.</summary>
    public bool IsDenied => !IsAllowed;

    /// <summary>Billing's decision: always set on a denial, set on an allowed answer billing gave, null on fail open.</summary>
    public BillingGuardDecision? Decision { get; }

    /// <summary>An answer billing gave.</summary>
    public static GuardOutcome Allow(BillingGuardDecision decision) => new(true, decision);

    /// <summary>A refusal billing gave.</summary>
    public static GuardOutcome Deny(BillingGuardDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return new(false, decision);
    }
}

/// <summary>
/// The single helper OS calls before a billable or limited operation. It never throws for billing's sake and never takes
/// longer than its timeout (2 s): when billing is not configured, fails, or is slow the operation proceeds and a warning is
/// logged (fail open). Only a denial billing gave stops the operation.
/// </summary>
public interface IBillingGuardClient
{
    /// <summary>Asks billing whether the project <paramref name="tenantGroupId"/> may do <paramref name="operation"/>.</summary>
    /// <param name="tenantGroupId">The project (tenant group) id; billing's subject is <c>ext:&lt;id lower case&gt;</c>.</param>
    /// <param name="operation">The operation code (<see cref="BillingOperations"/>).</param>
    /// <param name="quantity">How much the operation adds (environments, credits, ...).</param>
    /// <param name="current">The current count, only where billing cannot count it itself (rule limit source <c>CALLER_COUNT</c>).</param>
    /// <param name="scopeId">The environment's tenant id when the operation belongs to one environment (billing's scope is its lower-case form).</param>
    /// <param name="cancellationToken">The caller's token; its cancellation is the only exception that leaves this method.</param>
    Task<GuardOutcome> CheckAsync(
        string tenantGroupId,
        string operation,
        decimal quantity = 1,
        decimal? current = null,
        string? scopeId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// As <see cref="CheckAsync"/>, for an operation in the environment (tenant) <paramref name="tenantId"/>: the project is
    /// the tenant's group, and the scope the tenant. A tenant without a group proceeds (logged).
    /// </summary>
    Task<GuardOutcome> CheckTenantAsync(
        string tenantId,
        string operation,
        decimal quantity = 1,
        decimal? current = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// As <see cref="CheckAsync"/>, for a project that does not exist yet: it starts on the default plan, so that plan's limit for
    /// <paramref name="operation"/> decides. No default plan, or no limit in it, proceeds.
    /// </summary>
    Task<GuardOutcome> CheckNewProjectAsync(string operation, decimal quantity = 1, CancellationToken cancellationToken = default);
}

/// <summary>What the guard sends billing.</summary>
/// <param name="TenantGroupId">The project (tenant group) id as OS stores it; the backend turns it into billing's subject reference.</param>
/// <param name="Operation">The operation code.</param>
/// <param name="Quantity">How much the operation adds.</param>
/// <param name="Current">The caller's count, or null.</param>
/// <param name="ScopeId">The environment's tenant id, or null; the backend turns it into billing's scope id.</param>
public sealed record BillingGuardRequest(string TenantGroupId, string Operation, decimal Quantity, decimal? Current, string? ScopeId);

/// <summary>What billing answered: a decision, or why it could not answer.</summary>
public sealed record BillingGuardAnswer(BillingGuardDecision? Decision, string? Failure)
{
    /// <summary>Billing decided.</summary>
    public static BillingGuardAnswer Decided(BillingGuardDecision decision) => new(decision, null);

    /// <summary>Billing could not answer (not registered, refused the call, failed); <paramref name="failure"/> has no secrets.</summary>
    public static BillingGuardAnswer Failed(string failure) => new(null, failure);
}

/// <summary>
/// The call to billing itself, supplied by the hosts that carry the billing driver (the Api and the Worker register it
/// when <c>Billing:Enabled</c> is true). Without one the guard lets everything through.
/// </summary>
public interface IBillingGuardBackend
{
    Task<BillingGuardAnswer> CheckAsync(BillingGuardRequest request, CancellationToken cancellationToken);

    /// <summary>Whether a new project, on the default plan, may start with <paramref name="quantity"/> of what the operation adds.</summary>
    Task<BillingGuardAnswer> CheckNewProjectAsync(string operation, decimal quantity, CancellationToken cancellationToken);

    /// <summary>Records AI credits; null when billing took them, else why not (no secrets).</summary>
    Task<string?> ReportAiUseAsync(BillingAiUsage usage, CancellationToken cancellationToken);
}
