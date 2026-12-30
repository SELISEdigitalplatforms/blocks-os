using System.Net;
using Billing.Core.Accounts;
using Billing.Core.Catalog;
using Billing.Core.Subjects;
using Billing.Core.Subscriptions;
using Billing.Core.Subscriptions.Lifecycle;
using BillingDriver;
using Blocks.Billing;
using Identifier.DomainService.Projects;
using TermsChange = BillingDriver.TermsChange;

namespace Os.Worker;

/// <summary>
/// The project setup's billing hook (<see cref="IProjectBilling"/>) over the in-process billing driver. For a project (tenant
/// group) it ensures, in the workspace <c>Billing:Workspace</c> (<c>live</c> unless set):
/// <list type="number">
/// <item>an account, external id <c>project-&lt;tenantGroupId&gt;</c>, named after the project, with the project owner as its OWNER
/// member: the member is the owner's user id (OS's source of truth); the owner's e-mail, when known, is the member's e-mail and the
/// account's billing e-mail (without one the account gets no billing mail until an address is added). The account pays offline
/// (<see cref="CollectionMode.Offline"/>): it is invoiced, needs no payment method, and its plan is changed later by the billing
/// team. The team can set an account to online in the billing console;</item>
/// <item>a subject, external id the tenant group id, in that account, with one scope per environment (scope id the tenant id in
/// lower case, production for <c>prod</c>), created with <c>autoSubscribe</c> so it gets the catalog's default plan;</item>
/// <item>when the subject is created here and the project was created with a plan of its own (<see cref="ProjectBillingInfo.PlanCode"/>),
/// that plan: the default-plan subscription of the plan's product line is changed to it at once, or, when the line has none, a
/// subscription to it is created. A plan that bills something now is started only for an online account with a payment method. For any
/// other account, so for every new project (they are offline), the project stays on the default plan until the billing team changes it:
/// otherwise anyone could use a paid plan without paying.
/// A plan that is unknown, not active, custom (contact sales), not offered to the account or refused leaves the project on the default plan, with a warning;</item>
/// <item>on a later call (an environment added), the scopes the subject does not have yet.</item>
/// </list>
/// Idempotent: each create runs under a key derived from the tenant group id (or scope id), an existing account or subject is
/// used as it is, and "already exists" (a concurrent run, or a replay under another body) is answered by reading it again.
/// The driver is scoped and the project service that calls this is a singleton, so each call has a scope of its own. Nothing
/// is thrown: a refusal or failure is logged as a warning and the project setup goes on.
/// </summary>
internal sealed partial class ProjectBillingAdapter(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<ProjectBillingAdapter> logger) : IProjectBilling
{
    public const string WorkspaceKey = "Billing:Workspace";
    private const int _maxName = 500;

    private static readonly HashSet<SubscriptionStatus> _over =
        [SubscriptionStatus.Cancelled, SubscriptionStatus.Aborted, SubscriptionStatus.Ended];

