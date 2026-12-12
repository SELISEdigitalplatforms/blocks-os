using System.Net;
using Billing.Core.Accounts;
using Billing.Core.Subjects;
using BillingDriver;
using Identifier.DomainService.Projects;

namespace Os.Worker;

/// <summary>
/// The project setup's billing hook (<see cref="IProjectBilling"/>) over the in-process billing driver. For a project (tenant
/// group) it ensures, in the workspace <c>Billing:Workspace</c> (<c>test</c> unless set):
/// <list type="number">
/// <item>an account, external id <c>project-&lt;tenantGroupId&gt;</c>, named after the project, with the project owner as its OWNER
/// member and billing e-mail;</item>
/// <item>a subject, external id the tenant group id, in that account, with one scope per environment (scope id the tenant id in
/// lower case, production for <c>prod</c>), created with <c>autoSubscribe</c> so it gets the catalog's default plan;</item>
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
            var context = new BillingCallContext(string.IsNullOrWhiteSpace(workspace) ? "test" : workspace.Trim());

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

        if (string.IsNullOrWhiteSpace(project.OwnerUserId) || string.IsNullOrWhiteSpace(project.OwnerEmail))
        {
            LogNoOwner(logger, project.TenantGroupId);
            return null;
        }

        var account = new Account
        {
            ExternalId = externalId,
            Type = AccountType.Company,
            Name = Truncate(project.Name),
            BillingEmail = project.OwnerEmail,
            Members = [new AccountMember { IdentityId = project.OwnerUserId, Email = project.OwnerEmail, Role = AccountRole.Owner }],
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

    private void Refused(string what, ProjectBillingInfo project, BillingDriverResponse response) =>
        LogRefused(logger, what, project.TenantGroupId, (int)response.StatusCode, response.Error, response.Message);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Billing is not registered in this host; project {TenantGroupId} is not billed.")]
    private static partial void LogNotRegistered(ILogger logger, string tenantGroupId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Billing setup failed for project {TenantGroupId}; the project setup goes on.")]
    private static partial void LogFailed(ILogger logger, Exception exception, string tenantGroupId);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Project {TenantGroupId} has no owner with an e-mail address; its billing account (an OWNER member is required) is not created.")]
    private static partial void LogNoOwner(ILogger logger, string tenantGroupId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Project {TenantGroupId} was not subscribed to every product line's default plan: {Warnings}.")]
    private static partial void LogNotSubscribed(ILogger logger, string tenantGroupId, string warnings);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Billing refused to {What} project {TenantGroupId}: {StatusCode} {Error} {Message}; the project setup goes on.")]
    private static partial void LogRefused(ILogger logger, string what, string tenantGroupId, int statusCode, string? error, string? message);

    private static string Truncate(string name) => name.Length <= _maxName ? name : name[.._maxName];
}