    public async Task ProjectConfiguredAsync(ProjectBillingInfo project, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        try
        {
            var scope = scopeFactory.CreateAsyncScope();
            await using var _ = scope.ConfigureAwait(false);
            var billing = scope.ServiceProvider.GetService<IBillingDriverService>();
            if (billing is null)
            {
                LogNotRegistered(logger, project.TenantGroupId);
                return;
            }

            var workspace = configuration[WorkspaceKey];
            var context = new BillingCallContext(string.IsNullOrWhiteSpace(workspace) ? "live" : workspace.Trim());

            var account = await EnsureAccountAsync(billing, context, project, cancellationToken).ConfigureAwait(false);
            if (account is null) return;

            await EnsureSubjectAsync(billing, context, project, account, cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The project setup must never fail because of billing: any failure is logged and ignored.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            LogFailed(logger, ex, project.TenantGroupId);
        }
    }

    private async Task<Account?> EnsureAccountAsync(
        IBillingDriverService billing, BillingCallContext context, ProjectBillingInfo project, CancellationToken cancellationToken)
    {
        var externalId = ProjectBillingIds.AccountExternalId(project.TenantGroupId);
        var existing = await billing.Accounts.GetByExternalIdAsync(context, externalId, cancellationToken).ConfigureAwait(false);
        if (existing is { IsSuccess: true, Data: { } found }) return found;
        if (existing.StatusCode != HttpStatusCode.NotFound)
        {
            Refused("read the account of", project, existing);
            return null;
        }

        if (string.IsNullOrWhiteSpace(project.OwnerUserId))
        {
            LogNoOwner(logger, project.TenantGroupId);
            return null;
        }

        var email = string.IsNullOrWhiteSpace(project.OwnerEmail) ? null : project.OwnerEmail.Trim();
        if (email is null) LogNoOwnerEmail(logger, project.TenantGroupId);

        var account = new Account
        {
            ExternalId = externalId,
            Type = AccountType.Company,
            Name = Truncate(project.Name),
            BillingEmail = email,
            CollectionMode = CollectionMode.Offline,
            Members = [new AccountMember { IdentityId = project.OwnerUserId, Email = email ?? string.Empty, Role = AccountRole.Owner }],
        };
        var created = await billing.Accounts.CreateAsync(context.WithKey("os-account-" + externalId), account, cancellationToken).ConfigureAwait(false);
        if (created is { IsSuccess: true, Data: { } account1 }) return account1;

        // Created meanwhile, or created earlier under the same key with another body (the project was renamed): read it.
        var again = await billing.Accounts.GetByExternalIdAsync(context, externalId, cancellationToken).ConfigureAwait(false);
        if (again is { IsSuccess: true, Data: { } account2 }) return account2;

        Refused("create the account of", project, created);
        return null;
    }

    private async Task EnsureSubjectAsync(
        IBillingDriverService billing, BillingCallContext context, ProjectBillingInfo project, Account account, CancellationToken cancellationToken)
    {
        var subjectRef = ProjectBillingIds.SubjectRef(project.TenantGroupId);
        var scopes = project.Environments
            .Select(e => new Scope
            {
                ScopeId = ProjectBillingIds.Scope(e.TenantId),
                Label = string.IsNullOrWhiteSpace(e.Environment) ? e.TenantId : e.Environment,
                Kind = e.IsProduction ? ScopeKind.Production : ScopeKind.NonProduction,
            })
            .DistinctBy(s => s.ScopeId)
            .ToList();

        var existing = await billing.Subjects.GetAsync(context, subjectRef, cancellationToken).ConfigureAwait(false);
        if (existing.StatusCode == HttpStatusCode.NotFound)
        {
            var subject = new Subject
            {
                ExternalId = ProjectBillingIds.SubjectExternalId(project.TenantGroupId),
                Name = Truncate(project.Name),
                AccountId = account.Id,
                Scopes = scopes,
            };
            var created = await billing.Subjects.CreateAsync(
                context.WithKey("os-subject-" + subject.ExternalId), subject, autoSubscribe: true, cancellationToken).ConfigureAwait(false);
            if (created is { IsSuccess: true, Data: { } result })
            {
                if (result.Warnings.Count > 0)
                {
                    LogNotSubscribed(logger, project.TenantGroupId, string.Join("; ", result.Warnings.Select(w => w.ToString())));
                }

                // Only the subject's first subscription takes the chosen plan: a subject found here (a later environment,
                // a concurrent run) keeps whatever it is on.
                if (ProjectBillingIds.PlanCode(project.PlanCode) is { } planCode)
                {
                    await StartChosenPlanAsync(billing, context, project, account, result.Subject.Id, planCode, cancellationToken).ConfigureAwait(false);
                }

                return;
            }

            // Created meanwhile, or created earlier under the same key with fewer environments: add the missing scopes below.
            existing = await billing.Subjects.GetAsync(context, subjectRef, cancellationToken).ConfigureAwait(false);
            if (existing is not { IsSuccess: true })
            {
                Refused("create the subject of", project, created);
                return;
            }
        }

        if (existing is not { IsSuccess: true, Data: { } current })
        {
            Refused("read the subject of", project, existing);
            return;
        }

        foreach (var scope in scopes.Where(s => current.Scopes.All(c => c.ScopeId != s.ScopeId)))
        {
            var added = await billing.Subjects.AddScopeAsync(context.WithKey("os-scope-" + scope.ScopeId), current.Id, scope, cancellationToken).ConfigureAwait(false);
            if (!added.IsSuccess && added.StatusCode != HttpStatusCode.Conflict)
            {
                Refused($"add the scope {scope.ScopeId} to the subject of", project, added);
            }
        }
    }

    /// <summary>
    /// Puts the new subject on the plan the creator chose. The subject was created with <c>autoSubscribe</c>, so it already
    /// has the default plan of every product line; the subscription in the chosen plan's line is changed to it at once
    /// (<c>Subscriptions.ChangePlanAsync</c>, timing immediate), unless the change bills something now and is not charged at once
    /// (<see cref="CannotBeCharged"/>): that plan waits for the billing team, or for the owner's checkout when the account is online. When that line has no live subscription (no default plan),
    /// one is created on the plan's active version and first option (<c>Subscriptions.CreateAsync</c>). Any refusal leaves the
    /// subject as auto-subscribe left it (the default plan) and is logged.
    /// </summary>
    private async Task StartChosenPlanAsync(
        IBillingDriverService billing, BillingCallContext context, ProjectBillingInfo project, Account account, string subjectId, string planCode,
        CancellationToken cancellationToken)
    {
        var found = await billing.Catalog.Plans.GetAsync(context, planCode, cancellationToken).ConfigureAwait(false);
        if (found is not { IsSuccess: true, Data: { } entry })
        {
            LogPlanNotStarted(logger, planCode, project.TenantGroupId, $"the plan could not be read ({(int)found.StatusCode} {found.Error})");
            return;
        }

        var plan = entry.Plan;
        if (plan.Status != PlanStatus.Active || plan.ActiveVersion is null)
        {
            LogPlanNotStarted(logger, planCode, project.TenantGroupId, "the plan has no active version");
            return;
        }

        if (plan.Type == PlanType.Custom)
        {
            LogPlanNotStarted(logger, planCode, project.TenantGroupId, "the plan is custom (contact sales)");
            return;
        }

        if (!BillingPlanEligibility.Allows(
                plan.Eligibility.Countries, plan.Eligibility.AccountProperties, account.BillingAddress?.Country, account.CustomProperties))
        {
            LogPlanNotStarted(logger, planCode, project.TenantGroupId, "the plan is not offered to this account (its eligibility)");
            return;
        }

        var listed = await billing.Subscriptions.ListAsync(
            context, new SubscriptionListQuery { Subject = subjectId }, cancellationToken).ConfigureAwait(false);
        if (!listed.IsSuccess)
        {
            LogPlanNotStarted(logger, planCode, project.TenantGroupId, $"the subscriptions could not be read ({(int)listed.StatusCode} {listed.Error})");
            return;
        }

        var key = "os-subscription-" + ProjectBillingIds.SubjectExternalId(project.TenantGroupId);
        var current = (listed.Data?.Items ?? [])
            .FirstOrDefault(s => s.ProductLine == plan.ProductLine && !_over.Contains(s.Status));
        if (current is not null)
        {
            if (current.Plan == plan.Code) return;

            var change = new ChangePlanRequest { Plan = plan.Code, Timing = ChangeTiming.Immediate };
            if (CannotBeCharged(account))
            {
                var priced = await billing.Subscriptions.ChangePlanAsync(context, current.Id, change, preview: true, ifMatch: null, cancellationToken).ConfigureAwait(false);
                if (!priced.IsSuccess)
                {
                    LogPlanNotStarted(logger, planCode, project.TenantGroupId,
                        $"billing could not price the plan change ({(int)priced.StatusCode} {priced.Error} {priced.Message})");
                    return;
                }

                if (BillsNow(priced.Data))
                {
                    LogPlanWaits(logger, planCode, project.TenantGroupId);
                    return;
                }
            }

            var changed = await billing.Subscriptions.ChangePlanAsync(
                context.WithKey(key + "-" + plan.Code), current.Id, change, preview: false, ifMatch: null, cancellationToken).ConfigureAwait(false);
            if (!changed.IsSuccess)
            {
                LogPlanNotStarted(logger, planCode, project.TenantGroupId,
                    $"billing refused the plan change ({(int)changed.StatusCode} {changed.Error} {changed.Message})");
            }

            return;
        }

        // Nothing to price a change from here, so only a free plan starts without a payment.
        if (plan.Type != PlanType.Free && CannotBeCharged(account))
        {
            LogPlanWaits(logger, planCode, project.TenantGroupId);
            return;
        }

        var version = await billing.Catalog.Plans.GetVersionAsync(context, plan.Code, plan.ActiveVersion.Value, cancellationToken).ConfigureAwait(false);
        if (version is not { IsSuccess: true, Data: { } active } || (active.Options ?? []).FirstOrDefault(o => o is not null) is not { } option)
        {
            LogPlanNotStarted(logger, planCode, project.TenantGroupId, "the plan's active version has no option to subscribe with");
            return;
        }

        var request = new CreateSubscriptionRequest { Subject = subjectId, Plan = plan.Code, Version = active.Number, Option = option.Alias };
        var created = await billing.Subscriptions.CreateAsync(context.WithKey(key), request, cancellationToken).ConfigureAwait(false);
        if (!created.IsSuccess)
        {
            LogPlanNotStarted(logger, planCode, project.TenantGroupId,
                $"billing refused the subscription ({(int)created.StatusCode} {created.Error} {created.Message})");
        }
    }

    /// <summary>An offline account (invoiced, paid later), or an online one without an active default payment method.</summary>
    private static bool CannotBeCharged(Account account) =>
        account.CollectionMode == CollectionMode.Offline
        || !account.PaymentMethodOnFile || string.IsNullOrEmpty(account.DefaultPaymentMethodId);

    /// <summary>Whether the change charges something at once; its credit notes are given apart and do not lower the charge.</summary>
    private static bool BillsNow(TermsChange? change) =>
        change is { ScheduledEvent: null } && change.Intents.Where(i => i.Kind != IntentKind.CreditNote).Sum(i => i.Lines.Sum(l => l.Amount)) > 0;

    private void Refused(string what, ProjectBillingInfo project, BillingDriverResponse response) =>
        LogRefused(logger, what, project.TenantGroupId, (int)response.StatusCode, response.Error, response.Message);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Billing is not registered in this host; project {TenantGroupId} is not billed.")]
    private static partial void LogNotRegistered(ILogger logger, string tenantGroupId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Billing setup failed for project {TenantGroupId}; the project setup goes on.")]
    private static partial void LogFailed(ILogger logger, Exception exception, string tenantGroupId);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Project {TenantGroupId} has no owner; its billing account (an OWNER member is required) is not created.")]
    private static partial void LogNoOwner(ILogger logger, string tenantGroupId);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Project {TenantGroupId} has no owner e-mail address; its billing account is created without a billing e-mail.")]
    private static partial void LogNoOwnerEmail(ILogger logger, string tenantGroupId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Project {TenantGroupId} was not subscribed to every product line's default plan: {Warnings}.")]
    private static partial void LogNotSubscribed(ILogger logger, string tenantGroupId, string warnings);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Billing refused to {What} project {TenantGroupId}: {StatusCode} {Error} {Message}; the project setup goes on.")]
    private static partial void LogRefused(ILogger logger, string what, string tenantGroupId, int statusCode, string? error, string? message);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Project {TenantGroupId} was not started on its chosen plan {PlanCode}: {Reason}; it stays on the default plan.")]
    private static partial void LogPlanNotStarted(ILogger logger, string planCode, string tenantGroupId, string reason);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Project {TenantGroupId} stays on the default plan: {PlanCode} must be paid, so the billing team (or a checkout) starts it.")]
    private static partial void LogPlanWaits(ILogger logger, string planCode, string tenantGroupId);

    private static string Truncate(string name) => name.Length <= _maxName ? name : name[.._maxName];
}
